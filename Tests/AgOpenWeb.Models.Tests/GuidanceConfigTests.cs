// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// #99: the AutoSteer panel edits GuidanceConfig's steering-tuning values directly.
/// </summary>
[TestFixture]
public class GuidanceConfigTests
{
    [TestCase(1.0, 0.0)]
    [TestCase(0.2, -80.0)]  // AgOpenGPS slider minimum
    [TestCase(2.0, 100.0)]  // AgOpenGPS slider maximum
    [TestCase(1.25, 25.0)]
    public void UTurnCompensation_PercentRoundTrips(double multiplier, double percent)
    {
        Assert.That(GuidanceConfig.UTurnCompensationToPercent(multiplier), Is.EqualTo(percent).Within(1e-9));
        Assert.That(GuidanceConfig.UTurnCompensationFromPercent(percent), Is.EqualTo(multiplier).Within(1e-9));
    }

    [Test]
    public void The_distance_from_the_boundary_is_never_negative_and_always_a_number()
    {
        // A negative distance (the settings box takes one) put the turn line outside the fence.
        var store = new ConfigurationStore();
        var g = store.Guidance;
        g.UTurnDistanceFromBoundary = 4.5;
        Assert.That(g.UTurnDistanceFromBoundary, Is.EqualTo(4.5));

        using (var sent = SettingSource.Command(store, "test"))
        {
            g.UTurnDistanceFromBoundary = -3;
            g.UTurnDistanceFromBoundary = double.NaN;
            g.UTurnDistanceFromBoundary = double.NegativeInfinity;
            Assert.That(sent.Refused, Has.Count.EqualTo(3));
        }
        Assert.That(g.UTurnDistanceFromBoundary, Is.EqualTo(4.5), "the value before is kept");
    }

    [Test]
    public void ResetSteeringTuning_RestoresNewProfileDefaults_AndLeavesUTurnGeometry()
    {
        var g = new GuidanceConfig
        {
            IsPurePursuit = false,
            GoalPointLookAheadHold = 9,
            GoalPointLookAheadMult = 2.5,
            PurePursuitIntegralGain = 0.4,
            StanleyDistanceErrorGain = 3,
            StanleyHeadingErrorGain = 3,
            UTurnCompensation = 1.8,
            UTurnRadius = 12,
        };

        g.ResetSteeringTuning();

        Assert.Multiple(() =>
        {
            Assert.That(g.IsPurePursuit, Is.True);
            Assert.That(g.GoalPointLookAheadHold, Is.EqualTo(3.0)); // AgOpenGPS's defaults (checklist 10.7)
            Assert.That(g.GoalPointLookAheadMult, Is.EqualTo(1.5));
            Assert.That(g.PurePursuitIntegralGain, Is.EqualTo(0.0));
            Assert.That(g.StanleyDistanceErrorGain, Is.EqualTo(1.0));
            Assert.That(g.StanleyHeadingErrorGain, Is.EqualTo(1.0));
            Assert.That(g.UTurnCompensation, Is.EqualTo(1.0));
            Assert.That(g.UTurnRadius, Is.EqualTo(12), "Not a steering-tuning value — must be left alone");
        });
    }
}
