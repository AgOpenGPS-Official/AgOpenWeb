// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Sections;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// The implement's two tips' speed, which PGN 229 carries in bytes 13 and 14 for a rate controller's turn compensation
/// (<see cref="ToolTipSpeeds"/>, AgOpenGPS's <c>tool.farLeftSpeed</c> / <c>farRightSpeed</c>). AgOpenWeb put the
/// tractor's speed in km/h × 10 in both bytes, so a tester's turn compensation read the same on both sides in a bend,
/// 3.6 times too fast (Telegram, 16 Dec 2026). Each tip is given as the section control places it: the tool's middle,
/// plus its distance across, right of the heading (+).
/// </summary>
[TestFixture]
public class ToolTipSpeedsTests
{
    private const double Kmh8 = 8 / 3.6;
    private const double HalfTool = 6; // a 12 m implement

    [Test]
    public void On_a_straight_line_both_tips_go_the_tractors_speed()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
        {
            double t = i / 100.0;
            Place(tips, new Vec2(0, Kmh8 * t), 0, Kmh8, t);
        }

        Assert.That(tips.LeftMps, Is.EqualTo(Kmh8).Within(1e-3));
        Assert.That(tips.RightMps, Is.EqualTo(Kmh8).Within(1e-3));
    }

    [Test]
    public void In_a_right_hand_bend_the_outer_left_tip_goes_faster_and_the_inner_right_one_slower()
    {
        var tips = DriveRound(radius: 10, clockwise: true, seconds: 3);

        // the middle on 10 m: the left tip on 16 m, the right one on 4 m (AgOpenGPS sends 35 and 8 in tenths of m/s)
        Assert.That(tips.LeftMps, Is.EqualTo(Kmh8 * 16 / 10).Within(1e-3));
        Assert.That(tips.RightMps, Is.EqualTo(Kmh8 * 4 / 10).Within(1e-3));
    }

    [Test]
    public void In_a_left_hand_bend_it_is_the_right_tip_that_goes_faster()
    {
        var tips = DriveRound(radius: 10, clockwise: false, seconds: 3);

        Assert.That(tips.LeftMps, Is.EqualTo(Kmh8 * 4 / 10).Within(1e-3));
        Assert.That(tips.RightMps, Is.EqualTo(Kmh8 * 16 / 10).Within(1e-3));
    }

    [Test]
    public void A_tip_going_backwards_reads_the_least_speed_and_a_fast_one_no_more_than_the_most_a_tip_is_told()
    {
        // a 12 m implement round a bend of 3 m: the right tip 3 m past the middle of the turn goes backwards, the left one
        // on 9 m would go 3 times the tractor's speed
        var tips = DriveRound(radius: 3, clockwise: true, seconds: 3);

        Assert.That(tips.RightMps, Is.EqualTo(ToolTipSpeeds.MinMps).Within(1e-3));
        Assert.That(tips.LeftMps, Is.EqualTo(ToolTipSpeeds.MaxTimesVehicle * Kmh8).Within(1e-3));
    }

    [Test]
    public void Standing_still_both_tips_read_the_least_speed()
    {
        var tips = DriveRound(radius: 10, clockwise: true, seconds: 2);
        for (int i = 0; i <= 300; i++)
            Place(tips, new Vec2(5, 5), 1.0, 0, 2 + i / 100.0);

        Assert.That(tips.LeftMps, Is.EqualTo(ToolTipSpeeds.MinMps).Within(1e-3));
        Assert.That(tips.RightMps, Is.EqualTo(ToolTipSpeeds.MinMps).Within(1e-3));
    }

    [Test]
    public void Reversing_both_tips_read_the_least_speed()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
        {
            double t = i / 100.0;
            // the heading turned round in reverse, as the app's is: the tips go along it, the tractor is reversing
            Place(tips, new Vec2(0, -Kmh8 * t), Math.PI, Kmh8, t, reversing: true);
        }

        Assert.That(tips.LeftMps, Is.EqualTo(ToolTipSpeeds.MinMps).Within(1e-3));
        Assert.That(tips.RightMps, Is.EqualTo(ToolTipSpeeds.MinMps).Within(1e-3));
    }

    [Test]
    public void The_way_across_a_gap_is_never_read_as_speed_nor_the_speed_before_it_taken_in()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
            Place(tips, new Vec2(0, Kmh8 * i / 100.0), 0, Kmh8, i / 100.0);
        double before = tips.LeftMps;

        // nothing for 2 s (no pose), then the tractor 50 m on: the first look starts again from there
        Place(tips, new Vec2(0, 60), 0, Kmh8, 5.0);
        Assert.That(tips.LeftMps, Is.EqualTo(before), "the jump was taken as a sample");

        // and it goes on at 4 km/h: the next sample is the way since the gap, with nothing of the 8 km/h before it
        const double kmh4 = 4 / 3.6;
        Place(tips, new Vec2(0, 60 + kmh4 * 0.25), 0, kmh4, 5.25);
        Assert.That(tips.LeftMps, Is.EqualTo(kmh4).Within(1e-9), "the left tip");
        Assert.That(tips.RightMps, Is.EqualTo(kmh4).Within(1e-9), "the right tip");
    }

    [Test]
    public void After_the_tips_moved_across_the_first_sample_is_the_speed_with_nothing_of_the_speed_before_it()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
            Place(tips, new Vec2(0, Kmh8 * i / 100.0), 0, Kmh8, i / 100.0);

        // the tool offset changed as the tractor slows to 4 km/h: the speeds before are told until the first sample
        // after the move, a tenth of a second on, which is the speed
        const double kmh4 = 4 / 3.6;
        for (int i = 301; i <= 311; i++)
        {
            double t = i / 100.0;
            tips.Sample(new Vec2(0, Kmh8 * 3 + kmh4 * (t - 3)), 0, -HalfTool + 1.5, HalfTool + 1.5, kmh4, false, t);
            if (i < 311) Assert.That(tips.LeftMps, Is.EqualTo(Kmh8).Within(1e-3), $"left at {t:F2} s");
        }
        Assert.That(tips.LeftMps, Is.EqualTo(kmh4).Within(1e-6), "the left tip");
        Assert.That(tips.RightMps, Is.EqualTo(kmh4).Within(1e-6), "the right tip");
    }

    [Test]
    public void A_sample_is_taken_each_tenth_of_a_second_whatever_the_rate_it_is_asked_at()
    {
        // speeding up from 1 to 3 m/s over 3 s, each sample another speed: samples taken more often, or put off by a
        // look, tell another speed than samples a tenth of a second apart (a steady bend comes to the same speed whatever
        // the samples)
        var often = SpeedingUp(perSecond: 100, out int changes, out int offTheTenth);
        var fixRate = SpeedingUp(perSecond: 10, out _, out _);

        Assert.That(often.LeftMps, Is.EqualTo(fixRate.LeftMps).Within(1e-9));
        Assert.That(often.RightMps, Is.EqualTo(fixRate.RightMps).Within(1e-9));
        Assert.That(changes, Is.EqualTo(30), "a sample each tenth of a second over 3 s");
        Assert.That(offTheTenth, Is.EqualTo(0), "the speed changed between two tenths of a second");
    }

    [Test]
    public void Before_the_first_sample_nothing_is_told_and_from_it_never_less_than_the_least_speed()
    {
        var tips = new ToolTipSpeeds();
        Assert.That((tips.LeftMps, tips.RightMps), Is.EqualTo((0.0, 0.0)));

        // standing from the start: AgOpenGPS's average starts at 0 and reads under 0.1 m/s (a byte of 0) for its first
        // samples; ours takes the first sample whole, the least speed
        Place(tips, new Vec2(0, 0), 0, 0, 0);
        Place(tips, new Vec2(0, 0), 0, 0, 0.15);
        Assert.That((tips.LeftMps, tips.RightMps), Is.EqualTo((ToolTipSpeeds.MinMps, ToolTipSpeeds.MinMps)));

        Place(tips, new Vec2(0, Kmh8 * 0.15), 0, Kmh8, 0.3);
        Assert.That(tips.LeftMps, Is.EqualTo(ToolTipSpeeds.MinMps * 0.7 + Kmh8 * ToolTipSpeeds.NewShare).Within(1e-9));
    }

    [Test]
    public void A_look_that_is_no_number_tells_nothing_until_the_next_samples()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
            Place(tips, new Vec2(0, Kmh8 * i / 100.0), 0, Kmh8, i / 100.0);

        Assert.DoesNotThrow(() => Place(tips, new Vec2(double.NaN, 0), 0, Kmh8, 3.1));
        Assert.That((tips.LeftMps, tips.RightMps), Is.EqualTo((0.0, 0.0)), "the speeds before it were left to go out");

        Place(tips, new Vec2(0, 100), 0, Kmh8, 3.2);   // a start again, not 93 m in a tenth of a second
        Assert.That((tips.LeftMps, tips.RightMps), Is.EqualTo((0.0, 0.0)));
        Place(tips, new Vec2(0, 100 + Kmh8 * 0.15), 0, Kmh8, 3.35);
        Assert.That(tips.LeftMps, Is.EqualTo(Kmh8).Within(1e-9), "the first sample after it, whole");

        tips.Reset();
        Assert.That((tips.LeftMps, tips.RightMps), Is.EqualTo((0.0, 0.0)));
    }

    [Test]
    public void The_tips_moved_across_the_implement_are_never_read_as_speed()
    {
        var tips = new ToolTipSpeeds();
        for (int i = 0; i <= 300; i++)
            Place(tips, new Vec2(0, Kmh8 * i / 100.0), 0, Kmh8, i / 100.0);

        // the tool offset or the section widths changed: both tips 1.5 m right of where they were, the tractor
        // going on straight
        for (int i = 301; i <= 400; i++)
        {
            double t = i / 100.0;
            tips.Sample(new Vec2(0, Kmh8 * t), 0, -HalfTool + 1.5, HalfTool + 1.5, Kmh8, false, t);
            Assert.That(tips.LeftMps, Is.EqualTo(Kmh8).Within(1e-3), $"left at {t:F2} s");
            Assert.That(tips.RightMps, Is.EqualTo(Kmh8).Within(1e-3), $"right at {t:F2} s");
        }
    }

    // The tractor speeding up on a straight line from 1 to 3 m/s over 3 s, looked at perSecond times a second: how many
    // times the speed told changed, and how many of those were not on a tenth of a second.
    private static ToolTipSpeeds SpeedingUp(int perSecond, out int changes, out int offTheTenth)
    {
        const double v0 = 1, a = 2.0 / 3;
        var tips = new ToolTipSpeeds();
        changes = 0;
        offTheTenth = 0;
        double told = tips.LeftMps;
        for (int i = 0; i <= 3 * perSecond; i++)
        {
            double t = (double)i / perSecond;
            Place(tips, new Vec2(0, v0 * t + a * t * t / 2), 0, v0 + a * t, t);
            if (tips.LeftMps == told) continue;
            changes++;
            if (i % (perSecond / 10) != 0) offTheTenth++;
            told = tips.LeftMps;
        }
        return tips;
    }

    // The tractor round a bend at 8 km/h with the implement's middle on it, the bend's middle at (0, 0).
    private static ToolTipSpeeds DriveRound(double radius, bool clockwise, double seconds, int perSecond = 100)
    {
        var tips = new ToolTipSpeeds();
        double turn = Kmh8 / radius * (clockwise ? 1 : -1);
        for (int i = 0; i <= seconds * perSecond; i++)
        {
            double t = (double)i / perSecond;
            double bearing = turn * t; // from the bend's middle to the tractor
            var middle = new Vec2(radius * Math.Sin(bearing), radius * Math.Cos(bearing));
            double heading = bearing + (clockwise ? Math.PI / 2 : -Math.PI / 2);
            Place(tips, middle, heading, Kmh8, t);
        }
        return tips;
    }

    private static void Place(ToolTipSpeeds tips, Vec2 middle, double heading, double speed, double t, bool reversing = false)
        => tips.Sample(middle, heading, -HalfTool, HalfTool, speed, reversing, t);
}
