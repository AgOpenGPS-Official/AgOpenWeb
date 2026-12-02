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
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// A U-turn seated back from the end of its pass beside a side fence. A turn whose implement does
/// not clear a hard fence at the end of the pass is tried again further back by moving every turn
/// line in, the side fences' too: a pass nearer a side fence than the setback was then outside the
/// lines moved in, and no turn was built ("No U-turn fits inside the boundary at this end"), with
/// room for one further back (a tester's field, 28 Nov 2026). Such a try is now made along the pass,
/// the turn lines where they are and the turn area cut off at a line square to the pass
/// (<see cref="PassSeatWall"/>).
/// </summary>
[TestFixture, NonParallelizable] // ConfigurationStore is a singleton.
public class TurnSeatedBackBesideFenceTests
{
    // A 6 m implement behind the tractor, a 6 m radius, 1 m from boundary: the turn at the north fence
    // has the implement 3.2 m over the fence's margin and is seated back that far. The pass it lands on
    // is 4 m from the west fence, 3 m inside that fence's turn line, so with every line moved in 3.2 m
    // it was outside them: "No U-turn fits inside the boundary at this end". Along the pass the turn is
    // made, the implement's end the metre from the west fence.
    [Test]
    public void A_turn_onto_the_pass_beside_a_side_fence_is_made()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Vehicle.Wheelbase = 2.5;
        c.Tool.Width = 6;
        c.Tool.Overlap = 0;
        c.NumSections = 1;
        c.Tool.SetSectionWidth(0, 600);
        c.Guidance.UTurnRadius = 6;
        c.Guidance.UTurnDistanceFromBoundary = 1;
        var creation = new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, new PolygonOffsetService(), c);
        var fence = new List<Vec2> { new(-100, -10), new(100, -10), new(100, 290), new(-100, 290) };
        var field = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
                IsHard = true,
            },
        };
        var turnLine = new PolygonOffsetService().CreateInwardOffset(fence, 1.0)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        // Pass 0 of a line at x = -93 is x = -90; the turn goes left onto x = -96.
        var track = AgOpenWeb.Models.Track.Track.FromABLine("AB", new Vec3(-93, -10, 0), new Vec3(-93, 290, 0));
        var guidance = new GuidanceWorkingState { IsHeadingSameWay = true, HowManyPathsAway = 0 };
        var turn = new YouTurnWorkingState { IsTurnLeft = true, DistanceToHeadland = 189 };

        var r = creation.CreateTurnPath(new Position { Easting = -90, Northing = 100, Heading = 0 }, track,
            headingRadians: 0, abHeading: 0, field, turnLine, guidance, turn,
            uTurnSkipRows: 0, headlandCalculatedWidth: 20, headlandDistance: 189);

        Assert.That(r.Path, Is.Not.Null,
            $"no turn (blocked {r.ClearanceBlocked}, fallback {r.UsedFallback})");
        Assert.That(r.Path!.Min(p => p.Easting), Is.GreaterThan(-99.05), "the tractor leaves the west turn line");
        Assert.That(r.Path!.Max(p => p.Northing), Is.LessThan(289.05), "the tractor leaves the north turn line");
        // The implement's ends, 3 m either side of the path, keep the metre from the fences.
        var swept = ImplementSweptPath.Compute(r.Path!, RigGeometry.Geometry(c.Vehicle, c.Tool, c.ActualToolWidth));
        var clearance = TurnClearance.Evaluate(swept, fence, TurnClearance.KeepSide.Inside, 1.0);
        Assert.That(clearance.IsClear, Is.True, $"the implement is {clearance.MaxIntrusion:F2} m inside the fences' margin");
        var a = r.Path![^2];
        var b = r.Path![^1];
        Assert.That(b.Easting, Is.EqualTo(-96).Within(0.3), "the turn ends beside the next pass");
        Assert.That(Math.IEEERemainder(Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing) - Math.PI, 2 * Math.PI) * 180 / Math.PI,
            Is.EqualTo(0).Within(3), "the turn ends at the next pass's heading");
    }

    // The next pass half a metre nearer the west fence: its implement's end is half a metre inside the
    // fence's margin wherever the turn is made, so the second try along the pass is the last.
    [Test]
    public void A_fence_beside_the_pass_is_not_cleared_by_seating_the_turn_back()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Vehicle.Wheelbase = 2.5;
        c.Tool.Width = 6;
        c.Tool.Overlap = 0;
        c.NumSections = 1;
        c.Tool.SetSectionWidth(0, 600);
        c.Guidance.UTurnRadius = 6;
        c.Guidance.UTurnDistanceFromBoundary = 1;
        var log = new CountingLogger();
        var creation = new YouTurnCreationService(log, new PolygonOffsetService(), c);
        var fence = new List<Vec2> { new(-100, -10), new(100, -10), new(100, 290), new(-100, 290) };
        var field = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
                IsHard = true,
            },
        };
        var turnLine = new PolygonOffsetService().CreateInwardOffset(fence, 1.0)!
            .Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();
        var track = AgOpenWeb.Models.Track.Track.FromABLine("AB", new Vec3(-93.5, -10, 0), new Vec3(-93.5, 290, 0));
        var guidance = new GuidanceWorkingState { IsHeadingSameWay = true, HowManyPathsAway = 0 };
        var turn = new YouTurnWorkingState { IsTurnLeft = true, DistanceToHeadland = 189 };

        var r = creation.CreateTurnPath(new Position { Easting = -90.5, Northing = 100, Heading = 0 }, track,
            headingRadians: 0, abHeading: 0, field, turnLine, guidance, turn,
            uTurnSkipRows: 0, headlandCalculatedWidth: 20, headlandDistance: 189);

        Assert.That(r.Path, Is.Null);
        Assert.That(r.ClearanceBlocked, Is.True);
        Assert.That(log.Lines.Count(l => l.Contains("End of pass 0 ahead")), Is.LessThanOrEqualTo(5), "tries: " + string.Join(" | ", log.Lines.Where(l => l.Contains("ntrud") || l.Contains("along the pass"))));
    }

    private sealed class CountingLogger : Microsoft.Extensions.Logging.ILogger<YouTurnCreationService>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    [Test]
    public void The_wall_stands_the_setback_before_the_end_of_the_pass()
    {
        // A pass north along x = 4, a point every 2 m from y = -150; its end at point 124 (y = 98).
        var pass = Enumerable.Range(0, 130).Select(i => new Vec3(4, -150 + 2.0 * i, 0)).ToList();

        var wall = PassSeatWall.At(pass, endIndex: 124, step: 1, tractorIndex: 15, setback: 13.0, tractor: pass[15], minAhead: 2.0);
        Assert.That(wall, Is.Not.Null);
        Assert.That(wall!.Value.Easting, Is.EqualTo(4).Within(1e-9));
        Assert.That(wall.Value.Northing, Is.EqualTo(85).Within(1e-9));
        Assert.That((wall.Value.DirE, wall.Value.DirN), Is.EqualTo((0.0, 1.0)), "the way the tractor goes");

        // Driven the other way (the points run against the tractor), the end at point 1.
        var south = PassSeatWall.At(pass, endIndex: 1, step: -1, tractorIndex: 100, setback: 13.0, tractor: pass[100], minAhead: 2.0);
        Assert.That(south!.Value.Northing, Is.EqualTo(-135).Within(1e-9));
        Assert.That(south.Value.DirN, Is.EqualTo(-1.0));

        // At the tractor or behind it: no wall.
        Assert.That(PassSeatWall.At(pass, endIndex: 124, step: 1, tractorIndex: 120, setback: 13.0, tractor: pass[120], minAhead: 2.0), Is.Null);
    }

    // A curve drawn by taps has a point every 20 m: the stretch that starts at the tractor's point is
    // most of the way to the end. Judged by that point, a wall 13 m ahead of the tractor was "at the
    // tractor" and no turn was seated back there.
    [Test]
    public void On_the_stretch_from_the_tractor_s_point_the_wall_is_judged_by_where_the_tractor_is()
    {
        // A pass north along x = 4, a point every 20 m from y = -100; its end at point 6 (y = 20).
        var pass = Enumerable.Range(0, 9).Select(i => new Vec3(4, -100 + 20.0 * i, 0)).ToList();

        // The tractor at y = 2, nearest point 5 (y = 0); 5 m before the end is y = 15, 13 m ahead.
        var wall = PassSeatWall.At(pass, endIndex: 6, step: 1, tractorIndex: 5, setback: 5.0, tractor: new Vec3(4, 2, 0), minAhead: 2.0);
        Assert.That(wall, Is.Not.Null, "a wall 13 m ahead of the tractor");
        Assert.That(wall!.Value.Northing, Is.EqualTo(15).Within(1e-9));

        // 16.5 m before the end is y = 3.5: 1.5 m ahead of the tractor, where no turn can start 2 m ahead.
        Assert.That(PassSeatWall.At(pass, endIndex: 6, step: 1, tractorIndex: 5, setback: 16.5, tractor: new Vec3(4, 2, 0), minAhead: 2.0), Is.Null);
        // And one behind the tractor: the tractor at y = 8 (its nearest point still 5), the wall at y = 5.
        Assert.That(PassSeatWall.At(pass, endIndex: 6, step: 1, tractorIndex: 5, setback: 15.0, tractor: new Vec3(4, 8, 0), minAhead: 2.0), Is.Null);
        // Behind the tractor's point: none, as before.
        Assert.That(PassSeatWall.At(pass, endIndex: 6, step: 1, tractorIndex: 5, setback: 25.0, tractor: new Vec3(4, -8, 0), minAhead: 2.0), Is.Null);

        // Driven the other way: the end at point 2 (y = -60), the tractor at y = -42, nearest point 3.
        var south = PassSeatWall.At(pass, endIndex: 2, step: -1, tractorIndex: 3, setback: 5.0, tractor: new Vec3(4, -42, Math.PI), minAhead: 2.0);
        Assert.That(south, Is.Not.Null);
        Assert.That(south!.Value.Northing, Is.EqualTo(-55).Within(1e-9));
    }

    [Test]
    public void The_turn_area_is_cut_off_at_the_wall_and_keeps_its_sides()
    {
        // The turn line of a field 30 m wide, and a wall across the pass x = 4 at y = 60.
        var turnLine = new List<Vec2> { new(-12, -148), new(14, -148), new(14, 98), new(-12, 98) };
        var wall = new PassSeatWall.Wall(4, 60, 0, 1);

        var cut = PassSeatWall.Cut(turnLine, wall);

        Assert.That(cut, Is.Not.Null);
        Assert.That(cut!.Max(p => p.Northing), Is.EqualTo(60).Within(0.002), "nothing past the wall");
        Assert.That(cut.Min(p => p.Northing), Is.EqualTo(-148).Within(0.002));
        Assert.That(cut.Min(p => p.Easting), Is.EqualTo(-12).Within(0.002), "the sides are where they were");
        Assert.That(cut.Max(p => p.Easting), Is.EqualTo(14).Within(0.002));

        // The ring's points on the wall head along it.
        var ring = new PolygonOffsetService().CalculatePointHeadings(cut);
        PassSeatWall.HeadingsAlongWall(ring, wall);
        var onWall = Enumerable.Range(0, ring.Count)
            .Where(i => Math.Abs(ring[i].Northing - 60) < 0.01 && Math.Abs(ring[(i + 1) % ring.Count].Northing - 60) < 0.01)
            .Select(i => ring[i]).ToList();
        Assert.That(onWall, Is.Not.Empty);
        foreach (var p in onWall)
            Assert.That(Math.Abs(Math.Sin(p.Heading)), Is.EqualTo(1).Within(1e-6), "east or west, along the wall");

        // A pass outside the turn line just before the wall has no piece.
        Assert.That(PassSeatWall.Cut(turnLine, new PassSeatWall.Wall(20, 60, 0, 1)), Is.Null);
    }
}
