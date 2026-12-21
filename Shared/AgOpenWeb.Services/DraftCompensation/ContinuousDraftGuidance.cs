// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Owns implement-GPS acquisition and continuous pass correction.</summary>
public sealed class ContinuousDraftGuidance : IDisposable
{
    private readonly object _gate = new();
    private readonly TwolPassiveController _controller = new();
    private readonly ImplementGpsUdpReceiver _receiver;
    private readonly Func<DateTime> _utcNow;
    private DateTime _lastFixProcessedUtc;
    internal SlopeTrim SimulatorTrim;
    private bool _contextReady, _usingPandaTilt, _usingSimulator;
    private TrackModel? _trackContext;
    private LocalPlane? _planeContext;
    private double _lineOffsetContext, _foreAftContext, _rightContext, _limitContext, _heightContext;

    /// <summary>Latest implement distance from the selected pass, in metres (+ right).</summary>
    internal int ProjectedSegment { get; private set; } = -1;
    internal double FilteredError => _controller.FilteredErrorMeters;
    internal double ErrorRate => _controller.ErrorRateMetersPerSecond;
    public double ImplementCrossTrackErrorMeters { get; private set; }
    /// <summary>True while the latest implement fix can be used for live guidance.</summary>
    public bool HasValidImplementError { get; private set; }
    public bool ImplementDualAttitudeUnavailable { get; private set; }

    public ContinuousDraftGuidance() : this(new ImplementGpsUdpReceiver(), () => DateTime.UtcNow) { }

    internal ContinuousDraftGuidance(ImplementGpsUdpReceiver receiver, Func<DateTime> utcNow)
    {
        _receiver = receiver;
        _utcNow = utcNow;
    }

    private object? _watchedArm, _trippedArm;
    internal bool PassiveTripped { get; private set; }

    internal bool CheckLiveSignal(AgOpenWeb.Models.Configuration.ToolConfig tool, bool simulation, object? arm)
    {
        if (arm == null || simulation)
        {
            _watchedArm = null;
            if (simulation) PassiveTripped = false;
            return arm != null && !ReferenceEquals(arm, _trippedArm);
        }
        // A recovered receiver cannot reactivate the same engagement while the host is busy.
        if (ReferenceEquals(arm, _trippedArm)) return false;
        bool interrupted = _receiver.TakeInterruption();
        var fix = _receiver.LatestFix;
        bool healthy = fix != null && fix.FixQuality == 4 && !fix.ImuUnavailable
            && fix.PaogiDualAttitudeValid != false
            && (_utcNow() - fix.ReceivedUtc).TotalSeconds is >= -.2 and <= 1.25
            && ImplementWorkingPoint.TryProject(0, 0, tool.ImplementGpsAntennaForeAft,
                tool.ImplementGpsAntennaRight, tool.ImplementGpsAntennaHeight,
                fix.HeadingDegrees, fix.RollDegrees, fix.HasDualHeading || (fix.IsPanda && tool.AllowPandaTilt),
                out _, out _);
        PassiveTripped = !healthy || (ReferenceEquals(_watchedArm, arm) && interrupted);
        if (PassiveTripped)
        {
            _trippedArm = arm;
            Reset();
        }
        else _watchedArm = arm;
        return !PassiveTripped;
    }

    // A position can be displayed while stationary, without RTK or usable attitude.
    // Sample at broadcast time so the marker expires even if tractor fixes stop.
    internal ImplementGpsFix? LiveFix => _receiver.LatestFix;
    public bool HasFreshPosition => _receiver.LatestFix is { FixQuality: >= 1 and <= 5 } fix
        && (_utcNow() - fix.ReceivedUtc).TotalSeconds is >= -.2 and <= 1.25;

    public string StartupError => _receiver.StartupError;

    public void Start() => _receiver.Start();

    /// <summary>Accept a fix datagram handed off by the shared tractor GPS socket.</summary>
    public void ProcessDatagram(ReadOnlySpan<byte> packet, DateTime receivedUtc)
        => _receiver.ProcessDatagram(packet, receivedUtc);

    public void Stop()
    {
        _receiver.Stop();
        Reset();
    }

    public void Reset()
    {
        lock (_gate) ResetCore();
    }

    public double Update(double tractorSpeedMetersPerSecond, double tractorEasting, double tractorNorthing,
        TrackModel track, LocalPlane? localPlane, double selectedLineOffset,
        bool enabled, bool autoSteerEngaged, bool reversing, bool inTurn,
        double antennaForeAftMeters, double antennaRightMeters, double maximumOffsetMeters,
        double antennaHeightMeters = 0, System.Collections.Generic.IReadOnlyList<Vec3>? nominalCurve = null,
        bool allowPandaTilt = false, ImplementGpsFix? simulatedFix = null,
        int aggressiveness = 100)
    {
        ImplementGpsFix? fix = simulatedFix ?? _receiver.LatestFix;
        double fixAge = fix == null ? double.PositiveInfinity : (_utcNow() - fix.ReceivedUtc).TotalSeconds;
        bool isCurve = PassiveCurvePass.Supports(track) && nominalCurve is { Count: >= 3 };
        bool eligible = enabled && autoSteerEngaged && (track.IsABLine || isCurve) && !reversing && !inTurn
            && localPlane != null && fix != null && fix.FixQuality == 4 && !fix.ImuUnavailable
            && double.IsFinite(antennaForeAftMeters) && double.IsFinite(antennaRightMeters)
            && double.IsFinite(antennaHeightMeters) && antennaHeightMeters >= 0
            && fixAge >= -0.2 && fixAge <= 1.25
            && tractorSpeedMetersPerSecond >= 0.7 && fix.SpeedMetersPerSecond >= 0.7
            && track.Points.Count >= 2;

        lock (_gate)
        {
            if (!eligible)
            {
                ResetCore();
                return 0;
            }

            if (fix!.PaogiDualAttitudeValid == false)
            {
                ResetCore();
                ImplementDualAttitudeUnavailable = true;
                return 0;
            }

            bool usePandaTilt = antennaHeightMeters > 0 && allowPandaTilt && fix.IsPanda;
            bool changed = _contextReady
                && (_usingSimulator != (simulatedFix != null) || _usingPandaTilt != usePandaTilt
                    || !ReferenceEquals(_trackContext, track)
                    || !ReferenceEquals(_planeContext, localPlane)
                    || Math.Abs(_lineOffsetContext - selectedLineOffset) > 1e-9
                    || Math.Abs(_foreAftContext - antennaForeAftMeters) > 1e-9
                    || Math.Abs(_rightContext - antennaRightMeters) > 1e-9
                    || Math.Abs(_limitContext - maximumOffsetMeters) > 1e-9
                    || Math.Abs(_heightContext - antennaHeightMeters) > 1e-9);
            if (changed) ResetCore();
            if (!_contextReady)
            {
                _usingSimulator = simulatedFix != null;
                _usingPandaTilt = usePandaTilt;
                _trackContext = track;
                _planeContext = localPlane;
                _lineOffsetContext = selectedLineOffset;
                _foreAftContext = antennaForeAftMeters;
                _rightContext = antennaRightMeters;
                _limitContext = maximumOffsetMeters;
                _heightContext = antennaHeightMeters;
                _contextReady = true;
            }

            ProjectedSegment = -1;
            if (fix!.ReceivedUtc <= _lastFixProcessedUtc) return _controller.OffsetMeters;

            double workEast, workNorth;
            if (fix.LocalEastingMeters is double simulatedEast && fix.LocalNorthingMeters is double simulatedNorth)
            {
                workEast = simulatedEast;
                workNorth = simulatedNorth;
            }
            else
            {
                var geographic = localPlane!.ConvertWgs84ToGeoCoord(new Wgs84(fix.Latitude, fix.Longitude));
                workEast = geographic.Easting;
                workNorth = geographic.Northing;
            }
            if (!ImplementWorkingPoint.TryProject(workEast, workNorth, antennaForeAftMeters,
                    antennaRightMeters, antennaHeightMeters, fix.HeadingDegrees, fix.RollDegrees,
                    fix.HasDualHeading || usePandaTilt, out workEast, out workNorth))
            {
                ResetCore();
                return 0;
            }

            double distanceToTractor = Math.Sqrt(
                (workEast - tractorEasting) * (workEast - tractorEasting)
                + (workNorth - tractorNorthing) * (workNorth - tractorNorthing));
            if (!double.IsFinite(distanceToTractor) || distanceToTractor > 100)
            {
                ResetCore();
                return 0;
            }

            double signedError;
            int segment = -1;
            bool projected = isCurve
                ? PassiveCurvePass.TryError(nominalCurve!, track.IsClosed, tractorEasting, tractorNorthing,
                    workEast, workNorth, distanceToTractor, out signedError, out segment)
                : TryGetSignedTrackError(track, workEast, workNorth, out signedError);
            if (!projected)
            {
                ResetCore();
                return 0;
            }

            ProjectedSegment = segment;
            double targetError = isCurve ? signedError : signedError - selectedLineOffset;
            if (!double.IsFinite(targetError))
            {
                ResetCore();
                return 0;
            }

            _lastFixProcessedUtc = fix.ReceivedUtc;
            ImplementCrossTrackErrorMeters = targetError;
            HasValidImplementError = true;
            ImplementDualAttitudeUnavailable = false;
            // Use Twol's manual controller with its default tuning: no preview, four-second
            // correction interval, unity gains and early correction enabled.
            return _controller.Update(fix.ReceivedUtc, targetError,
                previewSeconds: 0, intervalSeconds: 4, tracking: aggressiveness, motion: 100,
                acquire: 100, strength: aggressiveness, maximumOffsetMeters, earlyCorrection: true);
        }
    }

    private static bool TryGetSignedTrackError(TrackModel track, double east, double north, out double error)
    {
        error = 0;
        double closestSquared = double.PositiveInfinity;
        bool found = false;
        for (int i = 0; i < track.Points.Count - 1; i++)
        {
            Vec3 a = track.Points[i];
            Vec3 b = track.Points[i + 1];
            double dx = b.Easting - a.Easting;
            double dy = b.Northing - a.Northing;
            double lengthSquared = dx * dx + dy * dy;
            if (!double.IsFinite(lengthSquared) || lengthSquared < 1e-8) continue;

            double along = Math.Clamp(((east - a.Easting) * dx + (north - a.Northing) * dy)
                / lengthSquared, 0, 1);
            double fromE = east - (a.Easting + along * dx);
            double fromN = north - (a.Northing + along * dy);
            double distanceSquared = fromE * fromE + fromN * fromN;
            if (distanceSquared >= closestSquared) continue;

            closestSquared = distanceSquared;
            double length = Math.Sqrt(lengthSquared);
            error = ((east - a.Easting) * dy - (north - a.Northing) * dx) / length;
            found = true;
        }
        return found && double.IsFinite(error);
    }

    private void ResetCore()
    {
        ProjectedSegment = -1;
        _controller.Reset();
        SimulatorTrim = default;
        ImplementCrossTrackErrorMeters = 0;
        HasValidImplementError = false;
        ImplementDualAttitudeUnavailable = false;
        _lastFixProcessedUtc = default;
        _contextReady = false;
        _trackContext = null;
        _planeContext = null;
    }

    public void Dispose() => Stop();
}
