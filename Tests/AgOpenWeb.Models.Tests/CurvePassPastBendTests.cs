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
    // Down the west side of a field, both corners rounded: `turn` degrees turned to the east by A and by B,
    // on a 15 m radius, a point a metre; 20 m straight past A and B, as the drawn curve is stored.
    private static List<Vec3> WestSide(double side, double turn, double turnAtB)
    {
        var pts = new List<Vec3> { new(0, 0, 0) };
        double head = Math.PI + GeometryMath.ToRadians(turn), e = 0, n = 0; // towards the south-west at A
        void Go(double metres, double degrees)
        {
            int steps = (int)Math.Round(metres);
            for (int i = 0; i < steps; i++)
            {
                head += GeometryMath.ToRadians(degrees) / steps;
                e += Math.Sin(head); n += Math.Cos(head);
                pts.Add(new Vec3(e, n, 0));
            }
        }
        Go(20, 0);
        Go(15 * GeometryMath.ToRadians(turn), -turn);
        Go(side, 0);
        Go(15 * GeometryMath.ToRadians(turnAtB), -turnAtB);
        Go(20, 0);
        return CurveProcessing.CalculateHeadings(pts);
    }

    private static List<Vec3> Pass(List<Vec3> curve, double offset) =>
        CurveProcessing.ExtendPass(CurveProcessing.CurvePass(curve, offset));

    // AgOpenGPS: the curve lengthened 200 m at each end first, then offset (CABCurve).
    private static List<Vec3> AsAgOpenGps(List<Vec3> curve, double offset) =>
        CurveProcessing.CurvePass(CurveProcessing.ExtendCurveEnds(curve), offset).Points;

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
