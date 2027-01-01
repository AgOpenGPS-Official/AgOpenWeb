// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// The U-turn's questions about a pass (is it in the field, has it a landing, is it worked) are asked of the pass
/// that is steered: one on the inside of a bend near A or B goes on past the bend (<see cref="CurveProcessing.CurvePass"/>).
/// </summary>
[TestFixture]
[NonParallelizable]
public class PassMeasuredPastBendTests
{
    private const double ToolWidth = 24.0;
    private const int Pass = -3; // 72 m east of the side

    private YouTurnPathingService _pathing = null!;
    private Boundary _boundary = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Tool.Overlap = 0;
        c.NumSections = 1;
        c.Tool.SetSectionWidth(0, (int)(ToolWidth * 100));
        _pathing = new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c);
        _boundary = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = new List<BoundaryPoint> { new(-60, 100, 0), new(300, 100, 0), new(300, -400, 0), new(-60, -400, 0) },
            },
        };
    }

    // Down the west side of a field, `side` metres of it straight, both corners rounded: 45 degrees on a 15 m radius,
    // and `past` metres straight past them, a point a metre.
    private static Models.Track.Track WestSide(int side, int past = 20)
    {
        const int Arc = 12;
        var pts = new List<Vec3> { new(0, 0, 0) };
        double head = GeometryMath.ToRadians(225);
        for (int i = 0; i < past + Arc + side + Arc + past; i++)
        {
            if (i >= past && i < past + Arc || i >= past + Arc + side && i < past + Arc + side + Arc) head -= GeometryMath.ToRadians(45.0 / Arc);
            pts.Add(new Vec3(pts[^1].Easting + Math.Sin(head), pts[^1].Northing + Math.Cos(head), 0));
        }
        return new Models.Track.Track { Name = "West side", Points = CurveProcessing.CalculateHeadings(pts), NoPassOffset = true };
    }

    [Test]
    public void A_pass_that_is_all_run_on_past_the_bends_is_in_the_field_and_has_a_landing()
    {
        var track = WestSide(30);
        Assert.That(CurveProcessing.CreateOffsetCurve(track.Points, Pass * ToolWidth), Is.Empty, "the offset takes away all of the curve's own");
        var steered = CurveProcessing.CurvePass(track.Points, Pass * ToolWidth).Points;
        double length = steered.Zip(steered.Skip(1), GeometryMath.Distance).Sum();
        var onIt = new Position { Easting = steered[steered.Count / 2].Easting, Northing = steered[steered.Count / 2].Northing };

        Assert.Multiple(() =>
        {
            Assert.That(length, Is.GreaterThan(YouTurnPathingService.MinLandingLength));
            Assert.That(_pathing.IsPathInsideCultivated(track, Math.PI, Pass, _boundary, null), Is.True);
            Assert.That(_pathing.InsideLength(track, Math.PI, Pass, _boundary, null), Is.EqualTo(length).Within(3));
            Assert.That(_pathing.IsPathLandable(track, Math.PI, Pass, _boundary, null, onIt, true, 100), Is.True);
            Assert.That(_pathing.IsPassWorked(track, Pass, 0, _boundary, null, (_, _) => true), Is.True, "painted all over");
            Assert.That(_pathing.IsPassWorked(track, Pass, 0, _boundary, null, (_, _) => false), Is.False);
        });
    }

    [Test]
    public void The_metres_past_the_bends_count_as_the_others_when_a_pass_is_looked_at_for_being_worked()
    {
        // Some 80 m along the side and 20 m past each bend: only those two ends painted, under half of it.
        var track = WestSide(130);
        double along = track.Points[track.Points.Count / 2].Easting - Pass * ToolWidth;
        var steered = CurveProcessing.CurvePass(track.Points, Pass * ToolWidth).Points;
        bool PastABend(double e, double n) => e > along + 0.5;
        double past = steered.Zip(steered.Skip(1)).Where(s => PastABend(s.Second.Easting, 0)).Sum(s => GeometryMath.Distance(s.First, s.Second));
        double all = steered.Zip(steered.Skip(1), GeometryMath.Distance).Sum();
        Assert.That(past / all, Is.InRange(0.2, 0.4));

        Assert.That(_pathing.IsPassWorked(track, Pass, 0, _boundary, null, PastABend), Is.False);
        Assert.That(_pathing.IsPassWorked(track, Pass, 0, _boundary, null, (e, n) => !PastABend(e, n)), Is.True);
    }

    // Every place looked at for the cover, and how far the furthest of them is from the pass steered.
    private double FurthestFromSteered(Models.Track.Track track, int pass, out List<Vec3> looked)
    {
        var steered = CurveProcessing.CurvePass(track.Points, pass * ToolWidth, track.IsClosed).Points;
        var asked = new List<Vec3>();
        _pathing.IsPassWorked(track, pass, 0, _boundary, null, (e, n) => { asked.Add(new Vec3(e, n, 0)); return false; });
        looked = asked;
        return asked.Max(p => steered.Zip(steered.Skip(1)).Min(s => FromSegment(p, s.First, s.Second)));
    }

    private static double FromSegment(Vec3 p, Vec3 a, Vec3 b)
    {
        double de = b.Easting - a.Easting, dn = b.Northing - a.Northing, sq = de * de + dn * dn;
        double t = sq > 0 ? Math.Clamp(((p.Easting - a.Easting) * de + (p.Northing - a.Northing) * dn) / sq, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(p.Easting - a.Easting - t * de, 2) + Math.Pow(p.Northing - a.Northing - t * dn, 2));
    }

    [TestCase(6, 30, Pass)]
    [TestCase(20, 30, Pass)]
    [TestCase(17, 130, -1)] // the offset takes the curve's points from 15 m before its end
    public void The_cover_is_looked_for_on_the_pass_that_is_steered_however_short_the_curve_is_past_its_bends(int past, int side, int pass)
    {
        double furthest = FurthestFromSteered(WestSide(side, past), pass, out var looked);
        Assert.That(looked, Has.Count.GreaterThan(3));
        Assert.That(furthest, Is.LessThan(2));
        var steered = CurveProcessing.CurvePass(WestSide(side, past).Points, pass * ToolWidth).Points;
        Assert.That(steered.Max(p => looked.Min(l => GeometryMath.Distance(l, p))), Is.LessThan(6), "all of the pass is looked at");
    }
}
