// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Gps;

/// <summary>
/// Vehicle heading from the GPS fix, dual antenna and IMU, ported from AgOpenGPS
/// <c>FormGPS.UpdateFixPosition</c> (Position.designer.cs, the "Fix" and "Dual"
/// heading sources) so a rig set up in AgOpenGPS steers the same here (#112).
///
/// <list type="bullet">
/// <item><b>Fix</b> (single antenna): keeps the last <see cref="TotalFixSteps"/>
/// fixes that were at least <see cref="ConnectionConfig.MinGpsStep"/> apart, and
/// takes the heading from the newest fix back to the first stored fix at least
/// <see cref="ConnectionConfig.FixToFixDistance"/> away. With an IMU, the IMU
/// heading plus an offset is used; each new GPS heading nudges that offset by the
/// fusion weight, so the IMU is slowly pulled onto GPS.</item>
/// <item><b>Dual</b>: the dual-antenna heading plus
/// <see cref="ConnectionConfig.DualHeadingOffset"/>. With
/// <see cref="ConnectionConfig.AutoDualFix"/> on and the speed above
/// <see cref="ConnectionConfig.DualSwitchSpeed"/> (km/h), it switches to Fix
/// with the dual heading standing in for the IMU. Only a fix that carries a
/// dual-antenna heading ($PAOGI) is used this way: a $PANDA fix's heading is the
/// IMU heading, so with Dual on it takes the Fix path, exactly as with Dual off,
/// and <see cref="IsDualHeadingMissing"/> is raised (#157). AgIO never puts
/// PANDA's heading in headingTrueDual.</item>
/// </list>
///
/// Reverse detection (#125), when <see cref="ConnectionConfig.ReverseDetection"/> is
/// on: with an IMU, a fix-to-fix heading more than 90° off the IMU heading means
/// reversing; without one, a filtered fix-to-fix change of more than 90° does (and
/// while that filter is still settling, <see cref="IsChangingDirection"/> holds the
/// heading). In Dual the travel over <see cref="ConnectionConfig.DualReverseDistance"/>
/// is compared with the antenna heading. While reversing the heading is flipped so it
/// still points the way the vehicle faces.
///
/// Dual heading check: every <see cref="DualCheckDistance"/> of travel the dual heading is
/// also held against the direction the antenna moved. Reversing reads as along it, but a
/// heading across it (an offset 90° out: antennas front to back set up as side by side)
/// raises <see cref="IsDualHeadingOffTravel"/>, and AutoSteer won't steer with it: guidance
/// would steer for a tractor driving across its line. A 180° error reads as reversing.
///
/// The dual heading lost with Dual GPS on (trees over one antenna, the second antenna's cable, a
/// receiver that drops its heading solution): a fix without it that comes within
/// <see cref="DualKeptGapSeconds"/> of one that had it goes on, on the Fix path, from the heading and
/// the reverse state the antennas last gave, with the IMU's offset set on that heading. Started from
/// nothing there, the first move after it was taken as forwards, so a vehicle backing just then faced
/// the wrong way round, and with an IMU the heading until that first move was the IMU's own, from its
/// own zero. Not after the fixes stopped for longer, nor from another position source
/// (<see cref="AnotherSource"/>): started from nothing, as before (#157). And the dual heading
/// standing in for the IMU (<see cref="ConnectionConfig.AutoDualFix"/>) is the first heading itself,
/// never the first move's, and is not read with an offset learned for the IMU while it was missing.
///
/// Not ported: the forward/reverse steer-angle heading compensation. AgOpenGPS
/// also corrects the fix for antenna offset and roll before taking the fix-to-fix
/// heading; AgOpenWeb applies that transform after this stage, on the raw fixes.
/// </summary>
public class GpsHeadingFusionService : IGpsHeadingFusionService
{
    private const int TotalFixSteps = 10;           // AgOpenGPS totalFixSteps
    private const double StartSpeedKmh = 1.5;       // no first heading below this (AgOpenGPS)
    private const double HalfPi = Math.PI / 2;      // AgOpenGPS uses 1.57
    /// <summary>The web slider stores the GPS share, 0–1. AgOpenGPS's slider is GPS %
    /// 0–100 with weight = % × 0.002, so weight = share × 0.2 (default 0.3 → 0.06).</summary>
    public const double FusionShareToWeight = 0.2;

    private readonly ConfigurationStore _configStore;

    public GpsHeadingFusionService(ConfigurationStore configStore)
    {
        _configStore = configStore;
    }

    private ConnectionConfig Connections => _configStore.Connections;

    private struct StepFix { public double E, N; public bool IsSet; }
    private readonly StepFix[] _steps = new StepFix[TotalFixSteps];

    private bool _isFirstHeadingSet;
    private bool _hasHeading;        // a Fix or Dual heading has been output at least once
    private StepFix _startFix;       // where the run towards a first heading began
    private bool _lastWasDual;       // the previous fix took its heading from the dual antenna
    private volatile bool _resetDirectionRequested;
    private double _gpsHeading;      // radians, last fix-to-fix heading
    private double _fixHeading;      // radians, the output
    private double _imuGpsOffset;    // radians, IMU → GPS alignment
    private double _filteredDelta;   // radians, no-IMU reverse filter
    private bool _isReverseWithImu;
    private bool _hasReverseFix;
    private double _reverseFixE, _reverseFixN;

    // The dual heading lost with Dual GPS on.
    private bool _lastFixDual;       // the last fix carried the dual-antenna heading, with Dual GPS on
    private bool _hasFixStamp;       // a fix was fused before
    private long _fixStamp;          // ... then, on the monotonic clock
    private bool _anotherSource;     // the next fix comes from another position source than the last
    private bool _imuOffsetOwed;     // the dual heading was kept at a fix with no IMU heading to set on it
    private bool _offsetIsDuals;     // the IMU offset is the one of the dual heading standing in for it

    /// <summary>A fix with no dual-antenna heading that comes within this long of one that had it goes
    /// on from the heading the antennas last gave, s (the monotonic clock). After a longer silence (the
    /// module off and on, the key off) the vehicle may have been moved: the heading is learned again.</summary>
    public const double DualKeptGapSeconds = 2.0;

    /// <inheritdoc/>
    public void AnotherSource() => _anotherSource = true;

    /// <summary>Travel over which the dual heading is held against the direction moved, m.</summary>
    public const double DualCheckDistance = 2.0;
    /// <summary>Slower than this, the direction moved says too little, km/h.</summary>
    public const double DualCheckSpeedKmh = 2.0;
    /// <summary>A dual heading further than this from the direction of travel on two checks
    /// in a row is wrong, degrees. A tight turn with the antenna ahead of the rear axle moves
    /// it up to about 35° sideways; the offsets people get wrong are 90° out.</summary>
    public const double DualOffTravelLimitDeg = 60;
    private const double DualOffTravelClearDeg = 45;

    private bool _hasCheckFix;
    private double _checkE, _checkN, _checkDual, _checkOffset;
    private int _offTravelChecks;

    /// <summary>How far the dual heading (with its offset) was from the direction the antenna
    /// moved at the last check, degrees 0–90; reversing reads as along it. NaN until measured,
    /// and while the heading doesn't come from the dual antenna.</summary>
    public double DualHeadingOffTravelDeg { get; private set; } = double.NaN;

    /// <summary>True when the dual heading was more than <see cref="DualOffTravelLimitDeg"/>
    /// across the direction of travel on two checks in a row: its offset doesn't match how
    /// the antennas are mounted. Cleared by a check along it, by a new offset, and while the
    /// heading doesn't come from the dual antenna.</summary>
    public bool IsDualHeadingOffTravel { get; private set; }

    /// <summary>Last fix-to-fix GPS heading, degrees (AgOpenGPS gpsHeading) — heading chart.</summary>
    public double GpsHeadingDeg => _gpsHeading * 180.0 / Math.PI;

    /// <summary>IMU heading + offset, degrees, or NaN with no IMU (AgOpenGPS imuCorrected).</summary>
    public double ImuCorrectedDeg { get; private set; } = double.NaN;

    /// <summary>True while the vehicle is detected as reversing (#125).</summary>
    public bool IsReverse { get; private set; }

    /// <summary>True while a single antenna with no IMU can't yet tell whether the
    /// vehicle changed direction; AgOpenGPS stops steering meanwhile.</summary>
    public bool IsChangingDirection { get; private set; }

    /// <summary>True while Dual GPS is on but the fixes carry no dual-antenna
    /// heading ($PANDA), so the single-antenna heading is used instead (#157).</summary>
    public bool IsDualHeadingMissing { get; private set; }

    /// <summary>How long after the first position a receiver gets to resolve its
    /// dual-antenna heading before <see cref="IsDualHeadingWarning"/> is raised (#313).</summary>
    public static readonly TimeSpan DualHeadingGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WarningDataGap = TimeSpan.FromSeconds(2);

    private bool _dualHeadingSeen;        // since the receiver last had no position
    private DateTime? _positionSince;     // first fix with a position and no dual heading
    private DateTime _lastWarningUpdate;

    /// <summary>True when <see cref="IsDualHeadingMissing"/> is worth telling the
    /// operator about (#313): the receiver has a position, and its dual heading
    /// either was there and went away, or hasn't come within
    /// <see cref="DualHeadingGrace"/>. A receiver starting up has no position and so
    /// no heading yet; that is not a fault.</summary>
    public bool IsDualHeadingWarning { get; private set; }

    public void UpdateDualHeadingWarning(int fixQuality)
    {
        DateTime now = Clock.Current.Now;
        // No position, or the data stopped (module powered off): the receiver starts over.
        if (fixQuality <= 0 || now - _lastWarningUpdate > WarningDataGap)
        {
            _dualHeadingSeen = false;
            _positionSince = null;
        }
        _lastWarningUpdate = now;

        if (!IsDualHeadingMissing)
        {
            if (fixQuality > 0) _dualHeadingSeen = true;
            _positionSince = null;
            IsDualHeadingWarning = false;
            return;
        }
        if (fixQuality <= 0)
        {
            IsDualHeadingWarning = false;
            return;
        }
        _positionSince ??= now;
        IsDualHeadingWarning = _dualHeadingSeen || now - _positionSince.Value >= DualHeadingGrace;
    }

    public double FuseHeading(double gpsHeading, double imuHeading, bool imuValid,
                              double speedMs, double easting, double northing,
                              bool hasDualHeading)
    {
        var con = Connections;
        double speedKmh = Math.Abs(speedMs) * 3.6;

        // Did the fix before this one carry the dual heading, from this position source, a moment
        // ago? That is what a fix without the dual heading goes on from.
        var clock = Clock.Current;
        long stamp = clock.GetTimestamp();
        double since = _hasFixStamp ? clock.ElapsedSeconds(_fixStamp, stamp) : double.NaN;
        bool dualJustBefore = _lastFixDual && !_anotherSource && since >= 0 && since <= DualKeptGapSeconds;
        _fixStamp = stamp; _hasFixStamp = true;
        _anotherSource = false;
        _lastFixDual = con.IsDualGps && hasDualHeading;

        // The IMU heading this fix, if any (radians).
        double? imu = imuValid ? ToRad(imuHeading) : null;

        // Dual GPS on, but this fix has no antenna heading ($PANDA: the heading field
        // is the IMU's). Don't treat it as one: fall through to Fix, as with Dual off.
        bool wasMissing = IsDualHeadingMissing;
        IsDualHeadingMissing = con.IsDualGps && !hasDualHeading;
        if (!IsDualHeadingMissing) _imuOffsetOwed = false;
        if (IsDualHeadingMissing && !wasMissing)
        {
            if (dualJustBefore && _hasHeading && _isFirstHeadingSet)
            {
                // The antennas said where the vehicle faces a moment ago: Fix goes on from there.
                KeepDualHeading(imu);
            }
            else
            {
                // No dual heading to go on from (#157): restart Fix, so the IMU offset snaps onto
                // the first fix-to-fix heading. Otherwise the raw IMU heading meets the travel
                // heading and reads as reverse.
                _hasReverseFix = false;
                _isFirstHeadingSet = false;
                _imuOffsetOwed = false;
                Reset();
            }
        }

        // Reset Direction (the operator tapped the vehicle): start over as if no heading
        // had been learned. Applied here, on the thread that runs the fusion.
        if (_resetDirectionRequested)
        {
            _resetDirectionRequested = false;
            if (!_lastWasDual)
            {
                _isFirstHeadingSet = false;
                IsReverse = _isReverseWithImu = IsChangingDirection = false;
                _filteredDelta = 0;
                _imuOffsetOwed = false;
                Reset();
            }
        }

        // The dual heading was kept at a fix with no IMU heading, and here is the first one: its
        // offset is set on the heading held since, as it would have been at that fix.
        if (_imuOffsetOwed && imu is double owed)
        {
            _imuGpsOffset = Wrap(AngleDelta(owed, _fixHeading));
            _isReverseWithImu = IsReverse;
            _imuOffsetOwed = false;
        }

        ImuCorrectedDeg = imu is double ir ? Wrap(ir + _imuGpsOffset) * 180.0 / Math.PI : double.NaN;

        bool useFix = true;
        bool standsIn = false;            // the dual heading stands in for the IMU this fix
        if (!(con.IsDualGps && hasDualHeading)) ClearDualCheck();
        if (con.IsDualGps && hasDualHeading)
        {
            double dual = Wrap(ToRad(gpsHeading + con.DualHeadingOffset));
            CheckDualAgainstTravel(dual, easting, northing, speedKmh, con.DualHeadingOffset);
            if (con.AutoDualFix && speedKmh > con.DualSwitchSpeed)
            {
                imu = dual;                       // dual stands in for the IMU
                standsIn = true;
            }
            else
                useFix = false;

            if (!useFix)
            {
                // Dual: the antenna heading is the heading. Keep the step history
                // current so a switch to Fix picks up smoothly (AgOpenGPS does too).
                IsChangingDirection = false;
                DetectDualReverse(dual, easting, northing, con.DualReverseDistance);
                _isFirstHeadingSet = _hasHeading = true;
                _lastWasDual = true;
                _fixHeading = _gpsHeading = dual;
                PushStep(easting, northing);
                _hasPrevFix = false;          // the dual heading takes no fix-to-fix heading
                return Output(_fixHeading);
            }
        }

        // ── Fix ──────────────────────────────────────────────────────────
        _lastWasDual = false;
        if (standsIn)
        {
            // The dual heading standing in for the IMU is where the vehicle faces: it is not read
            // with an offset learned for the IMU itself while the dual heading was missing (the
            // IMU's zero is its own, so the heading was that far out and forwards could read as
            // reverse).
            if (!_offsetIsDuals)
            {
                _imuGpsOffset = 0;
                _offsetIsDuals = true;
            }
        }
        else
        {
            _offsetIsDuals = false;
        }

        // A position jump: the receiver changed its solution (another base, a re-fix) and the
        // reported position moved sideways while the tractor drove on. A heading taken across
        // it turned 57° for a 1 m jump (GPS/NTRIP scenarios, JUMP-HEADING-SPIKE) and AutoSteer
        // put the wheels to 35°. The step history starts again from the new position and the
        // heading is kept until the next FixToFixDistance of travel; the new position itself
        // is followed (it is where the receiver says the tractor is). AgOpenGPS's own jump
        // check is commented out.
        double jE = easting - _prevFixE, jN = northing - _prevFixN;
        bool jumped = _hasPrevFix && _hasHeading && IsSidewaysJump(jE, jN, _fixHeading);
        _prevFixE = easting; _prevFixN = northing; _hasPrevFix = true;
        if (jumped)
        {
            LastJumpM = Math.Sqrt(jE * jE + jN * jN);
            JumpCount++;
            Reset();
            PushStep(easting, northing);
            return ByPass(gpsHeading, imu);
        }
        if (standsIn && !_isFirstHeadingSet && imu is double facing)
        {
            // No first heading yet (started with the vehicle already above the switch speed, Reset
            // Direction) and the antennas say where it faces: that is the first heading. The first
            // move taken as forwards locked the offset half a turn out when the vehicle was backing.
            StartFrom(facing, easting, northing, imu);
            return Output(_fixHeading);
        }
        if (!_isFirstHeadingSet)
        {
            // Too slow to tell a direction: the run towards a first heading starts again
            // from wherever the vehicle next gets going, not from where it last stood.
            if (speedKmh < StartSpeedKmh) _startFix = default;
            if (speedKmh < StartSpeedKmh || !TryStartHeading(easting, northing, imu))
                return ByPass(gpsHeading, imu);
            return Output(_fixHeading);
        }

        // How far since the last stored fix. Too close → keep the current heading.
        if (!_steps[0].IsSet || Dist2(_steps[0], easting, northing) < Sq(con.MinGpsStep))
        {
            if (!_steps[0].IsSet) PushStep(easting, northing);
            return ByPass(gpsHeading, imu);
        }

        // Newest stored fix at least FixToFixDistance back.
        double minHeadingDist2 = Sq(con.FixToFixDistance);
        int stepIdx = -1;
        double d2 = 0;
        for (int i = 0; i < TotalFixSteps; i++)
        {
            if (!_steps[i].IsSet) break;
            d2 = Dist2(_steps[i], easting, northing);
            stepIdx = i;
            if (d2 > minHeadingDist2) break;
        }
        if (stepIdx < 0 || d2 < minHeadingDist2 * 0.5)
            return ByPass(gpsHeading, imu);   // not stored, like AgOpenGPS

        double newHeading = Wrap(Math.Atan2(easting - _steps[stepIdx].E, northing - _steps[stepIdx].N));

        if (imu is double imuRad)
        {
            // Reverse: travel more than 90° off where the IMU says we face.
            IsChangingDirection = false;
            if (con.ReverseDetection
                && Math.Abs(AngleDelta(Wrap(imuRad + _imuGpsOffset), newHeading)) > HalfPi)
            {
                IsReverse = _isReverseWithImu = true;
                newHeading = Wrap(newHeading + Math.PI);
            }
            else
            {
                IsReverse = _isReverseWithImu = false;
            }
            _gpsHeading = newHeading;

            // Nudge the IMU offset toward GPS by the fusion weight (a slow 0.02
            // while reversing, as AgOpenGPS does).
            double w = _isReverseWithImu ? 0.02 : FusionWeight;
            _imuGpsOffset = Wrap(_imuGpsOffset + AngleDelta(imuRad + _imuGpsOffset, _gpsHeading) * w);
            _fixHeading = Wrap(imuRad + _imuGpsOffset);
        }
        else
        {
            if (con.ReverseDetection)
            {
                // Reverse without an IMU: the fix-to-fix heading turns ~180° against
                // the last one. Filter it; while the filter hasn't caught up with
                // the latest change we can't tell yet, so hold the heading.
                double delta = Math.Abs(AngleDelta(_gpsHeading, newHeading));
                _filteredDelta = delta * 0.2 + _filteredDelta * 0.8;
                IsChangingDirection = Math.Abs(_filteredDelta - delta) > 0.5;
                if (IsChangingDirection)
                    return ByPass(gpsHeading, imu);   // not stored, like AgOpenGPS

                IsReverse = _filteredDelta > HalfPi;
                if (IsReverse) newHeading = Wrap(newHeading + Math.PI);
            }
            else
            {
                IsReverse = IsChangingDirection = false;
            }
            _fixHeading = _gpsHeading = newHeading;
        }

        PushStep(easting, northing);
        _hasHeading = true;
        return Output(_fixHeading);
    }

    // Dual reverse (AgOpenGPS): every DualReverseDistance of travel, compare the
    // direction moved with the antenna heading; more than ~115° apart = reversing.
    private void DetectDualReverse(double dualHeading, double easting, double northing, double distance)
    {
        if (!_hasReverseFix)
        {
            _reverseFixE = easting; _reverseFixN = northing; _hasReverseFix = true;
            return;
        }
        if (Dist2(new StepFix { E = _reverseFixE, N = _reverseFixN }, easting, northing) <= Sq(distance))
            return;
        double moved = Wrap(Math.Atan2(easting - _reverseFixE, northing - _reverseFixN));
        IsReverse = Math.Abs(AngleDelta(dualHeading, moved)) > 2.0;
        _reverseFixE = easting; _reverseFixN = northing;
    }

    // Dual heading check: the mean dual heading over the last DualCheckDistance of travel
    // against the direction moved, folded so that reversing reads as along it.
    private void CheckDualAgainstTravel(double dual, double easting, double northing, double speedKmh, double offset)
    {
        if (offset != _checkOffset)
        {
            ClearDualCheck();       // a new offset is judged afresh
            _checkOffset = offset;
        }
        if (speedKmh < DualCheckSpeedKmh)
        {
            _hasCheckFix = false;   // start again from where it next gets going
            return;
        }
        if (!_hasCheckFix)
        {
            SetCheckFix(dual, easting, northing);
            return;
        }
        double d2 = Dist2(new StepFix { E = _checkE, N = _checkN }, easting, northing);
        if (d2 < Sq(DualCheckDistance)) return;
        if (d2 > Sq(5 * DualCheckDistance))
        {
            SetCheckFix(dual, easting, northing);   // a jump (simulator, new plane), not travel
            return;
        }
        double moved = Wrap(Math.Atan2(easting - _checkE, northing - _checkN));
        double mean = Wrap(_checkDual + AngleDelta(_checkDual, dual) / 2);
        double off = Math.Abs(AngleDelta(mean, moved));
        off = Math.Min(off, Math.PI - off) * 180.0 / Math.PI;
        DualHeadingOffTravelDeg = off;
        if (off > DualOffTravelLimitDeg)
        {
            if (++_offTravelChecks >= 2) IsDualHeadingOffTravel = true;
        }
        else
        {
            _offTravelChecks = 0;
            if (off < DualOffTravelClearDeg) IsDualHeadingOffTravel = false;
        }
        SetCheckFix(dual, easting, northing);
    }

    private void SetCheckFix(double dual, double easting, double northing)
    {
        _checkE = easting; _checkN = northing; _checkDual = dual; _hasCheckFix = true;
    }

    private void ClearDualCheck()
    {
        _hasCheckFix = false;
        _offTravelChecks = 0;
        IsDualHeadingOffTravel = false;
        DualHeadingOffTravelDeg = double.NaN;
    }

    /// <summary>Fusion weight per GPS heading update (AgOpenGPS fusionWeight).</summary>
    private double FusionWeight => Math.Clamp(Connections.HeadingFusionWeight, 0, 1) * FusionShareToWeight;

    /// <summary>
    /// Forget the stored fixes, e.g. when the local plane changes and old fixes are
    /// in another frame. The current heading and IMU offset are kept, so heading
    /// holds until the new frame has enough travel for a fix-to-fix heading.
    /// </summary>
    public void Reset()
    {
        for (int i = 0; i < TotalFixSteps; i++) _steps[i] = default;
        _hasReverseFix = false;
        _hasCheckFix = false;
        _startFix = default;
    }

    /// <summary>
    /// Learn the direction again from the next forward travel: forget the first heading,
    /// the reverse state and the stored fixes, as AgOpenGPS does when the vehicle is tapped
    /// ("Reset Direction, drive forward"). For when the first heading was taken while the
    /// vehicle was backing: with an IMU every forward metre after that reads as reverse
    /// until this is done. The heading on screen holds until the new one is learned.
    /// Ignored while the heading comes from the dual antenna. Safe to call from any thread;
    /// it takes effect on the next fix.
    /// </summary>
    public void ResetDirection() => _resetDirectionRequested = true;

    // First heading: from where this run above the start speed began to the first fix far
    // enough from it (the same reach a fix-to-fix heading needs); the IMU offset is snapped
    // straight onto it (AgOpenGPS "Start").
    //
    // AgOpenGPS takes it from three consecutive fixes whatever their spacing. At 10 Hz and
    // the 1.5 km/h start speed that is 8 cm of travel, which GPS noise can turn into a
    // heading pointing backwards; with an IMU the offset then locks 180° out and forward
    // travel reads as reverse from there on (PR #249).
    private bool TryStartHeading(double easting, double northing, double? imu)
    {
        if (!_startFix.IsSet)
        {
            _startFix = new StepFix { E = easting, N = northing, IsSet = true };
            PushStep(easting, northing);
            return false;
        }

        if (Dist2(_startFix, easting, northing) < Sq(Connections.FixToFixDistance) * 0.5)
        {
            // Keep the step history filling, as it will be needed after the start.
            if (Dist2(_steps[0], easting, northing) >= Sq(Connections.MinGpsStep))
                PushStep(easting, northing);
            return false;
        }

        PushStep(easting, northing);
        _gpsHeading = Wrap(Math.Atan2(easting - _startFix.E, northing - _startFix.N));
        _fixHeading = _gpsHeading;
        if (imu is double imuRad)
        {
            _imuGpsOffset = Wrap(AngleDelta(imuRad, _gpsHeading));
            _fixHeading = Wrap(imuRad + _imuGpsOffset);
        }
        _isFirstHeadingSet = _hasHeading = true;
        return true;
    }

    // The dual heading has just stopped coming with Dual GPS on: the Fix path goes on from the
    // heading and the reverse state the antennas last gave, instead of starting from nothing. The
    // IMU's offset is set on that heading (the dual path never learned it: the IMU's zero is its
    // own), or owed until the IMU's heading comes; without an IMU the filter that tells reverse
    // starts in the state the antennas read. The stored fixes start again here, so no heading is
    // taken across the fix the dual heading was lost at: where the receiver lost its position with
    // it, that fix is nowhere.
    private void KeepDualHeading(double? imu)
    {
        _gpsHeading = _fixHeading;
        _filteredDelta = IsReverse ? Math.PI : 0;
        _isReverseWithImu = IsReverse;
        IsChangingDirection = false;
        _offsetIsDuals = false;
        _imuOffsetOwed = imu is null;
        if (imu is double imuRad) _imuGpsOffset = Wrap(AngleDelta(imuRad, _fixHeading));
        Reset();
    }

    // A first heading that is given, not learned from a first move: the IMU's offset is snapped
    // onto it, the step history starts here, and the vehicle is taken as going forwards until a
    // fix-to-fix heading says otherwise.
    private void StartFrom(double headingRad, double easting, double northing, double? imu)
    {
        _gpsHeading = _fixHeading = Wrap(headingRad);
        if (imu is double imuRad) _imuGpsOffset = Wrap(AngleDelta(imuRad, _fixHeading));
        _filteredDelta = 0;
        IsReverse = _isReverseWithImu = IsChangingDirection = false;
        Reset();
        PushStep(easting, northing);
        _isFirstHeadingSet = _hasHeading = true;
        _imuOffsetOwed = false;
    }

    // No new fix-to-fix heading this time. With an IMU, heading follows it (plus the
    // offset); otherwise hold the last heading, or pass the sentence heading through
    // until there has ever been one. A restart (Dual → $PANDA, #157) forgets the stored
    // fixes but not the heading: with no IMU, $PANDA's heading field is 0, and showing
    // it would swing the tractor to north at every stop until the next fix-to-fix heading.
    private double ByPass(double sentenceHeadingDeg, double? imu)
    {
        if (imu is double imuRad)
            _fixHeading = Wrap(imuRad + _imuGpsOffset);
        else if (!_hasHeading)
            return Output(ToRad(sentenceHeadingDeg));
        return Output(_fixHeading);
    }

    private double Output(double headingRad)
    {
        double deg = headingRad * 180.0 / Math.PI;
        deg %= 360.0;
        if (deg < 0) deg += 360.0;
        return deg;
    }

    /// <summary>A step sideways to the heading of at least this much between two fixes, and
    /// more than half as large as the step along it, is a position jump, m. Driving never moves
    /// the antenna that far sideways from one fix to the next: a 10 m radius turn at 30 km/h
    /// and 5 Hz moves it 0.14 m.</summary>
    public const double JumpSidewaysM = 0.5;

    private bool _hasPrevFix;
    private double _prevFixE, _prevFixN;

    /// <summary>How many position jumps the heading was kept across (<see cref="JumpSidewaysM"/>).</summary>
    public int JumpCount { get; private set; }

    /// <summary>The size of the last position jump, m.</summary>
    public double LastJumpM { get; private set; }

    private static bool IsSidewaysJump(double dE, double dN, double heading)
    {
        double along = dE * Math.Sin(heading) + dN * Math.Cos(heading);
        double across = dE * Math.Cos(heading) - dN * Math.Sin(heading);
        return Math.Abs(across) >= JumpSidewaysM && Math.Abs(across) > 0.5 * Math.Abs(along);
    }

    private void PushStep(double e, double n)
    {
        for (int i = TotalFixSteps - 1; i > 0; i--) _steps[i] = _steps[i - 1];
        _steps[0] = new StepFix { E = e, N = n, IsSet = true };
    }

    /// <summary>Signed smallest angle that takes <paramref name="from"/> to
    /// <paramref name="to"/>, in (-π, π] — what AgOpenGPS's gyroDelta folding computes.</summary>
    internal static double AngleDelta(double from, double to)
    {
        double d = (to - from) % (2 * Math.PI);
        if (d > Math.PI) d -= 2 * Math.PI;
        else if (d <= -Math.PI) d += 2 * Math.PI;
        return d;
    }

    private static double Wrap(double rad)
    {
        rad %= 2 * Math.PI;
        return rad < 0 ? rad + 2 * Math.PI : rad;
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
    private static double Sq(double v) => v * v;
    private static double Dist2(StepFix s, double e, double n) => Sq(e - s.E) + Sq(n - s.N);
}
