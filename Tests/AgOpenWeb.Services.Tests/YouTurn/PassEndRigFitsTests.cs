// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.YouTurn;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// A stretch of a pass outside the turn line is driven through when it stays inside the fence
/// (<see cref="PassEnds.Find"/>). Beside a hard fence that is asked of the whole rig, not of the
/// pass's line (<see cref="PassEnds.RigFits"/>).
/// <para>
/// On a tester's field (a 3 m no-till drill, 27 Nov 2026) a pass runs 0.7 m from the tip of a bay
/// of the hard fence, 60 m from one end of the pass and 500 m from the other. The line is inside
/// the fence, so the pass was driven through, with the drill's end 0.8 m over the fence at the tip.
/// The fence here is that tip: a bay from the east side whose tip is 0.7 m from the pass.
/// </para>
/// </summary>
[TestFixture, NonParallelizable] // ConfigurationStore is a singleton.
public class PassEndRigFitsTests
{
    private const double FromBoundary = 2.8;  // the turn line: the fence moved in by this much
    private static readonly RigReach Drill = new(1.5, 1.5); // a 3 m drill on its own line

    // A field from x -60 to 40 and y -100 to 100, with a bay from the east side to (tipX, tipY).
    private static BoundaryPolygon Fence(double tipX, bool hard = true, double tipY = 0, double baseHalf = 12) => new()
    {
        Points = new List<BoundaryPoint>
        {
            new(-60, -100, 0), new(40, -100, 0), new(40, tipY - baseHalf, 0), new(tipX, tipY, 0),
            new(40, tipY + baseHalf, 0), new(40, 100, 0), new(-60, 100, 0),
        },
        IsHard = hard,
    };

    // The pass along x = 0, a point every 2 m, run on past both ends of the field.
    private static readonly List<Vec3> Pass = Enumerable.Range(0, 111).Select(k => new Vec3(0, -110 + 2.0 * k, 0)).ToList();

    private static double Clearance(BoundaryPolygon fence, Vec3 p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < fence.Points.Count; i++)
        {
            var a = fence.Points[i];
            var b = fence.Points[(i + 1) % fence.Points.Count];
            double de = b.Easting - a.Easting, dn = b.Northing - a.Northing;
            double t = Math.Clamp(((p.Easting - a.Easting) * de + (p.Northing - a.Northing) * dn) / (de * de + dn * dn), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(p.Easting - a.Easting - t * de, 2) + Math.Pow(p.Northing - a.Northing - t * dn, 2)));
        }
        return best;
    }

    // The end of the pass ahead of y = -60, going north.
    private static PassEnd? EndAhead(BoundaryPolygon fence, RigReach rig)
    {
        int from = PassEnds.NearestIndex(Pass, 0, -60);
        return PassEnds.Find(Pass, from, forward: true,
            p => fence.IsPointInside(p.Easting, p.Northing) && Clearance(fence, p) >= FromBoundary,
            turnLine: null,
            p => fence.IsPointInside(p.Easting, p.Northing),
            debug: null,
            PassEnds.RigFits(fence, rig));
    }

    [Test]
    public void Beside_a_hard_fence_the_pass_ends_before_a_tip_the_rig_does_not_fit_past()
    {
        var end = EndAhead(Fence(tipX: 0.7), Drill);
        Assert.That(end, Is.Not.Null);
        // The tip is 2.8 m from the pass's point at y -2.7: the first point outside the turn line is y -2.
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.EqualTo(-2).Within(1e-9),
            "the pass ends at the turn line before the tip, not at the north end of the field");
        Assert.That(Pass[end.Value.InsideIndex].Northing, Is.EqualTo(-4).Within(1e-9));
    }

    [Test]
    public void Beside_a_soft_fence_the_same_pass_is_driven_through()
    {
        var soft = Fence(tipX: 0.7, hard: false);
        Assert.That(PassEnds.RigFits(soft, Drill), Is.Null, "an implement may hang over a soft fence: no test of the rig");
        var end = EndAhead(soft, Drill);
        Assert.That(end, Is.Not.Null);
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.EqualTo(98).Within(1e-9), "the north end of the field, as before");
    }

    [Test]
    public void A_tip_that_leaves_the_rig_room_is_driven_through()
    {
        // 1.8 m from the pass: the drill's end is 0.3 m inside the fence there, and the wheels
        // (0.95 m from the pass) are inside too.
        var end = EndAhead(Fence(tipX: 1.8), Drill);
        Assert.That(end, Is.Not.Null);
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.EqualTo(98).Within(1e-9), "the north end of the field");
    }

    [Test]
    public void A_wider_implement_ends_the_pass_at_the_tip_a_narrower_one_passes()
    {
        // The same tip, 1.8 m from the pass, and a 6 m implement (half of it: 3 m).
        var end = EndAhead(Fence(tipX: 1.8), new RigReach(3.0, 3.0));
        Assert.That(end, Is.Not.Null);
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.LessThan(0), "before the tip");
    }

    [Test]
    public void A_thin_spike_between_two_points_of_the_pass_is_found()
    {
        // A spike 0.2 m wide at its base whose tip, 0.5 m from the pass, lies between the pass's
        // points at y 0 and y 2: no bar across the pass at a point touches it, the band's edge does.
        var fence = Fence(tipX: 0.5, tipY: 1.0, baseHalf: 0.1);
        var fits = PassEnds.RigFits(fence, Drill);
        Assert.That(fits, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(fits!(new Vec3(0, 0, 0), new Vec3(0, 2, 0)), Is.False, "the spike is in the rig's way between the two points");
            Assert.That(fits(new Vec3(0, -4, 0), new Vec3(0, -2, 0)), Is.True, "before it the rig fits");
            Assert.That(fits(new Vec3(0, 4, 0), new Vec3(0, 6, 0)), Is.True, "and after it");
        });
        var end = EndAhead(fence, Drill);
        Assert.That(end, Is.Not.Null);
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.LessThan(1), "the pass ends before the spike");
    }

    [Test]
    public void The_next_pass_of_a_turn_is_asked_the_same()
    {
        var fence = Fence(tipX: 0.7);
        Func<Vec3, bool> insideTurnLine = p => fence.IsPointInside(p.Easting, p.Northing) && Clearance(fence, p) >= FromBoundary;
        Func<Vec3, bool> insideFence = p => fence.IsPointInside(p.Easting, p.Northing);
        int first = Pass.FindIndex(p => p.Northing > -60 && !insideTurnLine(p));
        Assert.Multiple(() =>
        {
            Assert.That(PassEnds.IsDrivenThrough(Pass, first, 1, insideTurnLine, insideFence, out int on), Is.True,
                "by its line alone the stretch is driven through");
            Assert.That(Pass[on].Northing, Is.GreaterThan(0), "back inside the turn line past the tip");
            Assert.That(PassEnds.IsDrivenThrough(Pass, first, 1, insideTurnLine, insideFence, out int stays, PassEnds.RigFits(fence, Drill)), Is.False,
                "with the rig it is the end of the pass");
            Assert.That(stays, Is.EqualTo(first));
        });
    }

    [Test]
    public void No_fence_no_width_no_test()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PassEnds.RigFits(null, Drill), Is.Null);
            Assert.That(PassEnds.RigFits(Fence(tipX: 0.7), new RigReach(0, 0)), Is.Null);
            Assert.That(PassEnds.RigFits(Fence(tipX: 0.7), new RigReach(double.NaN, 1.5)), Is.Null);
            Assert.That(PassEnds.RigFits(Fence(tipX: 0.7), new RigReach(1.5, -1)), Is.Null);
            Assert.That(PassEnds.RigFits(new BoundaryPolygon { IsHard = true }, Drill), Is.Null, "a fence with no outline");
        });
    }

    // How far the rig reaches either side of the line walked, the way it is driven: on the
    // implement's own line (the state machine) and on the tractor's (the turn builder). The offset
    // is + to the right of the tractor; the track is 1.9 m unless given.
    [TestCase(3.0, 0.0, 1.9, true, 1.5, 1.5)]      // the drill: the same either way
    [TestCase(3.0, 0.0, 1.9, false, 1.5, 1.5)]
    [TestCase(8.0, 0.0, 1.9, true, 4.0, 4.0)]      // a boom
    [TestCase(1.0, 0.0, 2.0, true, 1.0, 1.0)]      // narrower than the tractor: its wheels
    // A 6 m implement offset 3 m to the right: on its own line, the tractor's far wheels are
    // 3.95 m to the left and the implement's end 3 m to the right; on the tractor's line, the
    // implement's end 6 m to the right and the wheels 0.95 m to the left.
    [TestCase(6.0, 3.0, 1.9, true, 3.95, 3.0)]
    [TestCase(6.0, 3.0, 1.9, false, 0.95, 6.0)]
    [TestCase(6.0, -3.0, 1.9, true, 3.0, 3.95)]    // offset to the left: the other way round
    [TestCase(6.0, -3.0, 1.9, false, 6.0, 0.95)]
    [TestCase(3.0, 1.5, 1.9, true, 2.45, 1.5)]     // the 3 m implement offset 1.5 m of the tests below
    [TestCase(3.0, 1.5, 1.9, false, 0.95, 3.0)]
    // Narrow and shifted a metre: on the tool's own line the wheels reach 1.95 m to the left and
    // the implement's end 0.75 m to the right.
    [TestCase(1.5, 1.0, 1.9, true, 1.95, 0.75)]
    [TestCase(1.5, 1.0, 1.9, false, 0.95, 1.75)]
    [TestCase(3.0, 0.0, double.NaN, true, 1.5, 1.5)]   // a measure that is no number counts as 0
    [TestCase(3.0, double.NaN, 1.9, false, 1.5, 1.5)]
    [TestCase(0.5, 0.0, -1.9, true, 0.25, 0.25)]       // a track below 0 counts for nothing
    public void How_far_the_rig_reaches_either_side_of_the_line(double toolWidth, double toolOffset, double trackWidth,
        bool onToolLine, double left, double right)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, (int)Math.Round(toolWidth * 100));
        config.Tool.Width = toolWidth;
        config.Tool.Offset = toolOffset;
        config.Vehicle.TrackWidth = trackWidth;
        var reach = PassEnds.RigSides(config, onToolLine);
        Assert.Multiple(() =>
        {
            Assert.That(reach.Left, Is.EqualTo(left).Within(1e-9), "left");
            Assert.That(reach.Right, Is.EqualTo(right).Within(1e-9), "right");
            Assert.That(reach.Mirrored, Is.EqualTo(new RigReach(right, left)), "walked the other way");
        });
    }

    // A 3 m implement offset 1.5 m, on its own line beside the same bay of a hard fence from the
    // east (the right, going north), its tip 2 m from the pass, inside the turn line. With the
    // implement offset to the right, the tractor runs 1.5 m to the left of its line: nothing
    // reaches past 1.5 m on the right, and the pass is driven past the tip. With one band of 3 m
    // either side (the offset plus half the implement) it ended there, and the turn was made
    // early, as in J19.
    [Test]
    public void An_offset_implement_is_driven_past_a_tip_on_the_side_away_from_the_tractor()
    {
        var rig = new RigReach(Left: 2.45, Right: 1.5);
        var end = EndAhead(Fence(tipX: 2.0), rig);
        Assert.That(end, Is.Not.Null);
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.EqualTo(98).Within(1e-9), "the north end of the field");

        var oneBand = EndAhead(Fence(tipX: 2.0), new RigReach(3.0, 3.0));
        Assert.That(Pass[oneBand!.Value.OutsideIndex].Northing, Is.EqualTo(0).Within(1e-9), "one band either side ended it at the tip");
    }

    // The same implement offset 1.5 m to the left: the tractor runs 1.5 m to the right of the
    // implement's line, its wheels 2.45 m out, across the tip: the pass ends before it.
    [Test]
    public void An_offset_implement_ends_the_pass_at_a_tip_on_the_tractor_s_side()
    {
        var end = EndAhead(Fence(tipX: 2.0), new RigReach(Left: 1.5, Right: 2.45));
        Assert.That(end, Is.Not.Null);
        // The first point outside the turn line is at the tip: the turn is made before it.
        Assert.That(Pass[end!.Value.OutsideIndex].Northing, Is.EqualTo(0).Within(1e-9), "at the tip");
    }

    // The next pass of a turn is the tractor's line, walked from abreast of the tractor towards this
    // end, against the way it will be driven: the same rig, mirrored, is tested on the other side
    // of the walk.
    [Test]
    public void Walked_the_other_way_the_sides_change_places()
    {
        var fence = Fence(tipX: 2.0);
        Func<Vec3, bool> insideTurnLine = p => fence.IsPointInside(p.Easting, p.Northing) && Clearance(fence, p) >= FromBoundary;
        Func<Vec3, bool> insideFence = p => fence.IsPointInside(p.Easting, p.Northing);
        int first = Pass.FindIndex(p => p.Northing > -60 && !insideTurnLine(p));
        // Driven south on the tractor's line, a 3 m implement offset 1.5 m to its right (the west):
        // 0.95 m to the left (the east, the wheels) and 3 m to the right.
        var drivenSouth = new RigReach(Left: 0.95, Right: 3.0);
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.GreaterThan(0), "the pass leaves the turn line at the tip");
            Assert.That(PassEnds.IsDrivenThrough(Pass, first, 1, insideTurnLine, insideFence, out _,
                PassEnds.RigFits(fence, drivenSouth.Mirrored)), Is.True, "only the wheels are on the tip's side, 0.95 m out");
            Assert.That(PassEnds.IsDrivenThrough(Pass, first, 1, insideTurnLine, insideFence, out _,
                PassEnds.RigFits(fence, drivenSouth)), Is.False, "tested on the wrong side, the implement would be across the tip");
        });
    }
}
