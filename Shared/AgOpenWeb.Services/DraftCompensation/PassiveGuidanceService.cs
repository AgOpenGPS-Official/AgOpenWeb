// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>
/// The GPS worker thread owns correction and calibration steps. The host thread
/// owns the receiver lifetime and profile writes. UI readers take a snapshot.
/// The only output into tractor steering is the bounded lateral target offset.
/// </summary>
public sealed class PassiveGuidanceService : IDisposable
{
    private readonly ConfigurationStore _config;
    private readonly IPersistentStateService? _extras;
    private readonly IUiDispatcher? _dispatcher;
    private readonly IConfigurationService? _profiles;
    private readonly Func<DateTime> _clock;
    private readonly ContinuousDraftGuidance _draftGuidance;
    private readonly ImplementGpsSimulator _simulator = new();
    private readonly DrillCalibration _calibration = new();
    private ILogger? _logger;
    private readonly object _snapshotGate = new();
    private PassiveDiagnostics _last;
    public PassiveDiagnostics Diagnostics { get { lock (_snapshotGate) return _last; } }
    internal ContinuousDraftGuidance Feedback => _draftGuidance;

    public PassiveGuidanceService(ConfigurationStore config, IPersistentStateService? extras = null,
        IUiDispatcher? dispatcher = null, IConfigurationService? profiles = null)
        : this(config, extras, dispatcher, profiles, () => DateTime.UtcNow) { }

    internal PassiveGuidanceService(ConfigurationStore config, IPersistentStateService? extras,
        IUiDispatcher? dispatcher, IConfigurationService? profiles, Func<DateTime> clock)
    {
        _config = config;
        _extras = extras;
        _dispatcher = dispatcher;
        _profiles = profiles;
        _clock = clock;
        _draftGuidance = new(new ImplementGpsUdpReceiver(), clock);
    }

    internal void Start(ILogger logger)
    {
        _logger = logger;
        if (_extras != null) _extras.State.PropertyChanged += OnExtrasChanged;
        SyncImplementReceiver();
    }

    internal void Stop()
    {
        if (_extras != null) _extras.State.PropertyChanged -= OnExtrasChanged;
        _draftGuidance.Stop();
        lock (_snapshotGate) _last = default;
    }

    public void Dispose() => Stop();

    private void OnExtrasChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PersistentAppState.DisabledPassiveExtras)) SyncImplementReceiver();
    }

    private void SyncImplementReceiver()
    {
        if (_extras?.State.PassiveAvailable(PassiveExtra.Master) == false)
        {
            _draftGuidance.Stop();
            lock (_snapshotGate) _last = default;
            return;
        }
        _draftGuidance.Start();
        if (_draftGuidance.StartupError.Length > 0)
            _logger?.LogWarning("{Message}", _draftGuidance.StartupError);
    }

    internal double Update(GuidanceStep guidance, Position pos, Models.Track.Track? track,
        LocalPlane? headingPlane, int passNumber, double nudgeOffset, double driftedEasting,
        double driftedNorthing, double headingRad, Vec3 toolPos, double toolHeading,
        bool supportedPass, bool tractorFixed, bool simulatorEnabled, bool virtualOnly,
        bool hasToolPosition, bool isToolReady, bool autoSteerEngaged, bool reverse,
        bool isInYouTurn, bool isYouTurnTriggered, Vec3 hitch)
    {
        if (_extras?.State.PassiveAvailable(PassiveExtra.Master) == false)
        {
            _simulator.Reset();
            return 0;
        }
        var config = _config;
        var started = Stopwatch.GetTimestamp();
        double prediction = 0;
        bool usedTrim = false;
        ImplementGpsFix? simulatedFix = null;
        IReadOnlyList<Vec3>? nominalCurve = null;
        _draftGuidance.CheckLiveSignal(config.Tool, simulatorEnabled);
        var receiverMode = virtualOnly ? config.Simulator.DrillReceiver : SimulatorConfig.ReceiverTest.Normal;
        if (receiverMode == SimulatorConfig.ReceiverTest.Lost)
        {
            config.Tool.ContinuousDraftEnabled = false;
            config.Simulator.Preview = null;
        }
        double draftOffset = 0;
        // Passive feedback needs both receivers RTK fixed, even if ordinary steering accepts float.
        if (config.Tool.ContinuousDraftEnabled && supportedPass && track != null && (simulatorEnabled ? hasToolPosition && (!config.Tool.IsToolTrailing || isToolReady) : tractorFixed))
        {
            var tool = config.Tool;
            double nominalOffset = Models.Track.PassGeometry.Offset(track!, passNumber,
                config.ActualToolWidth - tool.Overlap, nudgeOffset);
            simulatedFix = simulatorEnabled
                ? _simulator.Sample(_clock(), pos, toolPos, toolHeading, tool, receiverMode)
                : null;
            nominalCurve = guidance.NominalCurvePass(track, passNumber, nudgeOffset);
            draftOffset = _draftGuidance.Update(pos.Speed, driftedEasting, driftedNorthing,
                track!, headingPlane, nominalOffset, tool.ContinuousDraftEnabled, autoSteerEngaged,
                reverse, isInYouTurn, tool.ImplementGpsAntennaForeAft,
                tool.ImplementGpsAntennaRight, tool.DraftMaximumOffsetMeters,
                tool.ImplementGpsAntennaHeight, nominalCurve, tool.AllowPandaTilt, simulatedFix, tool.PassiveAggressiveness);
        }
        else
        {
            _simulator.Reset();
            _draftGuidance.Reset();
        }
        if (!simulatorEnabled) _simulator.Reset();
        double feedback = draftOffset;
        var sim = config.Simulator;
        if (virtualOnly && (config.Tool.ContinuousDraftEnabled || sim.Preview != null))
        {
            var tool = config.Tool;
            var preview = sim.Preview;
            bool sameRig = RigGeometry.Mount(tool) == ToolMount.Trailing && tool.TrailingHitchLength > .5
                && (preview == null || preview.Rig == RigGeometry.Stamp(config.Vehicle, tool));
            bool valid = sameRig && _draftGuidance.HasValidImplementError && !isInYouTurn && !isYouTurnTriggered;
            if (preview is { Seconds: < 0 })
            {
                _calibration.Step(sim, preview, valid && track!.IsABLine && preview.Baseline == ToolConfig.ResponseSettings.Capture(config), _draftGuidance.ImplementCrossTrackErrorMeters,
                    draftOffset, driftedEasting, driftedNorthing, headingRad, pos.Speed);
                if (!ReferenceEquals(preview, sim.Preview))
                {
                    _calibration.QueueCompletion(config, _dispatcher, _profiles);
                    _draftGuidance.Reset();
                    draftOffset = 0;
                }
            }
            else if (!sameRig)
                Interlocked.CompareExchange(ref sim.Preview, null, preview);
            else if (valid && track!.IsABLine)
            {
                double cap = tool.DraftMaximumOffsetMeters;
                double error = _draftGuidance.FilteredError, rate = _draftGuidance.ErrorRate;
                draftOffset = Math.Clamp(draftOffset + CurvePreview.StraightDamping(error, rate), -cap, cap);
                // Avoid extrapolating stale fixes or amplifying deliberately injected receiver noise.
                if (receiverMode == SimulatorConfig.ReceiverTest.Normal)
                {
                    usedTrim = true;
                    double drawbar = Math.Atan2(hitch.Easting - toolPos.Easting, hitch.Northing - toolPos.Northing);
                    prediction = _draftGuidance.SimulatorTrim.Step(simulatedFix!.ReceivedUtc, toolPos, drawbar,
                        track.Points[0], track.Points[^1],
                        tool.PassiveAggressiveness, tool.TrailingHitchLength, pos.Speed, feedback, error, rate, headingRad);
                    draftOffset = Math.Clamp(draftOffset + prediction, -cap, cap);
                }
            }
            else if (valid && tool.CurveCompensation && !track!.IsABLine
                && (_extras?.State.PassiveAvailable(PassiveExtra.Curve) ?? true))
            {
                var path = nominalCurve;
                if (path != null)
                {
                    double feed = CurvePreview.Offset(path, track.IsClosed, driftedEasting, driftedNorthing,
                        headingRad, pos.Speed, guidance.GoalLookAhead(pos.Speed * 3.6),
                        tool.SimulatorCalibration is { } saved && saved.Matches(config) ? saved.Seconds : 1.2,
                        tool.TrailingHitchLength, RigGeometry.AttachX(config.Vehicle, tool), tool.TrailingToolToPivotLength,
                        Feedback.ProjectedSegment);
                    double cap = tool.DraftMaximumOffsetMeters;
                    double trim = CurvePreview.InsideTrim(feed, _draftGuidance.FilteredError, _draftGuidance.ErrorRate);
                    prediction = feed + trim;
                    draftOffset = Math.Clamp(draftOffset + feed + trim, -cap, cap);
                }
            }
        }
        if (!usedTrim) _draftGuidance.SimulatorTrim = default;
        var fix = simulatorEnabled ? simulatedFix : Feedback.LiveFix;
        var snapshot = new PassiveDiagnostics(feedback, prediction, draftOffset,
            fix == null || fix.FixQuality == 0 ? -1 : Math.Max(0, (_clock() - fix.ReceivedUtc).TotalMilliseconds),
            fix?.RollDegrees, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        lock (_snapshotGate) _last = snapshot;
        return draftOffset;
    }
}

public readonly record struct PassiveDiagnostics(double Feedback, double Prediction, double Target,
    double AgeMs, double? Roll, double ElapsedMs);
