// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.AutoSteer;

/// <summary>
/// Statistical WAS zero analyzer ported from upstream CSmartWAS.cs.
/// Accumulates steer-angle samples while autosteer is engaged and
/// driving conditions are stable, then recommends a WAS offset
/// based on the median of the distribution. Confidence scoring
/// combines normal-fit, magnitude penalty, and sample-size factor.
/// <para><b>Only where the tractor drives straight</b> (ours, not AgOpenGPS's): the wheels are at their true straight
/// where the tractor's own path is straight, whatever the guidance asks, and nowhere else. A reading counts only when
/// the pivot's path from <see cref="StraightHalfM"/> before it to as far after it stays within
/// <see cref="StraightToleranceM"/> of the chord between the two ends (a bend of a radius over 1 km) and only goes on
/// along it: curves, U-turns, reversing, the way back onto a line after a nudge and the way onto the line when AutoSteer
/// is engaged are left out. A reading
/// is judged once the tractor is that far past it (the wheels at its moment make the path after it), so it waits about
/// 10 m before it counts, and one with no path known before it (just after Start or Apply, a gap in the fixes) is left
/// out. AgOpenGPS takes every reading on a line within 0.5 m (<c>CSmartWAS.AddSample</c>, CSmartWAS.cs:120-126): applied
/// four times in 17 s on short runs on a slope, it moved a tester's WAS zero from 3 to 210 counts (about 1.5°), and the
/// tractor then ran about 10 cm beside its line both ways while sowing (7-8 Dec 2026).</para>
/// <para><b>After Apply it starts again</b> (ours): <see cref="TakeForApply"/> hands the calibration over and lets the
/// readings go in one step (they were taken with the zero before, and a second Apply finds nothing), so Apply is offered
/// again only with <see cref="MIN_SAMPLES"/> new ones. AgOpenGPS shifts the readings by the offset applied and offers
/// Apply again at once (CSmartWAS.cs:100-114, FormSteer.cs:1296-1316), and each press took in the tractor's own way back
/// to its line. The path starts again too, so a reading in the first <see cref="StraightHalfM"/> after it, which the
/// module may still have measured with the zero before, is never kept.</para>
/// <para><b>One steering set-up</b>: the readings are of the vehicle and tool profiles (their names and files), the WAS
/// offset, counts per degree, Ackermann and Invert WAS they were taken with (<see cref="Setup"/>). Another one in use (a
/// profile loaded, another file under the same name, the WAS zero set by hand or by the wizard) starts again with
/// nothing at once, on the thread that made the change (the store's and the AutoSteer settings' PropertyChanged,
/// <see cref="SetupChanged"/>), and again at the next reading, the next fix and at Apply, so a zero is never worked out
/// from readings of two set-ups nor applied to another one. Every change of one of them is counted as it is made
/// (<c>_setupChanges</c>), so one changed and put back between two looks starts again too.</para>
/// <para><b>Only fixes it may measure by</b>: the GPS cycle goes on with a fix its fix checks turned down for its quality
/// or its HDOP and steers by it; that is not where the receiver puts the tractor, so it is a gap in the path, as a fix
/// lost is. A fix turned down only for its corrections' age is measured by (the GPS cycle's <c>measuredBy</c>): the
/// receiver keeps its RTK fix for a while on corrections older than Max differential age, and an NTRIP link lost just
/// before AutoSteer went on left out every reading of a tester's straight passes.</para>
/// <para><b>Threads</b>: <see cref="AddSample"/> on the PGN 253 receive thread (under AutoSteerService's steer data
/// lock), <see cref="AddPosition"/> on the GPS cycle's thread (AutoSteerService.ProcessSimulatedPosition), the commands
/// on the host loop, a change of the steering set-up on the thread that makes it (the host loop). All of the state is
/// under <c>_dataLock</c>, but for the count of set-up changes, added to (Interlocked) before the lock is taken. Whether
/// it collects is written under the lock and also read without it (a volatile field) as a quick look on the two receive
/// threads, looked at again under the lock before anything is changed. The steering set-up is read from the
/// configuration store on the two receive threads and the host loop (single fields, written by the host loop). A
/// snapshot carries a version that only grows (<see cref="SmartWasSnapshot.Version"/>): one published after a newer one
/// (each is published outside the lock) is older, and the view model leaves it. Each subscriber is told on its own, and
/// one that throws is written to the log and never reaches the thread that published (<see cref="Publish"/>). The list
/// of subscribers is changed on any thread under a lock of its own, as a new array, and read without it.</para>
/// </summary>
public sealed class SmartWasCalibrationService : ISmartWasCalibrationService
{
    // Buffer sizing
    private const int MAX_SAMPLES = 2000;
    private const int MIN_SAMPLES = 200;

    // Gating thresholds — converted from upstream's km/h and mm to AgOpenWeb's m/s and m.
    private const double MIN_SPEED_MPS = 2.0 / 3.6;   // 2 km/h ≈ 0.5556 m/s
    private const double MAX_DIST_OFF_M = 0.5;        // 500 mm
    private const double MAX_ANGLE_DEG = 15.0;

    /// <summary>How far the path is looked at before a reading and after it.</summary>
    public const double StraightHalfM = 10.0;

    /// <summary>How far the path may be from the chord of those 20 m: 5 cm is a bend of a radius over 1 km, a wheel
    /// angle under 0.15° on a 2.7 m wheelbase, and well over an RTK fix's noise.</summary>
    public const double StraightToleranceM = 0.05;

    // The chord of the 20 m must be at least this share of them: a path that turned back (reversing) is not straight.
    // One that backed up less than that on its own line is seen by its points going back along the chord.
    private const double MinChordShare = 0.9;

    // A point of the path every 0.25 m at least (a tractor at its tightest turn leaves the chord of 0.25 m by 2 mm).
    private const double PathStepM = 0.25;

    /// <summary>A step between two fixes longer than this is a gap: the path between them is not seen, so it is not
    /// taken for straight, and the readings waiting are left out. Fixes lost for a moment, or a jump (another field's
    /// plane, the simulator moved). At 10 fixes a second a step is 1 m at 36 km/h. Between two fixes no further apart, a
    /// tractor at its tightest turn (5 m) that left their chord and came back onto it with the same heading was at most
    /// k L² / 16 off it, 1.25 cm.</summary>
    public const double PathGapM = 1.0;

    /// <summary>A time between two fixes longer than this is a gap too: fixes lost while the tractor turned and came
    /// back near where the last one was are not a straight chord. Fixes held back and then come in a burst (a Wi-Fi
    /// link) are a gap as well, which leaves readings out, never takes one in.</summary>
    public const double PathGapS = 1.0;
    private const int PathCapacity = 512;     // 128 m at least: a reading needs 20 m of it.
    private const int PendingCapacity = 1024; // 10 m at 2 km/h and 10 readings a second is 180.

    // Confidence scoring weights (sum to 1.0)
    private const double NORMAL_FIT_1SIGMA_WEIGHT = 0.3;
    private const double NORMAL_FIT_2SIGMA_WEIGHT = 0.3;
    private const double MAGNITUDE_WEIGHT = 0.2;
    private const double SIZE_WEIGHT = 0.2;

    private const double EXPECTED_PCT_1SIGMA = 0.68;
    private const double EXPECTED_PCT_2SIGMA = 0.95;

    /// <summary>The largest correction a calibration is valid with (its magnitude is under this). Apply checks, before
    /// it takes the calibration, that a correction this large either way still leaves a WAS zero PGN 252 can carry, so
    /// one it refuses is still there.</summary>
    public const double LargestOffsetDeg = 10.0;
    private const double MAX_OFFSET_DEG = LargestOffsetDeg;

    // Validity gates
    private const double MIN_VALID_CONFIDENCE = 40.0;

    private readonly IAutoSteerService _autoSteerService;
    private readonly ConfigurationStore _configStore;
    private readonly IClock? _clock;
    private readonly ILogger? _logger;

    // A reading waiting for the path after it; D is the distance driven when it came.
    private readonly record struct Pending(double Angle, double D);

    private readonly List<double> _history = new(MAX_SAMPLES + 1);
    private readonly Queue<Pending> _pending = new(PendingCapacity);
    private readonly object _dataLock = new();

    // The pivot's path: a ring of points at least PathStepM apart, with the distance driven to each.
    private readonly double[] _pathE = new double[PathCapacity];
    private readonly double[] _pathN = new double[PathCapacity];
    private readonly double[] _pathD = new double[PathCapacity];
    private int _pathStart;
    private int _pathCount;
    // The last position heard (not kept as a point until PathStepM from the last point).
    private double _lastE, _lastN;
    private long _lastAt;
    private bool _hasLast;

    private double _meanAngle;
    private double _medianAngle;
    private double _stdDeviation;
    private double _recommendedOffset;
    private double _confidenceLevel;
    private bool _hasValidCalibration;
    private volatile bool _isCollecting;
    private long _version;

    /// <summary>The steering set-up a reading is of: the readings kept are all of one. <c>Changes</c> is the count of
    /// changes made to it when it was read, so one changed and put back is another set-up too. The profiles' files with
    /// their names: another file loaded under the same name is another set-up.</summary>
    private readonly record struct Setup(long Changes, string Vehicle, string VehicleFile, string Tool, string ToolFile,
        int WasOffset, double CountsPerDegree, int Ackermann, bool InvertWas);

    // The set-up the readings kept are of; none until the first reading or fix after a start again.
    private Setup? _setup;

    // Every change of the set-up, counted as it is made: a change put back before the next fix is still a change.
    private long _setupChanges;

    public SmartWasCalibrationService(IAutoSteerService autoSteerService, ConfigurationStore configStore,
        IClock? clock = null, ILogger<SmartWasCalibrationService>? logger = null)
    {
        _autoSteerService = autoSteerService;
        _configStore = configStore;
        _clock = clock;
        _logger = logger;
        // The store and its AutoSteer settings live as long as this service (one of each per backend).
        _configStore.PropertyChanged += OnStoreChanged;
        _configStore.AutoSteer.PropertyChanged += OnAutoSteerChanged;
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName == nameof(ConfigurationStore.ActiveVehicleProfileName)
            || e.PropertyName == nameof(ConfigurationStore.ActiveVehicleProfilePath)
            || e.PropertyName == nameof(ConfigurationStore.ActiveToolProfileName)
            || e.PropertyName == nameof(ConfigurationStore.ActiveToolProfilePath))
            SetupChanged();
    }

    private void OnAutoSteerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName == nameof(AutoSteerConfig.WasOffset)
            || e.PropertyName == nameof(AutoSteerConfig.CountsPerDegree)
            || e.PropertyName == nameof(AutoSteerConfig.Ackermann)
            || e.PropertyName == nameof(AutoSteerConfig.InvertWas))
            SetupChanged();
    }

    /// <summary>A change of the steering set-up, on the thread that made it: counted, and the readings and the
    /// calibration of the set-up before are let go at once and the screens told, so Apply is not offered for them while
    /// no fix or reading comes (the receiver silent, the tractor standing). The look at each reading, fix and Apply
    /// stays: it sees a change made between this look and the count.</summary>
    private void SetupChanged()
    {
        Interlocked.Increment(ref _setupChanges);
        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            // Nothing kept of any set-up (just started, or started again): the next reading or fix takes the one in use.
            if (_setup is null || !SetupChangedLocked()) return;
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
    }

    /// <summary>Tells each subscriber on its own: one that throws is written to the log and never reaches the thread
    /// that published, the GPS cycle's or the PGN 253 receive thread among them, nor keeps the others from being
    /// told.</summary>
    private void Publish(SmartWasSnapshot snap)
    {
        // The list as it is now: one added or taken off meanwhile makes a new list, and this one is not changed.
        foreach (var handler in Volatile.Read(ref _subscribers))
        {
            try
            {
                handler(this, snap);
            }
            catch (Exception ex)
            {
                try
                {
                    _logger?.LogWarning(ex, "[SmartWas] A screen was not told the calibration's state: {Message}",
                        ex.Message);
                }
                catch
                {
                    // Best-effort: the log itself failing never stops the GPS cycle either.
                }
            }
        }
    }

    // The time between two fixes (a monotonic clock; a test's own when given).
    private IClock Time => _clock ?? Clock.Current;

    public bool IsCollecting => _isCollecting;

    // The subscribers, a new array at each one added or taken off (the screens, a few times a run), so a publish on the
    // GPS cycle's thread allocates nothing: GetInvocationList would copy the list at each one.
    private EventHandler<SmartWasSnapshot>[] _subscribers = [];
    private readonly object _subscribersLock = new();

    public event EventHandler<SmartWasSnapshot>? SnapshotChanged
    {
        add
        {
            if (value == null) return;
            lock (_subscribersLock)
                Volatile.Write(ref _subscribers, [.. _subscribers, value]);
        }
        remove
        {
            if (value == null) return;
            lock (_subscribersLock)
            {
                // The last one added goes first, as an event's own remove does.
                int i = Array.LastIndexOf(_subscribers, value);
                if (i < 0) return;
                Volatile.Write(ref _subscribers, [.. _subscribers[..i], .. _subscribers[(i + 1)..]]);
            }
        }
    }

    public void Start()
    {
        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            // Already collecting: nothing changes (a second Start would let the readings waiting go, and the path).
            if (_isCollecting) return;
            // The path while it was stopped is not known.
            ForgetPathLocked();
            _isCollecting = true;
            // Told at once: the panel would say Stopped until a reading was judged, 10 m on.
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
    }

    public void Stop()
    {
        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            _isCollecting = false;
            ForgetPathLocked();
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
    }

    public void Reset()
    {
        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            ClearLocked();
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
    }

    public void AddPosition(double easting, double northing, bool measuredBy)
    {
        if (!_isCollecting) return;
        if (!measuredBy || !double.IsFinite(easting) || !double.IsFinite(northing))
        {
            // Not where the receiver puts the tractor: the path through it is not seen, the readings waiting are left
            // out, and none is taken (AddSample wants a path) until a fix that is.
            lock (_dataLock)
            {
                if (_isCollecting)
                    ForgetPathLocked();
            }
            return;
        }

        long at = Time.GetTimestamp();
        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            if (!_isCollecting) return;
            // Another steering set-up in use: the readings kept are of the one before.
            bool startedAgain = SetupChangedLocked();
            if (_hasLast && (GeometryMath.Distance(easting, northing, _lastE, _lastN) > PathGapM
                             || Time.ElapsedSeconds(_lastAt, at) > PathGapS))
            {
                // Fixes lost, another plane, the simulator put elsewhere: the path between is not seen.
                ForgetPathLocked();
            }
            _lastE = easting;
            _lastN = northing;
            _lastAt = at;
            _hasLast = true;
            bool judged = false;
            if (_pathCount == 0)
                PushPointLocked(easting, northing, 0);
            else
            {
                int newest = Index(_pathCount - 1);
                double step = GeometryMath.Distance(easting, northing, _pathE[newest], _pathN[newest]);
                if (step >= PathStepM)
                {
                    PushPointLocked(easting, northing, _pathD[newest] + step);
                    judged = JudgePendingLocked();
                }
            }
            // Told when a reading was kept or the set-up started again.
            if (!judged && !startedAgain) return;
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
    }

    public void AddSample(double steerAngleDegrees, double speedMps, double crossTrackErrorMeters)
    {
        // Outside-lock fast checks. Speed and cross-track error are the caller's
        // own receive-thread values; IsCollecting / IsEngaged are single-field
        // reads that can race by one sample, which is harmless in a 200-sample average.
        if (!_isCollecting) return;
        if (!_autoSteerService.IsEngaged) return;
        if (!(speedMps >= MIN_SPEED_MPS)) return;
        if (!(Math.Abs(crossTrackErrorMeters) <= MAX_DIST_OFF_M)) return;
        if (!(Math.Abs(steerAngleDegrees) <= MAX_ANGLE_DEG)) return;

        // No Invert WAS flip here: the module has already applied the inversion to the
        // reported angle, and the zeroing formula (offset -= angle * cpd) is the same either
        // way (#103, see WasCalibration). Flipping made Smart WAS push the offset the wrong
        // way on inverted sensors.

        SmartWasSnapshot snap;
        lock (_dataLock)
        {
            if (!_isCollecting) return;
            // Another steering set-up in use since the last look: the readings kept are of the one before, and are let
            // go with the path, so this one has no path to be placed on. Told at once.
            bool startedAgain = SetupChangedLocked();
            if (!_hasLast || _pathCount == 0)
            {
                // No path seen to place it on (just started, a gap, a fix it may not measure by, the set-up changed):
                // left out.
                if (!startedAgain) return;
                snap = BuildSnapshotLocked();
            }
            else
            {
                // Waits for the path after it: the distance driven at its moment.
                int newest = Index(_pathCount - 1);
                double d = _pathD[newest] + GeometryMath.Distance(_lastE, _lastN, _pathE[newest], _pathN[newest]);
                // A full queue (no path coming on: the fixes stopped) lets the oldest go, never judged.
                if (_pending.Count >= PendingCapacity)
                    _pending.Dequeue();
                _pending.Enqueue(new Pending(steerAngleDegrees, d));
                return;
            }
        }
        Publish(snap);
    }

    public bool TakeForApply(out SmartWasSnapshot taken)
    {
        SmartWasSnapshot snap;
        bool ok;
        taken = default;
        lock (_dataLock)
        {
            // Of another set-up (not seen yet at a fix): let go, nothing to apply.
            bool startedAgain = SetupChangedLocked();
            ok = !startedAgain && _hasValidCalibration;
            if (!ok && !startedAgain)
                return false;
            if (ok)
            {
                taken = BuildSnapshotLocked();
                // The readings kept were taken with the zero before, and the tractor now comes back to its line: start
                // with nothing, and offer Apply again only with MIN_SAMPLES readings taken with the new zero.
                ClearLocked();
            }
            snap = BuildSnapshotLocked();
        }
        Publish(snap);
        return ok;
    }

    public SmartWasSnapshot GetSnapshot()
    {
        lock (_dataLock)
        {
            return BuildSnapshotLocked();
        }
    }

    private void ClearLocked()
    {
        _history.Clear();
        ForgetPathLocked();
        _setup = null;
        _meanAngle = 0;
        _medianAngle = 0;
        _stdDeviation = 0;
        _recommendedOffset = 0;
        _confidenceLevel = 0;
        _hasValidCalibration = false;
    }

    private void ForgetPathLocked()
    {
        _pathStart = 0;
        _pathCount = 0;
        _hasLast = false;
        // The readings waiting are left out: the path after them is not seen.
        _pending.Clear();
    }

    private Setup SetupNow()
    {
        // The count first: a change made while the values are read counts after them, and the next look starts again.
        long changes = Interlocked.Read(ref _setupChanges);
        var a = _configStore.AutoSteer;
        return new Setup(changes, _configStore.ActiveVehicleProfileName ?? "", _configStore.ActiveVehicleProfilePath ?? "",
            _configStore.ActiveToolProfileName ?? "", _configStore.ActiveToolProfilePath ?? "",
            a.WasOffset, a.CountsPerDegree, a.Ackermann, a.InvertWas);
    }

    // True when the readings kept were of another set-up than the one in use: they are let go (start again).
    private bool SetupChangedLocked()
    {
        var now = SetupNow();
        if (_setup is not { } was)
        {
            _setup = now;
            return false;
        }
        if (was == now) return false;
        ClearLocked();
        _setup = now;
        return true;
    }

    private int Index(int logical) => (_pathStart + logical) % PathCapacity;

    private void PushPointLocked(double e, double n, double d)
    {
        int i;
        if (_pathCount < PathCapacity)
            i = Index(_pathCount++);
        else
        {
            i = _pathStart;
            _pathStart = (_pathStart + 1) % PathCapacity;
        }
        _pathE[i] = e;
        _pathN[i] = n;
        _pathD[i] = d;
    }

    // Judges the readings the tractor is now StraightHalfM past; true when one was kept.
    private bool JudgePendingLocked()
    {
        double travelled = _pathD[Index(_pathCount - 1)];
        bool kept = false;
        while (_pending.Count > 0 && _pending.Peek().D + StraightHalfM <= travelled)
        {
            var p = _pending.Dequeue();
            if (!IsStraightAroundLocked(p.D))
                continue;
            _history.Add(p.Angle);
            if (_history.Count > MAX_SAMPLES)
                _history.RemoveAt(0);
            kept = true;
        }
        if (kept && _history.Count >= MIN_SAMPLES)
            AnalyzeDataLocked();
        return kept;
    }

    /// <summary>The path from <see cref="StraightHalfM"/> before the distance <paramref name="d"/> to as far after it
    /// stays within <see cref="StraightToleranceM"/> of its chord, and the path is known that far back.</summary>
    private bool IsStraightAroundLocked(double d)
    {
        if (_pathCount < 2 || _pathD[Index(0)] > d - StraightHalfM)
            return false;
        int lo = FirstAtOrPastLocked(d - StraightHalfM);
        int hi = FirstAtOrPastLocked(d + StraightHalfM);
        if (lo < 0 || hi < 0 || hi <= lo)
            return false;
        int a = Index(lo), b = Index(hi);
        double ax = _pathE[b] - _pathE[a], ay = _pathN[b] - _pathN[a];
        double chord = GeometryMath.Distance(_pathE[b], _pathN[b], _pathE[a], _pathN[a]);
        if (chord < 2 * StraightHalfM * MinChordShare)
            return false;
        // The furthest the path has gone along the chord so far: a point back behind it by more than the tolerance is
        // the tractor reversing, which a short way back on its own line hides from the chord and from the distance
        // off it.
        double furthest = 0;
        for (int k = lo + 1; k < hi; k++)
        {
            int i = Index(k);
            double de = _pathE[i] - _pathE[a], dn = _pathN[i] - _pathN[a];
            double off = Math.Abs(de * ay - dn * ax) / chord;
            if (off > StraightToleranceM)
                return false;
            double along = (de * ax + dn * ay) / chord;
            if (along < furthest - StraightToleranceM)
                return false;
            if (along > furthest)
                furthest = along;
        }
        return true;
    }

    // The first point of the path at or past the distance d (the distances only grow), -1 for none.
    private int FirstAtOrPastLocked(double d)
    {
        int lo = 0, hi = _pathCount - 1;
        if (_pathD[Index(hi)] < d) return -1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_pathD[Index(mid)] >= d) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    private SmartWasSnapshot BuildSnapshotLocked()
    {
        return new SmartWasSnapshot
        {
            Version = ++_version,
            IsCollecting = _isCollecting,
            SampleCount = _history.Count,
            Mean = _meanAngle,
            Median = _medianAngle,
            StdDev = _stdDeviation,
            RecommendedOffset = _recommendedOffset,
            Confidence = _confidenceLevel,
            HasValidCalibration = _hasValidCalibration,
            CountsPerDegree = _setup?.CountsPerDegree ?? 0,
        };
    }

    private void AnalyzeDataLocked()
    {
        if (_history.Count < MIN_SAMPLES)
        {
            _hasValidCalibration = false;
            return;
        }

        CalculateStatisticsLocked();

        // Recommended offset is the negative of the median: if the operator's
        // wheels-straight zero-point lies at -2.3°, applying +2.3° corrects it.
        _recommendedOffset = -_medianAngle;

        _confidenceLevel = CalculateConfidenceLocked();

        _hasValidCalibration =
            _confidenceLevel > MIN_VALID_CONFIDENCE &&
            Math.Abs(_recommendedOffset) < MAX_OFFSET_DEG;
    }

    private void CalculateStatisticsLocked()
    {
        int count = _history.Count;

        // Mean
        double sum = 0;
        for (int i = 0; i < count; i++) sum += _history[i];
        _meanAngle = sum / count;

        // Median (sort a copy; List<double>.Sort would mutate the buffer in place)
        var sorted = new List<double>(_history);
        sorted.Sort();
        _medianAngle = (count % 2 == 0)
            ? (sorted[count / 2 - 1] + sorted[count / 2]) * 0.5
            : sorted[count / 2];

        // Sample standard deviation
        if (count > 1)
        {
            double sumSquares = 0;
            for (int i = 0; i < count; i++)
            {
                double d = _history[i] - _meanAngle;
                sumSquares += d * d;
            }
            _stdDeviation = Math.Sqrt(sumSquares / (count - 1));
        }
        else
        {
            _stdDeviation = 0;
        }
    }

    private double CalculateConfidenceLocked()
    {
        int count = _history.Count;
        if (count < MIN_SAMPLES) return 0;

        int within1Std = 0;
        int within2Std = 0;
        for (int i = 0; i < count; i++)
        {
            double deviation = Math.Abs(_history[i] - _medianAngle);
            if (deviation <= _stdDeviation) within1Std++;
            if (deviation <= 2 * _stdDeviation) within2Std++;
        }

        double pct1 = (double)within1Std / count;
        double pct2 = (double)within2Std / count;

        double score1 = 1 - Math.Abs(pct1 - EXPECTED_PCT_1SIGMA) / EXPECTED_PCT_1SIGMA;
        double score2 = 1 - Math.Abs(pct2 - EXPECTED_PCT_2SIGMA) / EXPECTED_PCT_2SIGMA;
        double magnitudeScore = Math.Max(0, 1 - Math.Abs(_recommendedOffset) / MAX_OFFSET_DEG);
        double sizeFactor = Math.Min(1.0, (double)count / (MIN_SAMPLES * 3));

        double confidence =
            (score1 * NORMAL_FIT_1SIGMA_WEIGHT +
             score2 * NORMAL_FIT_2SIGMA_WEIGHT +
             magnitudeScore * MAGNITUDE_WEIGHT +
             sizeFactor * SIZE_WEIGHT) * 100.0;

        return Math.Max(0, Math.Min(100, confidence));
    }
}
