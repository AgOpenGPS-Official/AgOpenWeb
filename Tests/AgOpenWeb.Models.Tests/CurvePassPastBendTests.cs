// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// The passes on the inside of a curve that bends near its ends (a curve picked off the fence with A and B
/// in rounded corners): the offset takes away the bend, the curve's end and the first metres past it, and
/// the pass goes on past the bend, as AgOpenGPS's, which offsets the curve with its 200 m extensions on.
/// It ended at the bend, in the middle of the field.
/// </summary>
[TestFixture]
public class CurvePassPastBendTests
{
    // A curve of stretches, each so many metres long and turning so many degrees, a point a metre.
    private static List<Vec3> Curve(double heading, params (double Metres, double Degrees)[] stretches)
    {
        var pts = new List<Vec3> { new(0, 0, 0) };
        double head = GeometryMath.ToRadians(heading), e = 0, n = 0;
        foreach (var (metres, degrees) in stretches)
        {
            int steps = (int)Math.Round(metres);
            for (int i = 0; i < steps; i++)
            {
                head += GeometryMath.ToRadians(degrees) / steps;
                e += Math.Sin(head); n += Math.Cos(head);
                pts.Add(new Vec3(e, n, 0));
            }
        }
        return CurveProcessing.CalculateHeadings(pts);
    }

    private static double Arc(double radius, double degrees) => radius * GeometryMath.ToRadians(degrees);

    // Up a wave, 15 m either side of a straight line and 220 m long, a point every 2 m for 300 m; `from` is where
    // on the wave it starts, in degrees.
    private static List<Vec3> Wave(double from) =>
        CurveProcessing.CalculateHeadings([.. Enumerable.Range(0, 151).Select(i =>
            new Vec3(15 * Math.Sin(2 * Math.PI * i * 2 / 220 + GeometryMath.ToRadians(from)), i * 2, 0))]);

    // Down the west side of a field, both corners rounded: `turn` degrees turned to the east by A and by B,
    // on a 15 m radius; 20 m straight past A and B, as the drawn curve is stored.
    private static List<Vec3> WestSide(double side, double turn, double turnAtB) =>
        Curve(180 + turn, (20, 0), (Arc(15, turn), -turn), (side, 0), (Arc(15, turnAtB), -turnAtB), (20, 0));

    private static List<Vec3> Pass(List<Vec3> curve, double offset) =>
        CurveProcessing.ExtendPass(CurveProcessing.CurvePass(curve, offset));

    // AgOpenGPS: the curve lengthened 200 m at each end first, then offset (CABCurve).
    private static List<Vec3> AsAgOpenGps(List<Vec3> curve, double offset) =>
        CurveProcessing.CreateOffsetCurve(CurveProcessing.ExtendCurveEnds(curve), offset);

    private static double Length(IReadOnlyList<Vec3> line) =>
        line.Zip(line.Skip(1), GeometryMath.Distance).Sum();

    private static double FarFrom(IReadOnlyList<Vec3> line, Vec3 p)
    {
        double best = double.MaxValue;
        for (int i = 1; i < line.Count; i++)
            best = Math.Min(best, GeometryMath.PointToSegmentDistance(p.Easting, p.Northing,
                line[i - 1].Easting, line[i - 1].Northing, line[i].Easting, line[i].Northing));
        return best;
    }

    // East of the side (the field) is the left of a line driven south.
    [TestCase(-24, 45, 45)]
    [TestCase(-54, 45, 45)]
    [TestCase(-72, 45, 45)]
    [TestCase(-72, 60, 20)] // the bend at B taken away, its end kept
    [TestCase(-72, 20, 60)]
    [TestCase(-72, 0, 45)]  // no bend at A
    [TestCase(24, 45, 45)]  // the outside of the bends
    public void A_pass_goes_on_past_the_bends_near_A_and_B_as_AgOpenGPSs(double offset, double turnAtA, double turnAtB)
    {
        var curve = WestSide(150, turnAtA, turnAtB);
        var pass = Pass(curve, offset);
        var theirs = AsAgOpenGps(curve, offset);

        Assert.Multiple(() =>
        {
            // No shorter than AgOpenGPS's but for the metres round the bend, and on its line all the way
            // (ours goes on 200 m from where it is clear, theirs to 200 m past the curve's end).
            Assert.That(Length(pass), Is.GreaterThan(Length(theirs) - 5));
            Assert.That(theirs.Max(p => FarFrom(pass, p)), Is.LessThan(0.5), "all of AgOpenGPS's pass is on it");
            var reference = CurveProcessing.ExtendCurveEnds(curve, 400);
            Assert.That(pass.Min(p => FarFrom(reference, p)), Is.GreaterThan(Math.Abs(offset) - 0.3), "never nearer the curve than the pass is");
            Assert.That(pass.Zip(pass.Skip(1), GeometryMath.Distance).Max(), Is.LessThan(8), "no jump across the field");
        });
    }

    // One corner, so near A that A's run-on takes away nearly all of the pass past it: the pass still ends at B
    // the way the curve runs there, not the way the last of the corner's points lie.
    [TestCase(90, 120, 133.5)]
    [TestCase(90, 120, 134)]
    [TestCase(90, 120, 135)]
    [TestCase(90, 120, 150)] // all of it taken away: from A's run-on over into B's
    [TestCase(60, 120, 219)]
    [TestCase(60, 120, 222.5)]
    [TestCase(120, 180, 100)]
    [TestCase(120, 180, 101)]
    public void A_corner_near_A_leaves_the_far_end_of_the_pass_along_the_curve(double corner, double side, double offset)
    {
        var fromA = Curve(0, (20, 0), (Arc(15, corner), corner), (side, 0));
        var fromB = Curve(0, (side, 0), (Arc(15, corner), corner), (20, 0));
        Assert.Multiple(() =>
        {
            foreach (var curve in new[] { fromA, fromB })
            {
                var pass = Pass(curve, offset);
                var theirs = AsAgOpenGps(curve, offset);
                Assert.That(WayAt(pass, true), Is.EqualTo(WayAt(curve, true)).Within(0.5), "before A");
                Assert.That(WayAt(pass, false), Is.EqualTo(WayAt(curve, false)).Within(0.5), "past B");
                Assert.That(theirs.Max(p => FarFrom(pass, p)), Is.LessThan(0.5), "all of AgOpenGPS's pass is on it");
            }
        });
    }

    // Each pass of a curve lies where AgOpenGPS's does, and there is none where it has none. Inside two
    // corners whose ways past A and B come together the passes end: the curve's own offset still left a few points
    // beside a corner, a piece of a pass across the middle of the field (#1307). Down a wave the offset takes away
    // points near B that are not at the bend beside it, and the pass ran on past B along what was left of that bend.
    [TestCase("two corners", -12, 20)]
    [TestCase("two wide corners", -12, 20)]
    [TestCase("one corner", -12, 13)]
    [TestCase("a wave", -10, 20)]
    [TestCase("a wave", 10, 20)]
    [TestCase("a wave from 100", 3, 25)]   // bent at A, and no point of the pass taken away: it was not run on past A
    [TestCase("a wave from 130", -3, 25)]  // the same at B
    public void Every_pass_lies_where_AgOpenGPSs_does(string shape, double apart, int passes)
    {
        var curve = shape switch
        {
            "two corners" => WestSide(150, 95, 100),
            "two wide corners" => WestSide(150, 45, 45),
            "one corner" => WestSide(150, 0, 110),
            "a wave" => Wave(15),
            _ => Wave(double.Parse(shape["a wave from ".Length..])),
        };
        int with = 0, without = 0;
        Assert.Multiple(() =>
        {
            for (int pass = 1; pass <= passes; pass++)
            {
                double offset = pass * apart;
                var made = CurveProcessing.CurvePass(curve, offset);
                var theirs = AsAgOpenGps(curve, offset);
                if (theirs.Count < 2)
                {
                    without++;
                    Assert.That(made.Points, Is.Empty, $"{offset} m: no pass, as AgOpenGPS");
                    Assert.That(made.PercentRemoved, Is.EqualTo(100), $"{offset} m: and it says that none of it is left");
                    continue;
                }
                with++;
                Assert.That(made.Points, Has.Count.GreaterThanOrEqualTo(2), $"{offset} m: a pass, as AgOpenGPS");
                if (made.Points.Count < 2) continue;
                Assert.That(Between(made.Points).Max(p => FarFrom(theirs, p)), Is.LessThan(0.5), $"{offset} m: all of it is on AgOpenGPS's");
                var ours = CurveProcessing.ExtendPass(made);
                // But for the far ends of the 200 m: ours are measured from the pass, AgOpenGPS's from A and B.
                Assert.That(Between(theirs).Where(p => Math.Min(GeometryMath.Distance(p, theirs[0]), GeometryMath.Distance(p, theirs[^1])) > 5).Max(p => FarFrom(ours, p)),
                    Is.LessThan(0.5), $"{offset} m: all of AgOpenGPS's is on it");
            }
        });
        TestContext.Out.WriteLine($"{shape}: {with} passes, {without} places with none");
    }

    /// <summary>A quarter bend of radius R between two straights, a point every <paramref name="spacing"/>: each point was
    /// offset square to the stretch after it, so from half the radius in the bend was left out and the pass cut it, up to
    /// 13.5 m beside where it lies with R 100 m (#1368; as AgOpenGPS the heading at a point is the one
    /// through it).</summary>
    [Test]
    public void Inside_a_wide_bend_every_pass_lies_on_its_arc([Values(30.0, 60.0, 100.0)] double radius,
        [Values(0.9, 1.5, 2.0)] double spacing, [Values(0.3, 0.55, 0.85)] double share)
    {
        var line = new List<Vec3>();
        for (double n = -150; n < 0; n += spacing) line.Add(new Vec3(0, n, 0));
        int parts = (int)(radius * Math.PI / 2 / spacing);
        for (int i = 0; i <= parts; i++)
            line.Add(new Vec3(radius - radius * Math.Cos(i * Math.PI / 2 / parts), radius * Math.Sin(i * Math.PI / 2 / parts), 0));
        for (double e = spacing; e <= 150; e += spacing) line.Add(new Vec3(radius + e, radius, 0));
        CurveProcessing.CalculateHeadings(line);
        double d = radius * share;

        var pass = CurveProcessing.CurvePass(line, d).Points;

        double off = 0;
        for (int i = 0; i <= 30; i++)
            off = Math.Max(off, FarFrom(pass, new Vec3(radius - (radius - d) * Math.Cos(i * Math.PI / 60), (radius - d) * Math.Sin(i * Math.PI / 60), 0)));
        Assert.That(off, Is.LessThan(0.1), "how far the pass is from its own arc, m");
    }

    /// <summary>A short stretch after a gentle bend: moved along the bisector, the point goes on d x tan(half the turn)
    /// along the stretch after it, 5 m here, past the offset of its end: the pass came back 2 m before it went on.</summary>
    [TestCase(3.0, 0.0)] // the curve's last stretch
    [TestCase(3.0, 100.0)]
    [TestCase(1.5, 100.0)]
    [TestCase(8.0, 100.0)] // long enough for one of its two bends, not for both
    public void A_pass_does_not_come_back_at_a_short_stretch(double stretch, double after)
    {
        double turn = GeometryMath.ToRadians(9.5);
        var line = new List<Vec3> { new(0, 0, 0), new(0, 145, 0), new(stretch * Math.Sin(turn), 145 + stretch * Math.Cos(turn), 0) };
        if (after > 0) line.Add(new Vec3(line[2].Easting + after * Math.Sin(2 * turn), line[2].Northing + after * Math.Cos(2 * turn), 0));
        CurveProcessing.CalculateHeadings(line);

        foreach (double d in new[] { 20.0, 30, 40, 60, 80 })
        {
            var pass = Pass(line, d);
            for (int i = 2; i < pass.Count; i++)
            {
                double ahead = (pass[i].Easting - pass[i - 1].Easting) * (pass[i - 1].Easting - pass[i - 2].Easting)
                    + (pass[i].Northing - pass[i - 1].Northing) * (pass[i - 1].Northing - pass[i - 2].Northing);
                Assert.That(ahead, Is.GreaterThan(0), $"pass {d:F0} m in comes back at ({pass[i - 1].Easting:F1}, {pass[i - 1].Northing:F1})");
            }
        }
    }

    [Test]
    public void Inside_a_corner_past_the_end_of_Bs_run_on_the_pass_is_As_run_on_alone()
    {
        // 180 m inside a 110 degree corner the ways past A and B meet 257 m from it, past the end of B's 200 m:
        // the pass is the way past A, up to there, as AgOpenGPS's.
        var curve = WestSide(150, 0, 110);
        var made = CurveProcessing.CurvePass(curve, -180);
        var theirs = AsAgOpenGps(curve, -180);
        Assert.Multiple(() =>
        {
            Assert.That(theirs.Min(p => p.Northing), Is.GreaterThan(curve[0].Northing + 30), "all of it is before A");
            Assert.That((made.StartKept, made.EndKept), Is.EqualTo((true, false)));
            Assert.That(theirs.Max(p => FarFrom(CurveProcessing.ExtendPass(made), p)), Is.LessThan(0.5));
        });
    }

    // The way (degrees) a line runs at its start or end, over its last 10 points.
    private static double WayAt(IReadOnlyList<Vec3> line, bool start)
    {
        var (a, b) = start ? (line[0], line[Math.Min(10, line.Count - 1)]) : (line[^Math.Min(11, line.Count)], line[^1]);
        double way = GeometryMath.ToDegrees(Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing));
        return way < -90 ? way + 360 : way;
    }

    [Test]
    public void A_wavering_start_does_not_turn_the_end_of_the_pass()
    {
        // The first metres of a driven curve waver (30 degrees one way, 45 back), and it bends at B: the pass
        // runs on before A the way the curve is run on there.
        var curve = Curve(0, (4, 30), (4, -45), (120, 0), (Arc(15, 60), 60), (20, 0));
        foreach (double offset in new[] { 18.0, -18.0 })
        {
            var pass = Pass(curve, offset);
            var runOn = CurveProcessing.ExtendCurveEnds(curve);
            Assert.That(WayAt(pass, true), Is.EqualTo(WayAt(runOn, true)).Within(0.5), $"{offset} m");
        }
    }

    [Test]
    public void A_side_the_offset_takes_away_leaves_a_pass_only_where_the_ways_past_A_and_B_meet()
    {
        // 30 m between two 45 degree bends: 72 m inside there is nothing beside the side itself, and the ways past
        // A and past B meet, 72 m from the curve all along, as in AgOpenGPS.
        var curve = WestSide(30, 45, 45);
        var pass = Pass(curve, -72);
        var theirs = AsAgOpenGps(curve, -72);
        var reference = CurveProcessing.ExtendCurveEnds(curve, 400);
        Assert.Multiple(() =>
        {
            Assert.That(theirs.Max(p => FarFrom(pass, p)), Is.LessThan(0.5), "all of AgOpenGPS's pass is on it");
            Assert.That(Between(pass).Min(p => FarFrom(reference, p)), Is.GreaterThan(71.7), "never nearer the curve than the pass is");
        });
    }

    // The points of a line half a metre apart, those between its own points with them.
    private static IEnumerable<Vec3> Between(IReadOnlyList<Vec3> line)
    {
        for (int i = 1; i < line.Count; i++)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(GeometryMath.Distance(line[i - 1], line[i]) / 0.5));
            for (int k = 0; k <= steps; k++)
                yield return new Vec3(line[i - 1].Easting + (line[i].Easting - line[i - 1].Easting) * k / steps,
                    line[i - 1].Northing + (line[i].Northing - line[i - 1].Northing) * k / steps, 0);
        }
    }

    [Test]
    public void A_line_moved_sideways_to_be_saved_gets_nothing_past_its_ends()
    {
        // A driven curve is moved to the implement's edge and a reference line is nudged by the plain offset, and
        // the line that comes out is saved: a hook at its end (8 m radius) is left out, and nothing is put past it.
        var curve = Curve(0, (150, 0), (Arc(8, 60), 60), (4, 0));
        var moved = CurveProcessing.CreateOffsetCurve(curve, 12);
        Assert.That(moved.Max(p => p.Northing), Is.LessThan(curve.Max(p => p.Northing)), "it ends where the hook begins");
        Assert.That(moved.Min(p => p.Northing), Is.EqualTo(curve[0].Northing).Within(0.01), "and starts beside its start");
        Assert.That(Length(moved), Is.LessThan(Length(curve)));
    }

    [Test]
    public void The_pass_that_is_run_on_bends_as_the_curve_does()
    {
        var pass = Pass(WestSide(150, 45, 45), -72);
        double Heading(int i) => Math.Atan2(pass[i + 1].Easting - pass[i].Easting, pass[i + 1].Northing - pass[i].Northing);
        double Turned(double from, double to) => Math.Abs(GeometryMath.ToDegrees(Math.IEEERemainder(to - from, 2 * Math.PI)));
        Assert.Multiple(() =>
        {
            Assert.That(Turned(Heading(0), Heading(pass.Count / 2)), Is.EqualTo(45).Within(3), "past A along the way the curve runs there");
            Assert.That(Turned(Heading(pass.Count / 2), Heading(pass.Count - 2)), Is.EqualTo(45).Within(3), "and past B");
        });
    }

    [Test]
    public void Between_the_arms_of_a_U_a_pass_that_does_not_fit_has_no_tail()
    {
        // Up one side, round and down the other, 100 m apart: 60 m inside one arm is 40 m from the other,
        // and past the ends it is as near the other arm's extension.
        var pts = new List<Vec3>();
        for (int i = 0; i <= 200; i++) pts.Add(new Vec3(0, i, 0));
        for (int i = 1; i < 157; i++) pts.Add(new Vec3(50 - 50 * Math.Cos(i / 50.0), 200 + 50 * Math.Sin(i / 50.0), 0));
        for (int i = 0; i <= 200; i++) pts.Add(new Vec3(100, 200 - i, 0));
        var curve = CurveProcessing.CalculateHeadings(pts);
        var made = CurveProcessing.CurvePass(curve, 60);

        Assert.That(made.StartKept || made.EndKept, Is.False);
        Assert.That(CurveProcessing.ExtendPass(made), Is.EqualTo(made.Points), "nothing run on");
    }

    [Test]
    public void A_curve_whose_ends_face_each_other_still_ends_at_A_and_B()
    {
        // The long way round a rounded square, A and B 40 m apart on its south side (#694).
        var pts = new List<Vec3>();
        double e = 80, n = 0, head = -Math.PI / 2;
        void Go(int metres, double degrees)
        {
            for (int i = 0; i < metres; i++)
            {
                head += GeometryMath.ToRadians(degrees) / metres;
                e += Math.Sin(head); n += Math.Cos(head);
                pts.Add(new Vec3(e, n, 0));
            }
        }
        pts.Add(new Vec3(e, n, 0));
        Go(50, 0); Go(31, 90); Go(160, 0); Go(31, 90); Go(140, 0); Go(31, 90); Go(160, 0); Go(31, 90); Go(50, 0);
        var curve = CurveProcessing.CalculateHeadings(pts);
        var made = CurveProcessing.CurvePass(curve, 30);

        Assert.Multiple(() =>
        {
            Assert.That(made.StartIsEnd && made.EndIsEnd, Is.True, "the ends face each other");
            Assert.That(CurveProcessing.ExtendPass(made), Is.EqualTo(made.Points), "no tail");
        });
    }
}
