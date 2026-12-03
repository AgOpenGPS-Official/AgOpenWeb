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
