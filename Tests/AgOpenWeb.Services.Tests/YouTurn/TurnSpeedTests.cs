// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.YouTurn;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// The speed a U-turn is comfortable up to (the maintainer, 2026-12-11): "Speed set by operator is a crude
/// setting for the actual issue which is the lateral acceleration. They are related but asking a farmer to
/// input max lateral acceleration is probably not going to work." The radius is the operator's, the
/// acceleration one figure, and the operator is shown a speed.
/// </summary>
[TestFixture]
public class TurnSpeedTests
{
    [TestCase(6, 10.8)]
    [TestCase(8, 12.5)]
    [TestCase(10, 13.9)]
    public void The_comfortable_speed_is_the_one_that_gives_the_comfortable_sideways_acceleration(double radius, double kmh)
    {
        double speed = TurnSpeed.Comfortable(radius);
        Assert.That(speed * 3.6, Is.EqualTo(kmh).Within(0.05));
        Assert.That(speed * speed / radius, Is.EqualTo(TurnSpeed.ComfortAcceleration).Within(1e-9), "speed squared over radius");
    }

    [Test]
    public void Faster_than_comfortable_the_operator_is_told_the_speed_to_slow_to()
    {
        var notice = TurnSpeed.Notice(15 / 3.6, 6);
        Assert.That(notice!.ToString(), Is.EqualTo("Slow to 11 km/h for the turn."));
        Assert.That(notice.Wire, Does.Contain("speed:kmh=11"), "a speed the page shows in the operator's units");
        Assert.That(TurnSpeed.Notice(-15 / 3.6, 6), Is.Not.Null, "backwards is as fast");
    }

    [Test]
    public void At_a_comfortable_speed_and_just_over_it_nothing_is_said()
    {
        Assert.That(TurnSpeed.Notice(6 / 3.6, 6), Is.Null);
        Assert.That(TurnSpeed.Notice(10.8 / 3.6, 6), Is.Null);
        Assert.That(TurnSpeed.Notice(11.5 / 3.6, 6), Is.Null, "under 1 km/h over reads the same on the screen");
        Assert.That(TurnSpeed.Notice(12 / 3.6, 6), Is.Not.Null);
        Assert.That(TurnSpeed.Notice(12 / 3.6, 8), Is.Null, "a larger radius buys a faster turn");
    }

    [Test]
    public void No_radius_or_no_speed_says_nothing()
    {
        Assert.That(TurnSpeed.Notice(10, 0), Is.Null);
        Assert.That(TurnSpeed.Notice(double.NaN, 6), Is.Null);
    }
}
