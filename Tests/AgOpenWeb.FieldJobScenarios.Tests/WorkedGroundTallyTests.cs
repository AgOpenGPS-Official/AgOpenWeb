// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The worked-ground check without a rig (it runs in milliseconds): coming back to a pass for a
/// piece of it not yet worked is the planner's stretches, not a turn onto worked ground (#1077, W1 on
/// Baetas); driving again over what was sprayed is.
/// </summary>
[TestFixture]
[Category("Unit")]
public class WorkedGroundTallyTests
{
    private double _t;

    /// <summary>Drives pass <paramref name="pass"/> from <paramref name="from"/> to <paramref name="to"/> m
    /// along the line, 0.25 m a fix (9 km/h), then a U-turn.</summary>
    private void Drive(WorkedGroundTally g, int pass, double from, double to, bool spraying, int turn)
    {
        double step = to >= from ? 0.25 : -0.25;
        for (double v = from; step > 0 ? v <= to : v >= to; v += step, _t += 0.1)
            g.Fix(pass, v, inTurn: false, spraying, turn, _t);
        g.Fix(pass, to, inTurn: true, spraying: false, turn + 1, _t);
    }

    [Test]
    public void Coming_back_to_a_pass_for_a_piece_not_worked_is_no_redrive()
    {
        // W1's pass 5: 240-279 m, then -229 to -179 m, then -110 to 98 m, each after its own turn.
        var g = new WorkedGroundTally();
        Drive(g, 5, 240, 279, spraying: true, turn: 7);
        Drive(g, 7, 279, -218, spraying: true, turn: 8);
        Drive(g, 5, -179, -229, spraying: true, turn: 16);
        Drive(g, 4, -229, -181, spraying: true, turn: 18);
        Drive(g, 5, -110, 98, spraying: true, turn: 19);
        g.End();

        Assert.That(g.Visits.Where(v => v.Pass == 5).Select(v => v.RedrivenM), Is.All.Zero);
        Assert.That(g.Redrives, Is.Empty);
    }

    [Test]
    public void Driving_again_over_ground_sprayed_on_the_pass_is_reported()
    {
        var g = new WorkedGroundTally();
        Drive(g, 5, 0, 200, spraying: true, turn: 1);
        Drive(g, 6, 200, 0, spraying: true, turn: 2);
        // Back onto pass 5: section control keeps the valves shut over worked ground.
        Drive(g, 5, 0, 120, spraying: false, turn: 3);
        g.End();

        var r = g.Redrives.ToList();
        Assert.That(r, Has.Count.EqualTo(1));
        Assert.That(r[0].Pass, Is.EqualTo(5));
        Assert.That(r[0].AfterTurn, Is.EqualTo(3));
        Assert.That(r[0].RedrivenM, Is.EqualTo(121).Within(1));
    }

    [Test]
    public void A_few_metres_where_two_stretches_meet_are_allowed()
    {
        var g = new WorkedGroundTally();
        Drive(g, 5, 0, 100, spraying: true, turn: 1);
        Drive(g, 6, 100, 0, spraying: true, turn: 2);
        Drive(g, 5, 200, 95, spraying: true, turn: 3);
        g.End();

        Assert.That(g.Visits.Last(v => v.Pass == 5).RedrivenM, Is.InRange(1, WorkedGroundTally.AllowedM));
        Assert.That(g.Redrives, Is.Empty);
    }

    [Test]
    public void Ground_driven_but_not_sprayed_is_not_worked()
    {
        // Sections off (the operator's master switch, say): driving there again is no re-drive.
        var g = new WorkedGroundTally();
        Drive(g, 5, 0, 100, spraying: false, turn: 1);
        Drive(g, 6, 100, 0, spraying: true, turn: 2);
        Drive(g, 5, 0, 100, spraying: true, turn: 3);
        g.End();

        Assert.That(g.Redrives, Is.Empty);
    }
}
