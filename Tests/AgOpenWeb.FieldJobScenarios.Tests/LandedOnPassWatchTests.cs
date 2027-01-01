// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The landing of a U-turn without a rig: the pass the turn ends on, not the first pass line the
/// tractor crosses straight (#1077, TURN-ENDS-LATE).
/// </summary>
[TestFixture]
[Category("Unit")]
public class LandedOnPassWatchTests
{
    /// <summary>J1 on Olival, turn 10 (the nightly of 2027-01-01, commit 7edc9731, `truth_track.csv`): pass 3
    /// to pass 4 at the slanted south end, 8 m passes. The loop's top is on the line of the pass two back,
    /// straight, in the crop, 11 s in; then 36 s along the turn line, 16° off the passes; AgOpenWeb ends the
    /// turn as the tractor comes onto pass 4. The turn lands at its end, not 11 s in.</summary>
    [Test]
    public void A_pass_line_crossed_in_the_loop_is_not_the_landing()
    {
        var w = new LandedOnPassWatch();
        for (double t = 0; t < 10.9; t += 0.1) w.Fix(t, -1, 3.0, 90, inCultivatedArea: false);
        w.Fix(11.0, -2, 0.03, 4.5, inCultivatedArea: true);
        Assert.That(w.Since, Is.EqualTo(11.0), "on the line of the pass two back, for now");
        for (double t = 11.1; t < 13; t += 0.1) w.Fix(t, -2, 1.1 + (t - 11), 12, inCultivatedArea: true);
        for (double t = 13; t < 46.5; t += 0.1) w.Fix(t, 0, 2.0, 15.7, inCultivatedArea: false);
        Assert.That(w.Since, Is.EqualTo(-1), "along the turn line the tractor is on no pass");
        for (double t = 46.5; t < 47.2; t += 0.1) w.Fix(t, 1, 0.2, 3, inCultivatedArea: true);
        Assert.That(w.Since, Is.EqualTo(46.5).Within(1e-9));
    }

    /// <summary>A turn AgOpenWeb keeps going after the tractor is on its pass still shows: the run on the
    /// landing pass starts where the tractor came onto the line, and swinging a few decimetres about the
    /// line does not start it again.</summary>
    [Test]
    public void The_landing_is_where_the_tractor_came_onto_the_pass_it_stays_on()
    {
        var w = new LandedOnPassWatch();
        for (double t = 0; t < 18; t += 0.1) w.Fix(t, 0, 4.0, 90, inCultivatedArea: false);
        w.Fix(18.0, 1, 0.25, 4, inCultivatedArea: true);
        for (double t = 18.1; t < 60; t += 0.1) w.Fix(t, 1, 0.1 + 0.5 * Math.Abs(Math.Sin(t)), 6, inCultivatedArea: true);
        Assert.That(w.Since, Is.EqualTo(18.0));
    }

    /// <summary>Out of the cultivated area, or back on the pass it left, is not a landing.</summary>
    [Test]
    public void Leaving_the_cultivated_area_ends_the_run()
    {
        var w = new LandedOnPassWatch();
        w.Fix(5, 1, 0.1, 2, inCultivatedArea: true);
        w.Fix(5.1, 1, 0.1, 2, inCultivatedArea: false);
        Assert.That(w.Since, Is.EqualTo(-1));
        w.Fix(6, 0, 0.0, 0, inCultivatedArea: true);
        Assert.That(w.Since, Is.EqualTo(-1), "the pass the turn left");
    }
}
