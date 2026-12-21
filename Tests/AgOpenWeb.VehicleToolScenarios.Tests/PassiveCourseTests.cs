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
            Assert.That(on.Recovery, Is.Not.Null, route.Name);
            Assert.That(on, Is.EqualTo(DriveRoute(route, true)), route.Name);
        }
    }
}
