// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// The wide turn walks the turn line between its two arcs, corner to corner. Where the field ends
/// in a tip (the end of the passes and a side fence nearly along them meeting at a sharp angle),
/// the walk turned round the tip's corner on the spot: a 20 m spreader on a tester's field (the
/// farm job harness, 28 and 30 Nov 2026), its turn three passes over, had 135° of turn in 2 m of
/// path. At 10 km/h the tractor ran on past the corner, more than 4 m off the path, the turn was
/// taken as done ("Guidance reached end of turn path") with the next pass still 45 m across, and
/// AutoSteer, steering for it, went off at the hard fence. The walk now goes round the turn line
/// with its corners rounded to the U-turn radius, which a tractor can drive.
/// </summary>
[TestFixture, NonParallelizable] // ConfigurationStore is a singleton.
public class WideTurnRoundTipTests
{
    private const double FromBoundary = 2.0;
    private const double Width = 20.0;
    private const double Radius = 5.4;

    // Passes run north, 20 m apart, pass 0 along x = 10 (the line along x = 0). The end of the
    // field slants up to a tip at (20, 145), 25° to the passes, and the east side runs back down
    // from it at 20° to them: the pass three over to the east (x = 70) ends 120 m before pass 0.
    // With a neck: a second piece of field south of it, joined by a strip 8 m wide, where the turn
    // area is narrower than twice the U-turn radius.
    private static List<Vec2> Wedge(bool clockwise, bool neck = false)
    {
        var fence = new List<Vec2> { new(20, 145), new(80, -20), new(80, -200) };
        if (neck)
            fence.AddRange(new Vec2[] { new(4, -200), new(4, -260), new(80, -260), new(80, -400), new(-60, -400), new(-60, -260), new(-4, -260), new(-4, -200) });
        fence.AddRange(new Vec2[] { new(-60, -200), new(-60, 0) });
        if (!clockwise) fence.Reverse();
        return fence;
    }

    private static YouTurnCreationService NewCreation(ListLogger log)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Vehicle.Wheelbase = 2.9;
        c.Tool.Width = Width;
        c.Tool.Overlap = 0;
        c.Tool.Offset = 0;
        c.NumSections = 1;
        c.Tool.SetSectionWidth(0, (int)(Width * 100));
        c.Guidance.UTurnDistanceFromBoundary = FromBoundary;
        c.Guidance.UTurnRadius = Radius;
        c.Guidance.UTurnExtension = 20.0;
        c.Guidance.UTurnStyle = 0;
        return new YouTurnCreationService(log, new PolygonOffsetService(), c);
    }

    /// <summary>Pass 0 (x = 10) north from y = 40, two rows skipped to the right: the turn lands on x = 70.</summary>
    private static YouTurnCreationService.TurnPathResult TurnAtTheTip(ListLogger log, bool clockwise, bool neck = false)
    {
        const double x = Width / 2, y = 40;
        var creation = NewCreation(log);
        var fence = Wedge(clockwise, neck);
        var field = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        };
        var turnLine = new PolygonOffsetService().CreateInwardOffset(fence, FromBoundary)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        var track = AgOpenWeb.Models.Track.Track.FromABLine("AB", new Vec3(0, -300, 0), new Vec3(0, 300, 0));
        var guidance = new GuidanceWorkingState { IsHeadingSameWay = true, HowManyPathsAway = 0 };
        double toEnd = 120 - y;
        var turn = new YouTurnWorkingState { IsTurnLeft = false, DistanceToHeadland = toEnd };
        return creation.CreateTurnPath(new Position { Easting = x, Northing = y, Heading = 0 }, track,
            headingRadians: 0, abHeading: 0, field, turnLine, guidance, turn,
            uTurnSkipRows: 2, headlandCalculatedWidth: 20, headlandDistance: toEnd);
    }

    [TestCase(false, false, TestName = "Round the tip of a field the wide turn bends no tighter than the U-turn radius (fence anticlockwise)")]
    [TestCase(true, false, TestName = "Round the tip of a field the wide turn bends no tighter than the U-turn radius (fence clockwise)")]
    [TestCase(false, true, TestName = "Round the tip of a field with a narrow neck elsewhere the wide turn bends no tighter than the U-turn radius (fence anticlockwise)")]
    [TestCase(true, true, TestName = "Round the tip of a field with a narrow neck elsewhere the wide turn bends no tighter than the U-turn radius (fence clockwise)")]
    public void The_wide_turn_rounds_the_tip(bool clockwise, bool neck)
    {
        var log = new ListLogger();
        var turn = TurnAtTheTip(log, clockwise, neck);

        Assert.That(turn.Path, Is.Not.Null, "a turn");
        var path = turn.Path!;
        double tightest = YouTurnCreationService.TightestBend(path);
        double north = path.Max(p => p.Northing);
        TestContext.Out.WriteLine($"{path.Count} points, tightest bend {tightest:F2} m, furthest north {north:F1}, "
            + $"lands ({path[^1].Easting:F1},{path[^1].Northing:F1})");
        Assert.Multiple(() =>
        {
            // A real turn, not a chord: a path of two points has no bend to measure.
            Assert.That(path.Count, Is.GreaterThanOrEqualTo(20), "a turn of many points");
            Assert.That(Math.Abs(Math.IEEERemainder(path[0].Heading, 2 * Math.PI)), Is.LessThan(0.2), "it starts heading north, along the pass");
            Assert.That(Math.Abs(Math.IEEERemainder(path[^1].Heading - Math.PI, 2 * Math.PI)), Is.LessThan(0.2), "it ends heading south, along the next pass");
            Assert.That(path[^1].Easting, Is.EqualTo(70).Within(0.5), "the scenario: it lands three passes over");
            Assert.That(path.Max(p => p.Easting), Is.LessThan(75), "the scenario: the wide turn, not round the field");
            // Walked corner to corner, the turn bent round the tip's corner at under a metre.
            Assert.That(tightest, Is.GreaterThan(YouTurnCreationService.WalkBendShare * Radius),
                "no bend of the path tighter than the U-turn radius");
            Assert.That(path.All(p => InsideTurnLine(clockwise, neck, p)), Is.True, "inside the turn line all the way");
        });
    }

    // Two blocks, west (x -60..30) and east (50..80), joined by a strip 8 m wide across 30..50: along
    // their north fence (y = 128) with the strip there, the turn line runs straight past it; with the
    // strip at y = 60..68 the turn line goes down the west block's east side, across the strip and up
    // the east block's west side. The turn area in the strip (4 m) is narrower than twice the U-turn
    // radius, so the rounded turn line is two pieces, one per block: the arcs from pass 0 (x = 10) and
    // onto x = 70 are across from different pieces.
    private static List<Vec2> TwoBlocks(bool stripAtTheEnd) => stripAtTheEnd
        ? new List<Vec2> { new(-60, -200), new(30, -200), new(30, 120), new(50, 120), new(50, -200), new(80, -200), new(80, 128), new(-60, 128) }
        : new List<Vec2> { new(-60, -200), new(30, -200), new(30, 60), new(50, 60), new(50, -200), new(80, -200), new(80, 128), new(50, 128), new(50, 68), new(30, 68), new(30, 128), new(-60, 128) };

    private static YouTurnCreationService.TurnPathResult TurnAcrossTwoBlocks(ListLogger log, bool stripAtTheEnd)
    {
        const double x = Width / 2, y = 100;
        var creation = NewCreation(log);
        var fence = TwoBlocks(stripAtTheEnd);
        var field = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        };
        var turnLine = new PolygonOffsetService().CreateInwardOffset(fence, FromBoundary)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        var track = AgOpenWeb.Models.Track.Track.FromABLine("AB", new Vec3(0, -300, 0), new Vec3(0, 300, 0));
        var guidance = new GuidanceWorkingState { IsHeadingSameWay = true, HowManyPathsAway = 0 };
        double toEnd = 128 - FromBoundary - y;
        var turn = new YouTurnWorkingState { IsTurnLeft = false, DistanceToHeadland = toEnd };
        return creation.CreateTurnPath(new Position { Easting = x, Northing = y, Heading = 0 }, track,
            headingRadians: 0, abHeading: 0, field, turnLine, guidance, turn,
            uTurnSkipRows: 2, headlandCalculatedWidth: 20, headlandDistance: toEnd);
    }

    /// <summary>
    /// Arcs across from two pieces of the rounded turn line: the line is walked as it is, and a wide
    /// turn is made where that walk is drivable (a straight edge past the neck), not where it goes round
    /// the neck's corners: walked round them, the turn went 120 m down the neck and back, with bends of
    /// 2.2 m on a 5.4 m radius.
    /// </summary>
    [TestCase(true, TestName = "Across a neck along a straight end of the field the wide turn is still made")]
    [TestCase(false, TestName = "Across a neck whose turn line goes round corners no turn bends tighter than the U-turn radius")]
    public void A_wide_turn_across_a_neck(bool stripAtTheEnd)
    {
        var log = new ListLogger();
        var turn = TurnAcrossTwoBlocks(log, stripAtTheEnd);
        TestContext.Out.WriteLine(turn.Path == null ? "no turn" : $"{turn.Path.Count} points, tightest bend {YouTurnCreationService.TightestBend(turn.Path):F2} m, max north {turn.Path.Max(p => p.Northing):F1}, lands ({turn.Path[^1].Easting:F1},{turn.Path[^1].Northing:F1})");
        foreach (var l in log.Lines.Where(l => l.Contains("neck") || l.Contains("not built") || l.Contains("omega"))) TestContext.Out.WriteLine(l);
        if (stripAtTheEnd)
        {
            Assert.That(turn.Path, Is.Not.Null, "a turn");
            Assert.That(turn.Path![^1].Easting, Is.EqualTo(70).Within(0.5), "onto x = 70");
            Assert.That(turn.Path.Max(p => p.Easting), Is.LessThan(75), "the wide turn along the end, not round the field");
        }
        else if (turn.Path != null)
        {
            Assert.That(YouTurnCreationService.TightestBend(turn.Path), Is.GreaterThan(YouTurnCreationService.WalkBendShare * Radius),
                "no bend of the path tighter than the U-turn radius");
        }
    }

    // A tip of 90°: the end of the field rises at 35° to the passes' square from the west, and falls at
    // 55° to the east fence. With the U-turn radius 5.4 m the rounded turn line keeps 2.2 m clear of
    // the turn line's corner; the first arc out of pass x = -30, seated against the turn line as it is,
    // reaches into that cut-off corner and ends outside the rounded line.
    private static List<Vec2> RightAngleTip(bool clockwise)
    {
        double toRad = Math.PI / 180;
        var fence = new List<Vec2>
        {
            new(25, 145), new(85, 145 - 60 * Math.Tan(55 * toRad)), new(85, -300), new(-100, -300), new(-100, 145 - 125 * Math.Tan(35 * toRad)),
        };
        if (!clockwise) fence.Reverse();
        return fence;
    }

    private static YouTurnCreationService.TurnPathResult TurnInto(ListLogger log, List<Vec2> fence, double x)
    {
        var creation = NewCreation(log);
        var field = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        };
        var turnLine = new PolygonOffsetService().CreateInwardOffset(fence, FromBoundary)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        double end = -100;
        while (GeometryMath.IsPointInPolygon(turnLine, new Vec3(x, end, 0))) end += 0.5;
        double y = end - 40, toEnd = 40;
        var track = AgOpenWeb.Models.Track.Track.FromABLine("AB", new Vec3(0, -400, 0), new Vec3(0, 400, 0));
        var guidance = new GuidanceWorkingState { IsHeadingSameWay = true, HowManyPathsAway = (int)Math.Round((x - Width / 2) / Width) };
        var turn = new YouTurnWorkingState { IsTurnLeft = false, DistanceToHeadland = toEnd };
        return creation.CreateTurnPath(new Position { Easting = x, Northing = y, Heading = 0 }, track,
            headingRadians: 0, abHeading: 0, field, turnLine, guidance, turn,
            uTurnSkipRows: 2, headlandCalculatedWidth: 20, headlandDistance: toEnd);
    }

    /// <summary>
    /// The arcs are seated against the turn line as it is. One that reaches into a corner the rounding
    /// cuts off has its end outside the rounded line, so the line as it is was walked from there, round
    /// the corner: 1.75 m, smoothed, at a 5.4 m radius. Such a walk makes no wide turn, and another
    /// turn is made in its place.
    /// </summary>
    [TestCase(false, TestName = "An arc into a corner the rounding cuts off makes no wide turn round that corner (fence anticlockwise)")]
    [TestCase(true, TestName = "An arc into a corner the rounding cuts off makes no wide turn round that corner (fence clockwise)")]
    public void An_arc_into_a_corner_the_rounding_cuts_off(bool clockwise)
    {
        var log = new ListLogger();
        var turn = TurnInto(log, RightAngleTip(clockwise), -30);
        foreach (var l in log.Lines.Where(l => l.Contains("bends") || l.Contains("omega"))) TestContext.Out.WriteLine(l);

        Assert.That(turn.Path, Is.Not.Null, "a turn is still made");
        var path = turn.Path!;
        double tightest = YouTurnCreationService.TightestBend(path);
        // The way the path runs over its first and last 2 m, degrees from north.
        double Way(Vec3 a, Vec3 b) => Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing) * 180 / Math.PI;
        var near = path.First(p => GeometryMath.Distance(p, path[0]) >= 2);
        var back = path.Last(p => GeometryMath.Distance(p, path[^1]) >= 2);
        double length = 0;
        for (int i = 1; i < path.Count; i++) length += GeometryMath.Distance(path[i - 1], path[i]);
        TestContext.Out.WriteLine($"{path.Count} points, {length:F1} m, tightest bend {tightest:F2} m, "
            + $"leaves at {Way(path[0], near):F1}°, lands ({path[^1].Easting:F1},{path[^1].Northing:F1}) at {Way(back, path[^1]):F1}°");
        Assert.Multiple(() =>
        {
            Assert.That(log.Lines.Any(l => l.Contains("the walk along the turn line from the arcs bends")), Is.True,
                "the scenario: the wide turn walked round the corner, and was refused");
            // A turn, not a chord across to the pass (on which no bend is measured): it leaves going
            // north and lands going south, at least half a circle of the radius and the 30 m across long.
            Assert.That(path.Count, Is.GreaterThan(20), "a turn's points");
            Assert.That(length, Is.GreaterThan(Math.PI * Radius + 30 - 2 * Radius), "a turn's length, m");
            Assert.That(Way(path[0], near), Is.EqualTo(0).Within(10), "leaves the pass going north");
            Assert.That(Math.Abs(Way(back, path[^1])), Is.EqualTo(180).Within(10), "lands going south");
            Assert.That(path[^1].Easting, Is.EqualTo(30).Within(0.5), "onto the pass three over");
            // The smoothing pulls an arc a little tighter than the radius (to about 0.8 of it in these
            // fields, whatever the walk): the corner walked was a third of it.
            Assert.That(tightest, Is.GreaterThan(0.75 * Radius), "no bend of the path round the corner");
        });
    }

    // A wide turn's path as the generator binds it, before its legs: a quarter circle right at the
    // radius, a point every tenth of it, then the turn line walked from its end, its vertices only,
    // then the second arc. The walk leaves the first arc kinked 60° further right at its last point.
    private static (List<Vec3> Line, int ArcEnd, int SecondArc) KinkedWalk(double radius)
    {
        double step = radius * 0.1;
        var line = new List<Vec3>();
        double e = 0, n = 0, h = 0;
        line.Add(new Vec3(e, n, h));
        while (h < Math.PI / 2)
        {
            e += step * Math.Sin(h);
            n += step * Math.Cos(h);
            h += step / radius;
            line.Add(new Vec3(e, n, h));
        }
        int arcEnd = line.Count - 1;
        double walk = h + Math.PI / 3;
        foreach (double d in new[] { 5.0, 10.0 })
            line.Add(new Vec3(e + d * Math.Sin(walk), n + d * Math.Cos(walk), walk));
        e += 10 * Math.Sin(walk);
        n += 10 * Math.Cos(walk);
        int secondArc = line.Count;
        for (int i = 1; i <= 15; i++)
        {
            e += step * Math.Sin(walk);
            n += step * Math.Cos(walk);
            walk += step / radius;
            line.Add(new Vec3(e, n, walk));
        }
        return (line, arcEnd, secondArc);
    }

    /// <summary>
    /// A wide turn's walk is measured at its joins with the arcs, the arcs round them giving the
    /// chords (<see cref="YouTurnCreationService.TightestBendAt"/>). The slice of the walk with two arc
    /// points either side leaves the joins out, their chords running off it, and reads a 60° kink where
    /// the walk leaves the first arc as no bend.
    /// </summary>
    [Test]
    public void A_kink_where_a_walk_leaves_an_arc_is_measured()
    {
        const double radius = 5.4;
        var (line, arcEnd, secondArc) = KinkedWalk(radius);
        double atJoins = YouTurnCreationService.TightestBendAt(line, arcEnd, secondArc);
        double slice = YouTurnCreationService.TightestBend(line.GetRange(arcEnd - 1, secondArc + 2 - (arcEnd - 1)));
        TestContext.Out.WriteLine($"at the joins {atJoins:F2} m, the old slice {slice:F2} m");
        Assert.Multiple(() =>
        {
            Assert.That(atJoins, Is.LessThan(0.5 * radius), "the kink is measured");
            Assert.That(slice, Is.GreaterThan(YouTurnCreationService.WalkBendShare * radius), "the old slice missed it");
        });
    }

    /// <summary>A point without a chord's length of the line either side can't be measured: NaN, not no bend.</summary>
    [Test]
    public void A_point_with_no_room_for_its_chords_is_not_measured()
    {
        var line = new List<Vec3> { new(0, 0, 0), new(0, 1.5, 0), new(1.5, 1.5, 0), new(1.5, 3, 0) };
        Assert.Multiple(() =>
        {
            Assert.That(YouTurnCreationService.TightestBend(line), Is.EqualTo(double.PositiveInfinity), "the whole line, as before");
            Assert.That(YouTurnCreationService.TightestBendAt(line, 1, 2), Is.NaN);
        });
    }

    private static bool InsideTurnLine(bool clockwise, bool neck, Vec3 p)
    {
        var line = new PolygonOffsetService().CreateInwardOffset(Wedge(clockwise, neck), FromBoundary - 0.05)!;
        return GeometryMath.IsPointInPolygon(line.Select(q => new Vec3(q.Easting, q.Northing, 0)).ToList(), p);
    }

    private sealed class ListLogger : ILogger<YouTurnCreationService>
    {
        public readonly List<string> Lines = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception));
    }
}
