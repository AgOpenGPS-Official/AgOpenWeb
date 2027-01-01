// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Pipeline;

namespace AgOpenWeb.Services.Tests.Gps;

/// <summary>
/// Two antennas, and their heading stops coming (trees, the second antenna's cable, a receiver that
/// lost its heading solution) with Dual GPS on. The app then works as with one antenna, and it started
/// that from nothing: the first move after it was taken as forwards, so a tractor backing just then
/// faced the wrong way round, and with an IMU the heading was the IMU's own, from its own zero, until
/// the first 0.35 m were driven. Now the antennas' last heading is the heading it goes on from.
/// </summary>
[TestFixture]
[NonParallelizable] // two tests set the global clock
public class DualHeadingLostTests
{
    private ConfigurationStore _config = null!;
    private GpsHeadingFusionService _fusion = null!;
    private const double Walk = 0.8;    // m/s = 2.9 km/h, above the 1.5 km/h start speed
    private const double Faces = 90;    // the tractor faces east all along
    private const double ImuZero = 200; // what the IMU reads then: it started from its own zero

    [SetUp]
    public void SetUp()
    {
        _config = new ConfigurationStore();
        var c = _config.Connections;
        c.IsDualGps = true;
        c.AutoDualFix = false;
        c.DualHeadingOffset = 0;
        c.DualSwitchSpeed = 1.2;
        c.DualReverseDistance = 0.25;
        c.MinGpsStep = 0.05;
        c.FixToFixDistance = 0.5;
        c.HeadingFusionWeight = 0.3;
        c.ReverseDetection = true;
        _fusion = new GpsHeadingFusionService(_config);
        _e = 0;
        _worstOff = 0;
        _sawForwards = _sawReverse = false;
    }

    [TearDown]
    public void ResetClock() => Clock.Reset();

    private double _e;          // the antenna's easting, m (the tractor drives along the east axis)
    private double _worstOff;   // the furthest the heading was from the way the tractor faces, degrees
    private bool _sawForwards, _sawReverse;

    // A fix with the antennas' heading ($PAOGI: no IMU heading in it), the antenna this far east of the last one.
    private double Dual(double step, double speed = Walk, double heading = Faces)
    {
        _e += step;
        return Seen(_fusion.FuseHeading(heading, 0, false, speed, _e, 0, true));
    }

    // A fix without it: a $PANDA with the IMU's heading, or a $PAOGI with its heading field empty (no IMU heading).
    private double Lost(double step, double? imu, double speed = Walk)
    {
        _e += step;
        return Seen(_fusion.FuseHeading(imu ?? 0, imu ?? 0, imu.HasValue, speed, _e, 0, false));
    }

    private double Seen(double heading)
    {
        _worstOff = Math.Max(_worstOff, Off(heading, Faces));
        if (_fusion.IsReverse) _sawReverse = true; else _sawForwards = true;
        return heading;
    }

    // Driven this far east (west when under 0, the tractor still facing east), a fix every 8 cm.
    private void DriveDual(double metres, double speed = Walk)
    {
        for (int i = 0; i < (int)Math.Round(Math.Abs(metres) / 0.08); i++) Dual(Math.Sign(metres) * 0.08, speed);
    }

    private double DriveLost(double metres, double? imu, double speed = Walk)
    {
        double h = double.NaN;
        for (int i = 0; i < (int)Math.Round(Math.Abs(metres) / 0.08); i++) h = Lost(Math.Sign(metres) * 0.08, imu, speed);
        return h;
    }

    private void Watch()
    {
        _worstOff = 0;
        _sawForwards = _sawReverse = false;
    }

    private static double Off(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    // ── Backing when the antennas' heading goes ──────────────────────────────────────────────────

    [TestCase(true)]
    [TestCase(false)]
    public void Stopped_the_antennas_heading_lost_and_then_backed_the_tractor_is_not_turned_round(bool withImu)
    {
        double? imu = withImu ? ImuZero : null;
        DriveDual(3);
        Dual(0, speed: 0);

        Watch();
        Lost(0, imu, speed: 0);
        double h = DriveLost(-3, imu);

        Assert.That(_worstOff, Is.LessThan(1), "the tractor faces east at every fix, as the antennas last said");
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.True, "and backing is read as backing");
        Assert.That(_fusion.IsDualHeadingMissing, Is.True, "the operator is still told the antennas' heading is missing");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Lost_in_the_middle_of_backing_the_tractor_goes_on_backing(bool withImu)
    {
        double? imu = withImu ? ImuZero : null;
        DriveDual(2);
        DriveDual(-2);
        Assume.That(_fusion.IsReverse, Is.True, "the antennas read the backing");

        Watch();
        double h = DriveLost(-3, imu);

        Assert.That(_worstOff, Is.LessThan(1));
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_sawForwards, Is.False, "never read as going forwards on the way");
    }

    // ── Going forwards when it goes ──────────────────────────────────────────────────────────────

    [Test]
    public void Lost_going_forwards_with_an_IMU_the_heading_never_goes_to_the_IMUs_own_zero()
    {
        // The IMU's heading comes only once the antennas' is gone (a $PAOGI carries none), from its own zero.
        DriveDual(3, speed: 1.7);

        Watch();
        double h = DriveLost(3, ImuZero, speed: 1.7);

        Assert.That(_worstOff, Is.LessThan(1), "at every fix: AutoSteer steers by this heading");
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_sawReverse, Is.False);
    }

    [Test]
    public void Lost_going_forwards_without_an_IMU_the_heading_goes_on()
    {
        DriveDual(3, speed: 1.7);

        Watch();
        double h = DriveLost(3, null, speed: 1.7);

        Assert.That(_worstOff, Is.LessThan(1));
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_sawReverse, Is.False);
    }

    [Test]
    public void Stopped_after_backing_the_antennas_heading_lost_and_then_forwards_with_an_IMU()
    {
        // The antennas' reverse state stays as it was while the tractor stands: it stopped after backing.
        DriveDual(2);
        DriveDual(-2);
        Dual(0, speed: 0);

        Lost(0, ImuZero, speed: 0);
        Watch();
        double h = DriveLost(3, ImuZero);

        Assert.That(_worstOff, Is.LessThan(1));
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.False, "an IMU tells forwards from the first fix-to-fix heading");
    }

    [Test]
    public void Stopped_after_backing_the_antennas_heading_lost_and_then_forwards_without_an_IMU()
    {
        DriveDual(2);
        DriveDual(-2);
        Dual(0, speed: 0);

        Lost(0, null, speed: 0);
        Watch();
        double h = DriveLost(3, null);

        Assert.That(_worstOff, Is.LessThan(1), "held while the change of direction is being told, then forwards");
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.False);
        Assert.That(_fusion.IsChangingDirection, Is.False);
    }

    [Test]
    public void An_IMU_whose_heading_comes_a_few_fixes_later_is_set_on_the_heading_kept_then()
    {
        DriveDual(3);
        Lost(0, null, speed: 0);
        Lost(0, null, speed: 0);

        Watch();
        Lost(0, ImuZero, speed: 0);
        double h = DriveLost(-3, ImuZero);

        Assert.That(_worstOff, Is.LessThan(1), "not the IMU's own zero, and not read against it");
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.True);
    }

    // ── The antennas' heading standing in for the IMU (Auto dual fix) ────────────────────────────

    [Test]
    public void The_dual_heading_standing_in_for_the_IMU_and_lost_at_speed_the_heading_goes_on()
    {
        // Auto dual fix: above the switch speed the antennas' heading stands in for the IMU on the fix-to-fix path.
        _config.Connections.AutoDualFix = true;
        DriveDual(4, speed: 1.7);

        Watch();
        double h = DriveLost(3, ImuZero, speed: 1.7);

        Assert.That(_worstOff, Is.LessThan(1), "the real IMU's offset is set on the heading kept, not left as the antennas' was");
        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_sawReverse, Is.False);
    }

    [Test]
    public void With_the_antennas_heading_standing_in_for_the_IMU_a_start_while_backing_is_not_turned_round()
    {
        // The app started (or the heading started again) with the tractor already backing above the switch speed:
        // the first heading was the first move's, taken as forwards, with the antennas saying where it faces.
        _config.Connections.AutoDualFix = true;

        DriveDual(-3, speed: 1.7);

        Assert.That(_worstOff, Is.LessThan(1), "the antennas' heading is the heading from the first fix");
        Assert.That(_fusion.IsReverse, Is.True);

        // Slower, the antennas' own heading; faster again and forwards: still the right way round.
        Dual(0, speed: 0);
        Watch();
        DriveDual(3, speed: 1.7);
        Assert.That(_worstOff, Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.False);
    }

    [Test]
    public void The_antennas_heading_back_and_standing_in_for_the_IMU_is_not_read_with_the_IMUs_offset()
    {
        // While the antennas' heading was gone the IMU's offset was learned (its zero is 110 degrees from north).
        // Back, and above the switch speed, the antennas' heading stands in for the IMU: that offset is not its own.
        _config.Connections.AutoDualFix = true;
        DriveDual(3, speed: 1.7);
        DriveLost(3, ImuZero, speed: 1.7);

        Watch();
        DriveDual(3, speed: 1.7);

        Assert.That(_worstOff, Is.LessThan(1));
        Assert.That(_sawReverse, Is.False);
    }

    // ── What stays as it was ─────────────────────────────────────────────────────────────────────

    [Test]
    public void The_antennas_heading_back_is_the_heading_again()
    {
        DriveDual(3);
        DriveLost(-2, ImuZero);

        // Turned on the spot meanwhile (it can't be, but the antennas say): their heading is taken as it comes.
        double h = Dual(0.08, heading: 135);

        Assert.That(h, Is.EqualTo(135).Within(1e-9));
        Assert.That(_fusion.IsDualHeadingMissing, Is.False);
    }

    [Test]
    public void Reset_Direction_still_starts_over_once_the_antennas_heading_is_gone()
    {
        DriveDual(3);
        DriveLost(-1, ImuZero);

        // The operator's tap is taken, as with one antenna: the next move is the forward one.
        _fusion.ResetDirection();
        double h = DriveLost(-3, ImuZero);

        Assert.That(Off(h, Faces + 180), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.False);
    }

    [Test]
    public void After_the_fixes_stopped_for_a_while_it_is_not_kept()
    {
        // The module off and on again: the tractor may have been moved meanwhile. As before: learned from the first
        // move, taken as forwards.
        var clock = new TestClock(new DateTime(2026, 12, 23, 9, 0, 0));
        Clock.Set(clock);
        DriveDual(3);
        Dual(0, speed: 0);

        clock.Advance(TimeSpan.FromSeconds(GpsHeadingFusionService.DualKeptGapSeconds + 1));
        Lost(0, ImuZero, speed: 0);
        double h = DriveLost(-3, ImuZero);

        Assert.That(Off(h, Faces + 180), Is.LessThan(1), "the first move is taken as forwards, as with one antenna");
        Assert.That(_fusion.IsReverse, Is.False);
    }

    [Test]
    public void Within_the_time_a_fix_may_be_late_it_is_kept()
    {
        var clock = new TestClock(new DateTime(2026, 12, 23, 9, 0, 0));
        Clock.Set(clock);
        DriveDual(3);
        Dual(0, speed: 0);

        clock.Advance(TimeSpan.FromSeconds(GpsHeadingFusionService.DualKeptGapSeconds - 0.5));
        Lost(0, ImuZero, speed: 0);
        double h = DriveLost(-3, ImuZero);

        Assert.That(Off(h, Faces), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.True);
    }

    [Test]
    public void Dual_GPS_switched_on_with_no_antennas_heading_ever_starts_as_before()
    {
        _config.Connections.IsDualGps = false;
        DriveLost(2, ImuZero);
        Assume.That(_fusion.IsReverse, Is.False);

        // No antennas' heading to keep: started again (#157), so the next move is taken as forwards.
        _config.Connections.IsDualGps = true;
        double h = DriveLost(-3, ImuZero);

        Assert.That(Off(h, Faces + 180), Is.LessThan(1));
        Assert.That(_fusion.IsReverse, Is.False);
    }

    // ── Another position source ──────────────────────────────────────────────────────────────────

    [Test]
    public void Another_position_source_does_not_get_the_last_sources_heading()
    {
        // The simulator (it always gives a heading, as two antennas do) faced east; the receiver's tractor faces west
        // and drives forwards. Its first fixes have no antennas' heading yet.
        DriveDual(3);

        _fusion.AnotherSource();     // what the cycle's pose step says
        Lost(0, ImuZero, speed: 0);
        double h = DriveLost(-3, ImuZero);

        Assert.That(Off(h, Faces + 180), Is.LessThan(1), "learned from the first move, as before");
        Assert.That(_fusion.IsReverse, Is.False);
    }

    [Test]
    public void The_cycles_pose_step_says_when_the_simulator_gives_way_to_the_receiver()
    {
        // The same through the GPS cycle's own step: the simulator's fixes, then the receiver's $PANDA.
        var pose = new PoseStep(_config, _fusion);
        double e = 100;
        double Fix(double step, GpsSentenceType type, bool dual, double speed = Walk)
        {
            e += step;
            var data = new GpsData
            {
                FixQuality = 4,
                SentenceType = type,
                HasDualHeading = dual,
                ImuValid = !dual,
                ImuHeading = dual ? 0 : ImuZero,
            };
            var pos = new Position { Easting = e, Northing = 100, Heading = dual ? Faces : ImuZero, Speed = speed };
            pose.Locate(data, ref pos, null, false, 0, 0, out _, out _, out _, out _, out _, out _,
                out _, out _, out _, out _, out _);
            return pos.Heading;
        }

        for (int i = 0; i < 38; i++) Fix(0.08, GpsSentenceType.Simulator, dual: true);

        Fix(0, GpsSentenceType.Panda, dual: false, speed: 0);
        double h = double.NaN;
        for (int i = 0; i < 38; i++) h = Fix(-0.08, GpsSentenceType.Panda, dual: false);

        Assert.That(Off(h, Faces + 180), Is.LessThan(1), "the simulator's heading is not the tractor's");
        Assert.That(pose.IsReverse, Is.False);
    }
}
