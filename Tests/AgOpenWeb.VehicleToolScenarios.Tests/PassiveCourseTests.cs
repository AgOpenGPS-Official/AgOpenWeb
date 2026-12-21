// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using static AgOpenWeb.VehicleToolScenarios.Tests.PassiveCourse;

namespace AgOpenWeb.VehicleToolScenarios.Tests;

[NonParallelizable]
public class PassiveCourseTests
{
    [Test]
    public void Centered_drawbar_requires_no_steering()
    {
        var score = DriveRoute(Routes.Single(r => r.Name == "Straight"), true);
        Assert.That(score, Is.EqualTo(new Score(0, 0, 0, 0, 0, 0)));
    }

    [TestCase("drift")]
    [TestCase("exit")]
    public void Mirroring_reverses_bias_and_preserves_recovery(string challenge)
    {
        var left = DriveRoute(Routes.Single(r => r.Name == "Left " + challenge), true);
        var right = DriveRoute(Routes.Single(r => r.Name == "Right " + challenge), true);
        Assert.That(left.Bias, Is.EqualTo(-right.Bias).Within(.001));
        Assert.That(left.Rms, Is.EqualTo(right.Rms).Within(.001));
        Assert.That(left.Recovery, Is.Not.Null);
        Assert.That(left.Recovery, Is.EqualTo(right.Recovery));
    }

    [Test]
    public void All_disturbances_improve_and_settle_with_tractor_correction()
    {
        foreach (var route in Routes.Where(r => r.Name != "Straight"))
        {
            var off = DriveRoute(route, false);
            var on = DriveRoute(route, true);
            Assert.That(off.Tractor, Is.Zero, route.Name);
            Assert.That(on.Tractor, Is.Positive, route.Name);
            Assert.That(on.Rms, Is.LessThan(off.Rms), route.Name);
            Assert.That(on.Rms, Is.LessThanOrEqualTo(1), route.Name);
            Assert.That(on.Peak, Is.LessThanOrEqualTo(3), route.Name);
            Assert.That(on.Recovery, Is.Not.Null, route.Name);
            Assert.That(on, Is.EqualTo(DriveRoute(route, true)), route.Name);
        }
    }

    [TestCase(4, 3, .6)]
    [TestCase(9, 2, 2)]
    [TestCase(6, 2, 1.2)]
    public void Reversal_recovers_without_sustained_hunting(double tow, double speed, double response)
    {
        var route = Routes.Single(r => r.Name == "Slope reversal");
        var on = DriveRoute(route, true, tow, speed, response);
        var off = DriveRoute(route, false, tow, speed, response);
        Assert.That(on.Rms, Is.LessThan(off.Rms));
        Assert.That(on.Crossings, Is.LessThanOrEqualTo(3), on.ToString());
        Assert.That(on.Recovery, Is.Not.Null);
    }

    [TestCase(AgOpenWeb.Models.Configuration.SimulatorConfig.ReceiverTest.Noise)]
    [TestCase(AgOpenWeb.Models.Configuration.SimulatorConfig.ReceiverTest.Delay)]
    public void Disturbed_receiver_still_reduces_drift(AgOpenWeb.Models.Configuration.SimulatorConfig.ReceiverTest mode)
    {
        var route = Routes.Single(r => r.Name == "Right drift");
        var on = DriveRoute(route, true, receiver: mode);
        Assert.That(on.Rms, Is.LessThan(DriveRoute(route, false).Rms));
        Assert.That(on.Recovery, Is.Not.Null);
    }

    [TestCase("keya")]
    [TestCase("cytron")]
    [TestCase("danfoss")]
    public void Motor_recovers_from_reversal_without_hunting(string motor)
    {
        var route = Routes.Single(r => r.Name == "Slope reversal");
        var off = DriveRoute(route, false, motor: motor);
        var on = DriveRoute(route, true, motor: motor);
        Assert.That(off.Tractor, Is.Zero);
        Assert.That(on.Tractor, Is.Positive);
        Assert.That(on.Rms, Is.LessThan(off.Rms));
        Assert.That(on.Recovery, Is.Not.Null.And.LessThan(4.8));
        Assert.That(on.ReversalRecovery, Is.Not.Null.And.LessThanOrEqualTo(8));
        Assert.That(on.Peak, Is.LessThanOrEqualTo(6.5));
        Assert.That(on.Crossings, Is.LessThanOrEqualTo(3), on.ToString());

        var mirrored = DriveRoute(route with { Drift = i => -route.Drift(i) }, true, motor: motor);
        Assert.That(mirrored.ReversalRecovery, Is.EqualTo(on.ReversalRecovery));
        Assert.That(mirrored.Rms, Is.EqualTo(on.Rms).Within(.001));
    }

    [TestCase(4, 3)]
    [TestCase(9, 2)]
    public void Hydraulic_steering_handles_other_drawbar_lengths(double tow, double speed)
    {
        var route = Routes.Single(r => r.Name == "Slope reversal");
        var on = DriveRoute(route, true, tow, speed, motor: "danfoss");
        var off = DriveRoute(route, false, tow, speed, motor: "danfoss");
        Assert.That(on.ReversalRecovery, Is.Not.Null);
        Assert.That(on.Recovery, Is.Not.Null);
        Assert.That(on.Rms, Is.LessThan(off.Rms));
        Assert.That(on.Crossings, Is.LessThanOrEqualTo(3), on.ToString());
    }
}
