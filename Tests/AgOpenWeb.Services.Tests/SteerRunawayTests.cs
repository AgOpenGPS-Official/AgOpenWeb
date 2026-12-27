// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Communication;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Track;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A steering runaway: the wheels turning away from the set point while the motor drives
/// (motor or WAS the wrong way round, the steer wizard skipped). The steer wizard harness's
/// careless operator who presses Next through every step with the sensor mounted the other way
/// round drove the wheels to the lock with AutoSteer on. AutoSteer must go off at once and say
/// why; a loop that closes the gap, an overshoot or a set point that moves must not trip it.
/// </summary>
[TestFixture]
public class SteerRunawayDetectorTests
{
    private static bool Feed(SteerRunawayDetector d, params (double T, double Actual, double SetPoint)[] samples)
    {
        bool hit = false;
        foreach (var s in samples) hit |= d.Add(s.T, s.Actual, s.SetPoint);
        return hit;
    }

    [Test]
    public void WheelsDrivingAwayFromASteadySetPoint_IsARunaway()
    {
        // Wrong motor direction at 44°/s (the harness's motor at full PWM), PGN 253 at 100 Hz.
        var d = new SteerRunawayDetector();
        bool hit = false;
        double at = double.NaN;
        for (int i = 0; i <= 30 && !hit; i++)
        {
            double t = i * 0.01, actual = 0.5 + 44 * t;
            hit = d.Add(t, actual, 0.5 - 2);  // set point 2° left of where the wheels start
            if (hit) at = actual;
        }
        Assert.That(hit, Is.True);
        Assert.That(at - 0.5, Is.LessThan(5.0), "found within a few degrees of travel, before the wheels reach the lock");
    }

    [Test]
    public void ASlowRunaway_IsFoundToo()
    {
        // A slow hydraulic valve: 8°/s away.
        var d = new SteerRunawayDetector();
        bool hit = false;
        for (int i = 0; i <= 200 && !hit; i++) hit = d.Add(i * 0.01, -i * 0.08, 1.0);
        Assert.That(hit, Is.True);
    }

    [Test]
    public void WheelsClosingTheGap_AreNoRunaway()
    {
        // Engaged with the wheels 30° from the set point: they drive towards it.
        var d = new SteerRunawayDetector();
        bool hit = false;
        for (int i = 0; i <= 100; i++) hit |= d.Add(i * 0.01, Math.Min(-30 + 44 * i * 0.01, 0), 0);
        Assert.That(hit, Is.False);
    }

    [Test]
    public void AnOvershoot_IsNoRunaway()
    {
        // Through the set point at speed, 5° past it, and back.
        var d = new SteerRunawayDetector();
        var s = new List<(double, double, double)>();
        double a = -10;
        for (int i = 0; i < 40; i++) { a = Math.Min(a + 0.4, 15); s.Add((i * 0.01, a, 10)); }   // -10 → 5.6
        for (int i = 40; i < 50; i++) { a += 0.5; s.Add((i * 0.01, a, 10)); }                    // → 10.6
        for (int i = 50; i < 60; i++) { a += 0.45; s.Add((i * 0.01, a, 10)); }                   // → 15.1 (5° past)
        for (int i = 60; i < 120; i++) { a = Math.Max(a - 0.2, 10); s.Add((i * 0.01, a, 10)); }   // back
        Assert.That(Feed(d, s.ToArray()), Is.False);
    }

    [Test]
    public void ASetPointMovingAwayFromStillWheels_IsNoRunaway()
    {
        // Guidance asks for more and more lock; the wheels haven't started yet.
        var d = new SteerRunawayDetector();
        bool hit = false;
        for (int i = 0; i <= 50; i++) hit |= d.Add(i * 0.01, 0, 20 * i * 0.01);
        Assert.That(hit, Is.False);
    }

    [Test]
    public void ASetPointJumpingAcrossTheWheels_IsNoRunaway()
    {
        // The wheels still moving right towards +10 when the set point jumps to -10.
        var d = new SteerRunawayDetector();
        var s = new List<(double, double, double)>();
        for (int i = 0; i < 20; i++) s.Add((i * 0.01, 2 + i * 0.3, 10));
        for (int i = 20; i < 30; i++) s.Add((i * 0.01, 8 + (i - 20) * 0.1, -10));  // coasting on
        for (int i = 30; i < 80; i++) s.Add((i * 0.01, 9 - (i - 30) * 0.3, -10));  // and back
        Assert.That(Feed(d, s.ToArray()), Is.False);
    }

    [Test]
    public void WasNoise_IsNoRunaway()
    {
        var d = new SteerRunawayDetector();
        var rnd = new Random(1);
        bool hit = false;
        for (int i = 0; i <= 1000; i++) hit |= d.Add(i * 0.01, 5 + (rnd.NextDouble() - 0.5) * 0.6, 0);
        Assert.That(hit, Is.False);
    }

    /// <summary>The wheels following the set point at 20 Hz from <paramref name="t0"/> for
    /// <paramref name="seconds"/>: the set point steps between +3° and -3° every 3 s (a line
    /// joined, a turn) and the wheels come onto it in about 0.1 s, wobbling 0.3° about it;
    /// returns the time after.</summary>
    private static double SteerWell(SteerRunawayDetector d, double t0, double seconds)
    {
        int n = (int)Math.Round(seconds / 0.05);
        for (int i = 0; i < n; i++)
        {
            double t = t0 + i * 0.05;
            double step = Math.Floor(t / 3 + 1e-9);
            double sp = step % 2 == 0 ? 3 : -3;
            double wheels = sp - 2 * sp * Math.Exp(-(t - step * 3) / 0.06) + 0.3 * Math.Sin(t * 5);
            Assert.That(d.Add(t, wheels, sp, 40), Is.False);
        }
        return t0 + n * 0.05;
    }

    /// <summary>A runaway from the set point at 20 Hz from <paramref name="t0"/>, the wheels
    /// leaving it at 24°/s; true when it is found within 1 s.</summary>
    private static bool RunAway(SteerRunawayDetector d, double t0)
    {
        for (int i = 0; i <= 20; i++)
            if (d.Add(t0 + i * 0.05, -1.2 * i, 0, 60)) return true;
        return false;
    }

    [Test]
    public void ARunawayAfterTheWheelsFollowedTheSetPoint_IsToldAsPushed()
    {
        // The tractor in the olive grove (2026-12-04): an hour of good steering, then the wheels
        // moved away from the set point as it tipped 9° beside a tree.
        var d = new SteerRunawayDetector();
        double t = SteerWell(d, 0, SteerRunawayDetector.SteeredWellS + 1);
        Assert.That(d.HasSteeredWell, Is.True);

        Assert.That(RunAway(d, t), Is.True, "still taken off: the detector is as strict as before");
        Assert.That(d.HadSteeredWell, Is.True);
    }

    [Test]
    public void ARunawayBeforeTheWheelsFollowedTheSetPointForLong_IsNotToldAsPushed()
    {
        var d = new SteerRunawayDetector();
        double t = SteerWell(d, 0, SteerRunawayDetector.SteeredWellS - 1);
        Assert.That(RunAway(d, t), Is.True);
        Assert.That(d.HadSteeredWell, Is.False);
    }

    [Test]
    public void AMotorTheWrongWayRound_NeverAddsUpToSteeringWell()
    {
        // Engaged again and again: each time a moment near the set point, then the runaway.
        var d = new SteerRunawayDetector();
        double t = 0;
        for (int engage = 0; engage < 100; engage++)
        {
            t = SteerWell(d, t, 0.3);
            Assert.That(RunAway(d, t), Is.True);
            Assert.That(d.HadSteeredWell, Is.False, $"engage {engage + 1}");
            d.Reset();
            t += 3;
        }
    }

    [Test]
    public void InvertMotorOrWasChanged_ForgetsTheSteering()
    {
        var d = new SteerRunawayDetector();
        double t = SteerWell(d, 0, SteerRunawayDetector.SteeredWellS + 1);
        d.ForgetSteering();
        Assert.That(RunAway(d, t), Is.True);
        Assert.That(d.HadSteeredWell, Is.False);
    }

    [Test]
    public void AutoSteerOffAndOn_KeepsTheSteering_ButNotTheTimeBetween()
    {
        var d = new SteerRunawayDetector();
        double t = SteerWell(d, 0, 6);
        d.Reset();                                   // AutoSteer off for a minute
        t = SteerWell(d, t + 60, 5);
        Assert.That(d.HasSteeredWell, Is.True, "6 s and 5 s steered: 11 s");

        var sparse = new SteerRunawayDetector();     // readings 1 s apart: not counted
        for (int i = 0; i < 60; i++) sparse.Add(i, 0.1, 0);
        Assert.That(sparse.HasSteeredWell, Is.False);
    }

    [Test]
    public void OnlyTheTimeBetweenTwoReadingsNearTheSetPoint_Counts()
    {
        // A reading outside the 2° band ends the time counted: the time from it to the next
        // reading near the set point is not steering well.
        var d = new SteerRunawayDetector();
        d.Add(0, 0.5, 0); d.Add(0.4, 2.5, 0); d.Add(0.8, 0.5, 0);
        Assert.That(d.SteeredWellSeconds, Is.Zero);
        d.Add(1.2, 0.5, 0);
        Assert.That(d.SteeredWellSeconds, Is.EqualTo(0.4).Within(1e-9));

        var crossing = new SteerRunawayDetector();   // in and out of the band, 0.4 s apart
        for (int i = 0; i < 300; i++) crossing.Add(i * 0.4, i % 2 == 0 ? 0.5 : 2.5, 0);
        Assert.That(crossing.SteeredWellSeconds, Is.Zero, "was 60 s of 120");
    }

    [Test]
    public void WheelsHeldNearASetPointThatNeverMoves_AreNotSteeringWell()
    {
        // Near a set point that never moves the wheels show nothing of
        // the way the steering turns them.
        var d = new SteerRunawayDetector();
        for (int i = 0; i < 1200; i++) Assert.That(d.Add(i * 0.05, 0.3, 0, 40), Is.False);
        Assert.That(d.SteeredWellSeconds, Is.GreaterThan(SteerRunawayDetector.SteeredWellS));
        Assert.That(d.GapsClosed, Is.Zero);
        Assert.That(d.HasSteeredWell, Is.False);

        Assert.That(RunAway(d, 60), Is.True);
        Assert.That(d.HadSteeredWell, Is.False, "still points to Invert Motor and Invert WAS");
    }

    [Test]
    public void AGapClosedByTheWheels_Counts_ButNotOneClosedByTheSetPointComingBack()
    {
        var back = new SteerRunawayDetector();
        for (int k = 0; k < 10; k++)
        {
            double t0 = k * 2;
            back.Add(t0, 0, 3.5); back.Add(t0 + 0.05, 0, 3.5); back.Add(t0 + 0.1, 0, 1); back.Add(t0 + 0.15, 0, 0);
        }
        Assert.That(back.GapsClosed, Is.Zero, "the wheels never moved");

        var wheels = new SteerRunawayDetector();     // the set point moves 3.5°, the wheels follow
        wheels.Add(0, 0, 3.5); wheels.Add(0.05, 1.5, 3.5); wheels.Add(0.1, 3.0, 3.5);
        Assert.That(wheels.GapsClosed, Is.EqualTo(1));

        var late = new SteerRunawayDetector();       // closed long after it was last seen open
        late.Add(0, 0, 3.5);
        late.Add(SteerRunawayDetector.CloseWithinS + 0.5, 3.0, 3.5);
        Assert.That(late.GapsClosed, Is.Zero);
    }

    [Test]
    public void ForgettingTheSteering_DoesNotCountTheTimeAcrossTheChange()
    {
        // The reading before Invert Motor changed and the first after it must not add up to
        // 0.5 s of the old setup to the new one.
        var d = new SteerRunawayDetector();
        d.Add(0, 0.3, 0); d.Add(0.4, 0.3, 0);
        Assert.That(d.SteeredWellSeconds, Is.EqualTo(0.4).Within(1e-9));
        d.ForgetSteering();
        d.Add(0.8, 0.3, 0);
        Assert.That(d.SteeredWellSeconds, Is.Zero);
        d.Add(1.2, 0.3, 0);
        Assert.That(d.SteeredWellSeconds, Is.EqualTo(0.4).Within(1e-9));
    }

    [Test]
    public void ASteeringSetUpAnew_ForgetsTheReadingsKeptForTheJudging()
    {
        // Another vehicle profile reads the wheel angle with its own sensor
        // zero and counts, so the reading jumps with the wheels still. Judged against the readings
        // from before the change, the jump is the wheels moving away: a runaway that never was.
        var d = new SteerRunawayDetector();
        Assert.That(d.Add(0, 2, 1, 40), Is.False);
        Assert.That(d.Add(0.05, 2, 1, 40), Is.False);
        d.ForgetSteering();
        Assert.That(d.Add(0.1, 8, 1, 40), Is.False, "the jump of the reading across the change");
        Assert.That(d.Add(0.15, 8, 1, 40), Is.False);

        Assert.That(RunAway(d, 1), Is.True, "a real runaway after it is still found");
    }

    [Test]
    public void AGapLeftOpenWhenTheSteeringStops_IsNotClosedByWhatMovesTheWheelsThen()
    {
        // AutoSteer off (or paused) with a gap open, the wheels brought to
        // the set point by hand, AutoSteer on again: the first reading near the set point must
        // not count the gap as closed by the steering.
        var d = new SteerRunawayDetector();
        d.Add(0, 0, 3.5, 40);
        d.NotSteering();                 // AutoSteer off; the operator turns the wheels
        d.Add(0.5, 3.2, 3.5, 40);        // on again, the wheels already there
        Assert.That(d.GapsClosed, Is.Zero);

        var steered = new SteerRunawayDetector();   // the same readings, the steering on all the while
        steered.Add(0, 0, 3.5, 40);
        steered.Add(0.5, 3.2, 3.5, 40);
        Assert.That(steered.GapsClosed, Is.EqualTo(1));
    }

    [Test]
    public void AGapClosedAsTheMotorComesToRest_Counts_Once()
    {
        // The wheels reach the set point and the module reports PWM 0
        // there. Left for the next reading with the motor driving, the gap would be lost when
        // that reading comes more than CloseWithinS later.
        var d = new SteerRunawayDetector();
        d.Add(0, 0, 3.5, 40);
        d.Add(0.05, 1.2, 3.5, 40);
        d.AddAtRest(0.1, 3.4, 3.5);      // there, the motor at rest
        Assert.That(d.GapsClosed, Is.EqualTo(1));
        for (int i = 1; i <= 80; i++) d.AddAtRest(0.1 + i * 0.05, 3.4, 3.5);   // 4 s at rest
        d.Add(4.2, 3.3, 3.5, 20);
        Assert.That(d.GapsClosed, Is.EqualTo(1), "counted once");
    }

    [Test]
    public void TheMotorAtRestAwayFromTheSetPoint_ForgetsTheGap_AndStillWheelsCloseNone()
    {
        var notSteering = new SteerRunawayDetector();   // the module's switch off: PWM 0, the gap open
        notSteering.Add(0, 0, 3.5, 40);
        notSteering.AddAtRest(0.05, 0.2, 3.5);
        notSteering.Add(0.5, 3.2, 3.5, 40);            // brought there by hand meanwhile
        Assert.That(notSteering.GapsClosed, Is.Zero);

        var back = new SteerRunawayDetector();          // the set point comes back to wheels at rest
        back.Add(0, 0, 3.5, 40);
        back.AddAtRest(0.05, 0, 0.5);
        Assert.That(back.GapsClosed, Is.Zero, "the wheels never moved");
    }

    [Test]
    public void TheMotorAtRest_IsNotJudged_AndCountsNoTimeNearTheSetPoint()
    {
        var d = new SteerRunawayDetector();
        for (int i = 0; i < 400; i++) d.AddAtRest(i * 0.05, 0.3, 0);
        d.Add(20, 0.3, 0, 40);
        d.AddAtRest(20.05, 0.3, 0);
        d.Add(20.1, 0.3, 0, 40);
        Assert.That(d.SteeredWellSeconds, Is.Zero, "nor the time across a reading at rest");

        d.Add(30, 4.5, 0, 40);
        d.AddAtRest(30.05, 5.5, 0);
        Assert.That(d.Add(30.1, 6.5, 0, 40), Is.False, "the readings before the rest are not judged with those after");
    }

    [Test]
    public void TheTrace_HasTheReadingsOfTheLastLookBack_OldestFirst()
    {
        var d = new SteerRunawayDetector();
        double t = SteerWell(d, 0, 2);
        Assert.That(RunAway(d, t), Is.True);

        var parts = d.LastTrace.Split(", ");
        Assert.That(parts[^1], Does.StartWith("0.00 s ").And.EndWith(" PWM 60"), d.LastTrace);
        Assert.That(parts[0], Does.StartWith("-0.60 s ").Or.StartWith("-0.55 s "), d.LastTrace);
        Assert.That(parts, Has.Length.InRange(12, 13), d.LastTrace);
        Assert.That(d.LastTrace, Does.Contain("/0.0 PWM 60"));
    }
}

/// <summary>The detector inside the service: PGN 253 with AutoSteer engaged.</summary>
[TestFixture]
[NonParallelizable]
public class SteerRunawayKickoutTests
{
    private ConfigurationStore _config = null!;
    private IUdpCommunicationService _udp = null!;
    private GpsService _gps = null!;
    private AutoSteerService _svc = null!;
    private List<string> _kickouts = null!;

    [SetUp]
    public void SetUp()
    {
        _config = new ConfigurationStore();
        ConfigurationStore.SetInstance(_config);
        _udp = Substitute.For<IUdpCommunicationService>();
        _gps = new GpsService();
        _svc = new AutoSteerService(new TrackGuidanceService(), _udp, _gps, _config);
        _svc.Start();
        _kickouts = new List<string>();
        _svc.SensorKickout += (_, reason) => _kickouts.Add(reason);
    }

    [TearDown]
    public void TearDown() { _svc.Stop(); _gps.Stop(); }

    /// <summary>PGN 253 as the AIO firmware sends it: angle ×100, the steer switch bit clear
    /// (steering), the PWM.</summary>
    private void SteerData(double angleDeg, byte pwm) =>
        _udp.DataReceived += Raise.EventWith(_udp, SteerPacket(angleDeg, pwm));

    private static UdpDataReceivedEventArgs SteerPacket(double angleDeg, byte pwm)
    {
        var data = new byte[8];
        short raw = (short)Math.Round(angleDeg * 100);
        data[0] = (byte)(raw & 0xFF);
        data[1] = (byte)((raw >> 8) & 0xFF);
        data[2] = 0x0F; data[3] = 0x27;  // heading 9999: no IMU
        data[4] = 0xB8; data[5] = 0x22;  // roll 8888: no IMU
        data[6] = 0x01;                  // work switch not wired, steer switch on
        data[7] = pwm;
        return new UdpDataReceivedEventArgs
        {
            Data = PgnProtocol.BuildPacket(PgnProtocol.PGN_STEER_DATA, data),
            PGN = PgnNumbers.AUTOSTEER_DATA,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 8888),
            Timestamp = DateTime.Now,
        };
    }

    [Test]
    public void ARunaway_TakesAutoSteerOff_AndSaysWhyOnce()
    {
        _svc.Engage();
        // Set point 0 (no line); the wheels drive away to the right.
        foreach (double a in new[] { 0.5, 2.0, 3.5, 5.0, 6.5, 8.0, 9.5 }) SteerData(a, 200);

        Assert.That(_svc.IsEngaged, Is.False);
        Assert.That(_kickouts, Has.Count.EqualTo(1));
        Assert.That(_kickouts[0], Does.StartWith("steering runaway"));
        Assert.That(_kickouts[0], Does.Contain("Invert Motor"));
    }

    [Test]
    public void TheSameMovementWithTheMotorStill_IsNotJudged()
    {
        // PWM 0: the module isn't driving (the wheels turned by hand, AutoSteer on but the
        // module's switch off).
        _svc.Engage();
        foreach (double a in new[] { 0.5, 2.0, 3.5, 5.0, 6.5, 8.0, 9.5 }) SteerData(a, 0);

        Assert.That(_svc.IsEngaged, Is.True);
        Assert.That(_kickouts, Is.Empty);
    }

    [Test]
    public void TheSameMovementWithAutoSteerOff_RaisesNothing()
    {
        foreach (double a in new[] { 0.5, 2.0, 3.5, 5.0, 6.5, 8.0, 9.5 }) SteerData(a, 200);
        Assert.That(_kickouts, Is.Empty);
    }

    /// <summary>The service on a clock the test moves: 20 Hz from 0.</summary>
    private (AutoSteerService Svc, List<string> Kickouts, ListLogger Log) ClockedService()
    {
        var log = new ListLogger();
        var svc = new AutoSteerService(new TrackGuidanceService(), _udp, _gps, _config, log);
        svc.RunawayClockS = () => _now;
        var kickouts = new List<string>();
        svc.SensorKickout += (_, reason) => kickouts.Add(reason);
        _svc.Stop();
        _svc = svc;
        _svc.Start();
        return (svc, kickouts, log);
    }

    private double _now;

    private void SteerDataAt(double t, double angleDeg, byte pwm) { _now = t; SteerData(angleDeg, pwm); }

    /// <summary>Good steering at 20 Hz: the set point stays at 0 (no line), the wheels 0.3° from
    /// it, and every 3 s pushed 3.5° off and brought back by the steering.</summary>
    private void SteerWellFor(double seconds)
    {
        double start = _now;
        int n = (int)Math.Round(seconds / 0.05);
        for (int i = 0; i < n; i++)
        {
            int phase = i % 60;
            SteerDataAt(start + i * 0.05, phase == 0 ? 3.5 : phase == 1 ? 2.5 : phase == 2 ? 1.5 : 0.3, 40);
        }
    }

    private void RunAwayNow()
    {
        double t0 = _now + 0.05;
        for (int i = 0; i <= 10; i++) SteerDataAt(t0 + i * 0.05, -1.5 * i, 99);
    }

    [Test]
    public void ARunawayAfterGoodSteering_SaysToLeaveInvertMotorAlone_AndLogsTheTrace()
    {
        // The olive grove, 2026-12-04: "steering runaway ... Check the motor direction and the
        // WAS direction" after an hour of good steering, beside a tree the tractor tipped 9° at.
        var (svc, kickouts, log) = ClockedService();
        svc.Engage();
        SteerWellFor(12);
        RunAwayNow();

        Assert.That(svc.IsEngaged, Is.False, "still taken off");
        Assert.That(kickouts, Has.Count.EqualTo(1));
        Assert.That(kickouts[0], Does.StartWith("steering runaway"));
        Assert.That(kickouts[0], Does.Contain("leave Invert Motor and Invert WAS as they are"));
        Assert.That(kickouts[0], Does.Contain("a bump, a hand on the wheel or a loose wheel angle sensor"));
        Assert.That(log.Lines, Has.Some.StartWith("[AutoSteer] Runaway: the last 0.6 s").And.Contains("PWM 99")
            .And.Contains("closed 4 gaps to it (steered well: yes)"));
    }

    [Test]
    public void ARunawayAtTheStart_StillPointsToTheMotorAndWasDirection()
    {
        var (svc, kickouts, log) = ClockedService();
        svc.Engage();
        SteerWellFor(2);
        RunAwayNow();

        Assert.That(kickouts, Has.Count.EqualTo(1));
        Assert.That(kickouts[0], Does.Contain("Check the motor direction and the WAS direction"));
        Assert.That(log.Lines, Has.Some.StartWith("[AutoSteer] Runaway:"));
    }

    [Test]
    public void InvertMotorChangedAfterGoodSteering_PointsToTheMotorAndWasDirectionAgain()
    {
        var (svc, kickouts, _) = ClockedService();
        svc.Engage();
        SteerWellFor(12);
        _config.AutoSteer.InvertMotor = !_config.AutoSteer.InvertMotor;
        RunAwayNow();

        Assert.That(kickouts, Has.Count.EqualTo(1));
        Assert.That(kickouts[0], Does.Contain("Check the motor direction and the WAS direction"));
    }

    [Test]
    public void AnotherVehicleProfileAfterGoodSteering_PointsToTheMotorAndWasDirectionAgain()
    {
        // Another tractor loaded with the same Invert Motor and Invert
        // WAS must not keep the first one's good steering.
        var (svc, kickouts, _) = ClockedService();
        svc.Engage();
        SteerWellFor(12);
        _config.ActiveVehicleProfileName = "Another tractor";
        RunAwayNow();

        Assert.That(kickouts, Has.Count.EqualTo(1));
        Assert.That(kickouts[0], Does.Contain("Check the motor direction and the WAS direction"));
    }

    [Test]
    public void AGapLeftOpenAsAutoSteerGoesOff_IsNotCountedWhenItComesBackOn()
    {
        // With AutoSteer off the operator's hands close the gap, not the
        // steering.
        var (svc, _, log) = ClockedService();
        svc.Engage();
        SteerDataAt(0, 3.5, 40);          // a gap opens
        svc.Disengage();
        SteerDataAt(0.05, 0.3, 40);       // the wheels brought to the set point by hand
        svc.Engage();
        SteerDataAt(0.1, 0.3, 40);
        _now = 0.15;
        SteerWellFor(12);
        RunAwayNow();

        Assert.That(log.Lines, Has.Some.StartWith("[AutoSteer] Runaway:").And.Contains("closed 4 gaps to it"),
            "the four the steering closed, not the one closed by hand");
    }

    [Test]
    public void AGapClosedAsTheMotorComesToRest_IsCounted()
    {
        // The wheels reach the set point on a reading with PWM 0 and the
        // motor stays at rest for longer than a gap may wait to be closed.
        var (svc, _, log) = ClockedService();
        svc.Engage();
        SteerDataAt(0, 3.5, 40);
        SteerDataAt(0.05, 2.5, 40);
        for (int i = 0; i < 60; i++) SteerDataAt(0.1 + i * 0.05, 0.1, 0);   // there, at rest for 3 s
        _now = 3.1;
        SteerWellFor(12);
        RunAwayNow();

        Assert.That(log.Lines, Has.Some.StartWith("[AutoSteer] Runaway:").And.Contains("closed 5 gaps to it"));
    }

    [Test]
    public void AReadingThatJumpsWithAnotherVehicleProfile_IsNoRunaway()
    {
        // The new profile's sensor zero moves the angle read, the wheels
        // still. Across the change that was a movement away from the set point.
        var (svc, kickouts, _) = ClockedService();
        svc.Engage();
        SteerDataAt(0, 1.0, 40);
        SteerDataAt(0.05, 1.0, 40);
        _config.ActiveVehicleProfileName = "Another tractor";
        SteerDataAt(0.1, 7.0, 40);
        SteerDataAt(0.15, 7.0, 40);

        Assert.That(svc.IsEngaged, Is.True);
        Assert.That(kickouts, Is.Empty);
    }

    [Test]
    public void ARunawayHeardOnTwoReceiveThreads_IsOneKickout()
    {
        // A runaway found takes AutoSteer off under the detector's lock,
        // so the other thread's next reading finds it off: one runaway, told once.
        EventHandler<UdpDataReceivedEventArgs>? handler = null;
        _udp.When(u => u.DataReceived += Arg.Any<EventHandler<UdpDataReceivedEventArgs>>())
            .Do(c => handler = c.Arg<EventHandler<UdpDataReceivedEventArgs>>());
        var log = new ListLogger();
        var svc = new AutoSteerService(new TrackGuidanceService(), _udp, _gps, _config, log);
        long ticks = 0;
        svc.RunawayClockS = () => Interlocked.Increment(ref ticks) * 0.05;
        int told = 0;
        svc.SensorKickout += (_, _) => Interlocked.Increment(ref told);
        _svc.Stop();
        _svc = svc;
        _svc.Start();
        Assert.That(handler, Is.Not.Null);

        const int rounds = 20;
        for (int round = 0; round < rounds; round++)
        {
            Interlocked.Add(ref ticks, 100);     // 5 s on: the last round's readings are out of the look-back
            svc.Engage();
            var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
            {
                for (int i = 0; i <= 40; i++) handler!(_udp, SteerPacket(-1.5 * i, 99));
            })).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            Assert.That(svc.IsEngaged, Is.False, $"round {round}");
        }

        Assert.That(Volatile.Read(ref told), Is.EqualTo(rounds), "one kickout a runaway");
        Assert.That(log.Lines.Count(l => l.StartsWith("[AutoSteer] Runaway:", StringComparison.Ordinal)), Is.EqualTo(rounds));
    }

    [Test]
    public void TwoReceiveThreadsAtOnce_TakeTurnsAtTheRunawayDetector()
    {
        // Each listening port hands its datagrams over on its own receive callback: two
        // at once must not change the detector's history together.
        EventHandler<UdpDataReceivedEventArgs>? handler = null;
        _udp.When(u => u.DataReceived += Arg.Any<EventHandler<UdpDataReceivedEventArgs>>())
            .Do(c => handler = c.Arg<EventHandler<UdpDataReceivedEventArgs>>());
        var (svc, kickouts, _) = ClockedService();
        Assert.That(handler, Is.Not.Null);
        int inside = 0, most = 0;
        long ticks = 0;
        svc.RunawayClockS = () =>
        {
            int n = Interlocked.Increment(ref inside);
            int seen;
            while (n > (seen = Volatile.Read(ref most)) && Interlocked.CompareExchange(ref most, n, seen) != seen) { }
            Thread.Sleep(2);
            Interlocked.Decrement(ref inside);
            return Interlocked.Increment(ref ticks) * 0.01;
        };
        svc.Engage();

        var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            for (int i = 0; i < 50; i++) handler!(_udp, SteerPacket(0.3, 40));
        })).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();

        Assert.That(most, Is.EqualTo(1), "one thread at a time in the detector");
        Assert.That(svc.IsEngaged, Is.True);
        Assert.That(kickouts, Is.Empty);
    }

    private sealed class ListLogger : ILogger<AutoSteerService>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}
