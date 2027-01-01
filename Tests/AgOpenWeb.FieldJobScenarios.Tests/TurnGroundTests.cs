// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The ground a turn carries the implement past, without a rig (#1077, MISSED-STRIPS): the wedges
/// either side of an obstacle gone round and at a pass end the turn left early are the turn's; a
/// strip along the passes, or ground on a pass the turn did not touch, is not.
/// </summary>
[TestFixture]
[Category("Unit")]
public class TurnGroundTests
{
    /// <summary>J2 on Quinta Torta (the nightly of 2027-01-01): a pass ends before an obstacle and the way
    /// round lands on the same pass after it, 38 m on; the ground of that pass between the two is a wedge
    /// with sprayed ground either side (192 m², the largest of 585 m² reported as strips between passes).</summary>
    [Test]
    public void The_wedge_of_a_way_round_an_obstacle_is_the_turns()
    {
        var g = new TurnGround();
        g.Start(turn: 7, pass: 4, v: 100, upTheLine: true);
        for (double v = 100; v <= 138; v += 0.25) g.Fix(v);
        g.End(passLanded: 4);
        Assert.That(g.TurnPast(4, 120, 20), Is.EqualTo(7), "beside the obstacle, on the pass gone round");
        Assert.That(g.TurnPast(4, 150, 20), Is.EqualTo(7), "the implement still coming onto its line after the way round");
        Assert.That(g.TurnPast(4, 99, 20), Is.EqualTo(0), "before the turn started the implement was on its pass");
        Assert.That(g.TurnPast(4, 160, 20), Is.EqualTo(0), "past the settling the pass is judged as any other");
        Assert.That(g.TurnPast(5, 120, 20), Is.EqualTo(0), "the pass beside it was not left by this turn");
    }

    /// <summary>A turn at a stepped end (J16, turn 11): it leaves pass 2 at 142 m, loops to 158 m and hands
    /// back on pass 3 at 135 m, inside the cultivated area. The end of pass 2 past 142 m and the start of
    /// pass 3 down to where the implement is on its line are the turn's.</summary>
    [Test]
    public void The_end_left_early_and_the_start_landed_late_are_the_turns()
    {
        var g = new TurnGround();
        g.Start(turn: 11, pass: 2, v: 142, upTheLine: true);
        for (double v = 142; v <= 158; v += 0.25) g.Fix(v);
        for (double v = 158; v >= 135; v -= 0.25) g.Fix(v);
        g.End(passLanded: 3);
        Assert.That(g.TurnPast(2, 150, 20), Is.EqualTo(11));
        Assert.That(g.TurnPast(2, 140, 20), Is.EqualTo(0), "worked before the turn started");
        Assert.That(g.TurnPast(3, 145, 20), Is.EqualTo(11));
        Assert.That(g.TurnPast(3, 120, 20), Is.EqualTo(11), "settling, down the line after the turn");
        Assert.That(g.TurnPast(3, 110, 20), Is.EqualTo(0));
        Assert.That(g.TurnPast(2, 120, 20), Is.EqualTo(0), "the pass left is not excused back down its length");
    }

    /// <summary>Travelling down the line the far end is the smallest distance along it.</summary>
    [Test]
    public void A_turn_at_the_other_end_of_the_field()
    {
        var g = new TurnGround();
        g.Start(turn: 2, pass: 1, v: -110, upTheLine: false);
        for (double v = -110; v >= -122; v -= 0.25) g.Fix(v);
        for (double v = -122; v <= -100; v += 0.25) g.Fix(v);
        g.End(passLanded: 2);
        Assert.That(g.TurnPast(1, -118, 20), Is.EqualTo(2));
        Assert.That(g.TurnPast(1, -105, 20), Is.EqualTo(0));
        Assert.That(g.TurnPast(2, -90, 20), Is.EqualTo(2));
        Assert.That(g.TurnPast(2, -75, 20), Is.EqualTo(0));
    }
}
