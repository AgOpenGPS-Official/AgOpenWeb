// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 1.3 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the pass table, on fields whose answers anyone
/// can work out, and on the corpus against the fence itself.</summary>
[TestFixture]
public class PassTableTests
{
    // A field 100 m wide and 200 m long, the track up its west fence: pass k runs north at 6k + 3 m
    // (a 6 m tool) and s is the northing.
    private static readonly List<Vec2> Rectangle = new() { new(0, 0), new(100, 0), new(100, 200), new(0, 200) };

    private static List<Vec2> Square(double e, double n, double size) =>
        new() { new(e, n), new(e + size, n), new(e + size, n + size), new(e, n + size) };

    private static PassTable Table(IReadOnlyList<Vec2> fence, bool hard = false, double width = 6, double side = 0,
        IReadOnlyList<Vec3>? track = null, bool closed = false, bool pivot = false, bool onLine = false, params IReadOnlyList<Vec2>[] obstacles)
    {
        var inputs = new PlannerInputs(
            new PlannerField(fence, hard, obstacles),
            new PlannerTrack(track ?? new List<Vec3> { new(0, 0, 0), new(0, 100, 0) }, closed, onLine, 0, pivot),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, width, side, -1, 0, 0, 0), width),
            new TurnSettings(6, 6, TurnSettings.DefaultMaxTurnLength));
        return PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
    }

    [Test]
    public void In_a_rectangle_every_pass_runs_from_turn_line_to_turn_line()
    {
        var table = Table(Rectangle);
        // Pass 0 is 3 m from the west fence and pass 16 a metre from the east one: nearer than the U-turn distance all the way.
        Assert.That(table.PassRange, Is.EqualTo((1, 15)));
        Assert.That(table.Stretches(0), Is.Empty);
        Assert.That(table.Stretches(99), Is.Empty);
        for (int k = 1; k <= 15; k++)
        {
            var st = table.Stretches(k).Single();
            Assert.That(st.Id, Is.EqualTo(new StretchId(k, 0)));
            Assert.That(st.From, Is.EqualTo(6).Within(0.05), $"pass {k}");
            Assert.That(st.To, Is.EqualTo(194).Within(0.05), $"pass {k}");
            Assert.That(st.Low, Is.EqualTo(new StretchEnd(EndCause.Fence, true)));
            Assert.That(st.High, Is.EqualTo(new StretchEnd(EndCause.Fence, true)));
        }
        var with = table.PointOn(2, 50, Along.WithTrack);
        Assert.That((with.Easting, with.Northing, with.Heading), Is.EqualTo((15.0, 50.0, 0.0)).Within(1e-9));
        var against = table.PointOn(2, 50, Along.AgainstTrack);
        Assert.That((against.Easting, against.Northing, against.Heading), Is.EqualTo((15.0, 50.0, Math.PI)).Within(1e-9));
    }

    [Test]
    public void Where_the_tractor_is_on_a_pass_and_where_the_pass_ends_ahead()
    {
        var table = Table(Rectangle);
        var on = table.Locate(new Vec2(9.4, 50), 1, Along.WithTrack);
        Assert.That(on.Kind, Is.EqualTo(PlaceKind.OnStretch));
        Assert.That(on.Stretch, Is.EqualTo(new StretchId(1, 0)));
        Assert.That(on.S, Is.EqualTo(50).Within(1e-9));
        Assert.That(on.ToEnd, Is.EqualTo(144).Within(0.05));
        Assert.That(on.EndAhead, Is.EqualTo(EndCause.Fence));
        Assert.That(table.Locate(new Vec2(9, 50), 1, Along.AgainstTrack).ToEnd, Is.EqualTo(44).Within(0.05));

        // Driving in from the fence: the stretch is ahead. The other way it is behind.
        var before = table.Locate(new Vec2(9, 2), 1, Along.WithTrack);
        Assert.That(before.Kind, Is.EqualTo(PlaceKind.BeforeStretch));
        Assert.That(before.ToStretch, Is.EqualTo(4).Within(0.05));
        Assert.That(before.ToEnd, Is.EqualTo(192).Within(0.05));
        Assert.That(table.Locate(new Vec2(9, 2), 1, Along.AgainstTrack).Kind, Is.EqualTo(PlaceKind.PastLastStretch));
        Assert.That(table.Locate(new Vec2(3, 50), 0, Along.WithTrack).Kind, Is.EqualTo(PlaceKind.NoStretch));
        Assert.That(table.Locate(new Vec2(3, 50), 99, Along.WithTrack).Kind, Is.EqualTo(PlaceKind.NoStretch));
    }

    // The east fence comes in 4 m between 90 and 110 m north: pass 15 (at 93 m) is 3 m from it there.
    private static readonly List<Vec2> Notched = new()
        { new(0, 0), new(100, 0), new(100, 90), new(96, 90), new(96, 110), new(100, 110), new(100, 200), new(0, 200) };

    [Test]
    public void A_pass_nearer_the_fence_than_the_Uturn_distance_and_back_is_driven_through()
    {
        var st = Table(Notched).Stretches(15).Single();
        Assert.That((st.From, st.To), Is.EqualTo((6.0, 194.0)).Within(0.05));
    }

    [Test]
    public void Beside_a_hard_fence_it_is_not_driven_where_the_implement_does_not_fit()
    {
        // The 6 m implement on pass 15 reaches to 96 m: onto the fence in the notch.
        var cut = Table(Notched, hard: true).Stretches(15);
        Assert.That(cut, Has.Count.EqualTo(2));
        Assert.That(cut[0].To, Is.LessThan(90));
        Assert.That(cut[1].From, Is.GreaterThan(110));
        Assert.That(cut[0].High.Cause, Is.EqualTo(EndCause.Fence));
        Assert.That(cut[1].Id, Is.EqualTo(new StretchId(15, 1)));
        // Pass 14 reaches to 90 m, 6 m short of it: whole.
        Assert.That(Table(Notched, hard: true).Stretches(14), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_short_run_at_the_outer_end_is_left_off_the_stretch()
    {
        // The notch between 170 and 180 m: beyond it pass 15 is inside the turn line for 9 m only.
        var fence = new List<Vec2> { new(0, 0), new(100, 0), new(100, 170), new(96, 170), new(96, 180), new(100, 180), new(100, 200), new(0, 200) };
        var table = Table(fence);
        var st = table.Stretches(15).Single();
        // It ends where the notch's corner, 3 m to the side, comes within 6 m: 5.2 m before it.
        Assert.That(st.To, Is.EqualTo(170 - Math.Sqrt(36 - 9)).Within(0.1));
        Assert.That(st.High, Is.EqualTo(new StretchEnd(EndCause.Fence, true)));
        Assert.That(table.Locate(new Vec2(93, 190), 15, Along.WithTrack).Kind, Is.EqualTo(PlaceKind.PastLastStretch));
        var back = table.Locate(new Vec2(93, 190), 15, Along.AgainstTrack);
        Assert.That(back.Kind, Is.EqualTo(PlaceKind.BeforeStretch));
        Assert.That(back.ToStretch, Is.EqualTo(190 - st.To).Within(1e-6));
    }

    [Test]
    public void A_stretch_too_short_to_land_on_says_so()
    {
        // A field 30 m long: 18 m between the turn lines.
        var st = Table(new List<Vec2> { new(0, 0), new(100, 0), new(100, 30), new(0, 30) }).Stretches(5).Single();
        Assert.That(st.Low.CanLand, Is.False);
        Assert.That(st.Low.WhyNot!.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
        Assert.That(st.Low.WhyNot.Have, Is.EqualTo(18).Within(0.05));
        Assert.That(st.Low.WhyNot.Needed, Is.EqualTo(20));
    }

    [Test]
    public void An_obstacle_cuts_a_pass_where_the_tractor_comes_within_the_Uturn_distance()
    {
        var pond = Square(40, 90, 20);   // 40..60 m east, 90..110 m north
        var table = Table(Rectangle, obstacles: pond);
        // Pass 8 (51 m) runs into it.
        var through = table.Stretches(8);
        Assert.That(through, Has.Count.EqualTo(2));
        Assert.That((through[0].From, through[0].To), Is.EqualTo((6.0, 84.0)).Within(0.3));
        Assert.That((through[1].From, through[1].To), Is.EqualTo((116.0, 194.0)).Within(0.3));
        Assert.That(through[0].Low.Cause, Is.EqualTo(EndCause.Fence));
        Assert.That(through[0].High, Is.EqualTo(new StretchEnd(EndCause.Obstacle, true)));
        Assert.That(through[1].Low, Is.EqualTo(new StretchEnd(EndCause.Obstacle, true)));
        // Pass 6 (39 m) passes a metre beside it: cut too, from where its corner is 6 m off.
        Assert.That(table.Stretches(6)[0].To, Is.EqualTo(90 - Math.Sqrt(36 - 1)).Within(0.3));
        // Pass 5 (33 m) is 7 m from it: whole.
        Assert.That(table.Stretches(5), Has.Count.EqualTo(1));
        // Between the two stretches the tractor is on none, with one ahead whichever way it goes.
        var beside = table.Locate(new Vec2(51, 100), 8, Along.WithTrack);
        Assert.That((beside.Kind, beside.Stretch), Is.EqualTo((PlaceKind.BeforeStretch, (StretchId?)new StretchId(8, 1))));
        Assert.That(table.Locate(new Vec2(51, 100), 8, Along.AgainstTrack).Stretch, Is.EqualTo(new StretchId(8, 0)));
    }

    [Test]
    public void An_obstacle_cuts_a_pass_where_the_implement_would_be_on_it()
    {
        // A 21 m implement: pass 1 runs at 31.5 m, the tractor 8.5 m from the pond and the implement over it.
        var cut = Table(Rectangle, width: 21, obstacles: Square(40, 90, 20)).Stretches(1);
        Assert.That(cut, Has.Count.EqualTo(2));
        // The implement is a metre behind the tractor: coming back it reaches the pond a metre sooner.
        Assert.That(cut[0].To, Is.EqualTo(89).Within(0.5));
        Assert.That(cut[1].From, Is.EqualTo(111).Within(0.5));
        Assert.That(cut[0].High.Cause, Is.EqualTo(EndCause.Obstacle));
        // A 12 m one on pass 2 (30 m) ends 4 m short of it: whole.
        Assert.That(Table(Rectangle, width: 12, obstacles: Square(40, 90, 20)).Stretches(2), Has.Count.EqualTo(1));
    }

    [Test]
    public void With_a_tool_to_one_side_the_tractor_steers_beside_the_pass()
    {
        // The tool 2 m to the right: going with the track the tractor is 2 m left of the pass, coming back 2 m right.
        var table = Table(Rectangle, side: 2);
        Assert.That(table.PointOn(2, 50, Along.WithTrack).Easting, Is.EqualTo(13).Within(1e-9));
        Assert.That(table.PointOn(2, 50, Along.AgainstTrack).Easting, Is.EqualTo(17).Within(1e-9));
        // Pass 1 (9 m): the tractor at 7 m or 11 m, both 6 m inside the fence. With the tool 4 m to the side it is
        // at 5 m one way, within the U-turn distance of the fence: the pass is worked the other way only.
        Assert.That(table.Stretches(1), Has.Count.EqualTo(1));
        Assert.That(table.Stretches(1)[0].Only, Is.Null);
        var edge = Table(Rectangle, side: 4).Stretches(1);
        Assert.That(edge, Has.Count.EqualTo(1));
        Assert.That(edge[0].Only, Is.EqualTo(Along.AgainstTrack));
        Assert.That(edge[0].Allows(Along.WithTrack), Is.False);
    }

    // ── Curves, rings and pivots ────────────────────────────────────────────────────────────────

    private static List<Vec3> Arc(double ce, double cn, double radius, double fromDeg, double toDeg, double stepDeg = 2)
    {
        var pts = new List<Vec3>();
        for (double a = fromDeg; a <= toDeg + 1e-9; a += stepDeg)
            pts.Add(new Vec3(ce + radius * Math.Sin(a * Math.PI / 180), cn + radius * Math.Cos(a * Math.PI / 180), 0));
        return pts;
    }

    private static readonly List<Vec2> Big = new() { new(0, 0), new(200, 0), new(200, 200), new(0, 200) };

    [Test]
    public void A_curve_that_ends_in_the_field_is_run_on_to_the_fence()
    {
        // A gentle bend from 60 m to 140 m north up the middle of the field: its passes go on to both turn lines.
        var bend = Arc(-400, 100, 500, 85, 95, 0.5);   // a 500 m radius, passing through (100, 100) heading south
        var table = Table(Big, track: bend, onLine: true);
        var st = table.Stretches(0).Single();
        Assert.That(st.Low.Cause, Is.EqualTo(EndCause.Fence));
        Assert.That(st.High.Cause, Is.EqualTo(EndCause.Fence));
        Assert.That(st.Length, Is.EqualTo(188).Within(1.5));
        var a = table.PointOn(0, st.From, Along.WithTrack); var b = table.PointOn(0, st.To, Along.WithTrack);
        Assert.That((a.Northing, b.Northing), Is.EqualTo((194.0, 6.0)).Within(0.3));
    }

    [Test]
    public void A_curve_whose_ends_face_each_other_ends_where_its_line_ends()
    {
        // Round the field the long way, 60 m from its middle, with an opening of 40 degrees between A and B.
        var table = Table(Big, track: Arc(100, 100, 60, 20, 340), onLine: true);
        var st = table.Stretches(0).Single();
        Assert.That(st.Low.Cause, Is.EqualTo(EndCause.LineEnd));
        Assert.That(st.High.Cause, Is.EqualTo(EndCause.LineEnd));
        Assert.That(st.Length, Is.EqualTo(2 * Math.PI * 60 * 320 / 360).Within(1.0));
    }

    [Test]
    public void A_ring_that_lies_in_the_field_all_the_way_round_has_no_end()
    {
        var table = Table(Big, track: Arc(100, 100, 60, 0, 358), closed: true, onLine: true);
        var ring = table.Stretches(0).Single();
        Assert.That(ring.Low.Cause, Is.EqualTo(EndCause.NoEnd));
        Assert.That(ring.Length, Is.EqualTo(2 * Math.PI * 60).Within(1.0));
        var place = table.Locate(new Vec2(160, 100), 0, Along.WithTrack);
        Assert.That(place.Kind, Is.EqualTo(PlaceKind.OnStretch));
        Assert.That(place.ToEnd, Is.EqualTo(double.PositiveInfinity));
        // Any distance along is a place on it, however many times round.
        var once = table.PointOn(0, 10, Along.WithTrack); var twice = table.PointOn(0, 10 + ring.Length, Along.WithTrack);
        Assert.That((twice.Easting, twice.Northing), Is.EqualTo((once.Easting, once.Northing)).Within(1e-6));
    }

    [Test]
    public void A_ring_the_fence_cuts_is_a_pass_with_two_ends()
    {
        // The same ring in a field that ends 55 m north of the ring's middle: its top is outside.
        var field = new List<Vec2> { new(0, 0), new(200, 0), new(200, 155), new(0, 155) };
        var table = Table(field, track: Arc(100, 100, 60, 0, 358), closed: true, onLine: true);
        var st = table.Stretches(0).Single();
        Assert.That(st.Low.Cause, Is.EqualTo(EndCause.Fence));
        Assert.That(st.High.Cause, Is.EqualTo(EndCause.Fence));
        // It is inside the turn line below 149 m north: all but the arc of 2·acos(49/60) at the top.
        Assert.That(st.Length, Is.EqualTo(60 * (2 * Math.PI - 2 * Math.Acos(49.0 / 60))).Within(1.0));
        foreach (double s in new[] { st.From, st.To })
            Assert.That(table.PointOn(0, s, Along.WithTrack).Northing, Is.EqualTo(149).Within(0.3));
        // At the bottom of the ring, going either way, the end ahead is half the stretch away.
        var bottom = table.Locate(new Vec2(100, 40), 0, Along.WithTrack);
        Assert.That(bottom.Kind, Is.EqualTo(PlaceKind.OnStretch));
        Assert.That(bottom.ToEnd, Is.EqualTo(st.Length / 2).Within(1.5));
        // Outside at the top, the stretch is ahead whichever way round.
        Assert.That(table.Locate(new Vec2(100, 160), 0, Along.WithTrack).Kind, Is.EqualTo(PlaceKind.BeforeStretch));
        Assert.That(table.Locate(new Vec2(100, 160), 0, Along.AgainstTrack).Kind, Is.EqualTo(PlaceKind.BeforeStretch));
    }

    [Test]
    public void A_pivots_passes_are_its_circles()
    {
        var table = Table(Big, track: Arc(100, 100, 60, 0, 358), closed: true, pivot: true);
        // Pass k is the circle 6k + 3 m inside the one driven: no end, and shorter the further in.
        foreach (int k in new[] { 0, 3, 8 })
        {
            var ring = table.Stretches(k).Single();
            Assert.That(ring.Low.Cause, Is.EqualTo(EndCause.NoEnd), $"pass {k}");
            Assert.That(ring.Length, Is.EqualTo(2 * Math.PI * (60 - 6 * k - 3)).Within(1.0), $"pass {k}");
        }
        // Outward, the circle 99 m from the middle comes within a metre of the field's sides and is driven through
        // there; the next, at 105 m, leaves the field four times: a pass in each corner, with two ends.
        Assert.That(table.Stretches(-7).Single().Low.Cause, Is.EqualTo(EndCause.NoEnd));
        Assert.That(table.Stretches(-8), Has.Count.EqualTo(4));
        Assert.That(table.Stretches(-8).All(s => s.Low.Cause == EndCause.Fence && s.High.Cause == EndCause.Fence));
        // Past the middle there is no pass.
        Assert.That(table.Stretches(10), Is.Empty);
    }

    // ── A trailed tool in a bend ────────────────────────────────────────────────────────────────

    // A drill trailed 4.15 m behind its pin, its rear corners 6.3 m behind the axle.
    private static PlannerRig Drill(double width) => new(new ToolGeometry(ToolMount.Trailing, width, 0, -1.7, 4.15, -1.6, 0, 0.45), width);

    /// <summary>The track: 60 m north, a quarter turn to the right at <paramref name="radius"/>, 60 m east, a point every half metre.</summary>
    private static List<Vec3> QuarterTurn(double radius)
    {
        var line = new List<Vec3>();
        for (double s = 0; s < 60; s += 0.5) line.Add(new Vec3(0, s, 0));
        for (double a = 0; a < Math.PI / 2; a += 0.5 / radius) line.Add(new Vec3(radius * (1 - Math.Cos(a)), 60 + radius * Math.Sin(a), a));
        for (double s = 0; s <= 60; s += 0.5) line.Add(new Vec3(radius + s, 60 + radius, Math.PI / 2));
        return line;
    }

    /// <summary>The field round it: its fence <paramref name="gap"/> metres outside the track all along.</summary>
    private static List<Vec2> RoundTheTurn(double radius, double gap)
    {
        var fence = new List<Vec2> { new(120, -10), new(-gap, -10), new(-gap, 60) };
        for (double a = 0.05; a < Math.PI / 2; a += 0.05) fence.Add(new Vec2(radius - (radius + gap) * Math.Cos(a), 60 + (radius + gap) * Math.Sin(a)));
        fence.Add(new Vec2(radius, 60 + radius + gap)); fence.Add(new Vec2(120, 60 + radius + gap));
        return fence;
    }

    private static PlannerInputs OnTheQuarterTurn(double radius, double gap, double width, params IReadOnlyList<Vec2>[] obstacles) => new(
        new PlannerField(RoundTheTurn(radius, gap), true, obstacles), new PlannerTrack(QuarterTurn(radius), false, true, 0, false),
        Drill(width), new TurnSettings(8, 2, TurnSettings.DefaultMaxTurnLength));

    /// <summary>The least room any corner of the implement has, driven along a stretch: to the fence, and to the obstacles.
    /// It comes to the stretch along the pass, from far enough back to be where the pass puts it.</summary>
    private static (double Fence, double Obstacle) RoomDriven(TurnJudge judge, RigFit rig, PassTable table, Stretch st, Along way, double every = 0.25)
    {
        double from = way == Along.WithTrack ? st.From : st.To, fence = double.MaxValue, obstacle = double.MaxValue;
        bool obstacles = table.Inputs.Field.Obstacles.Count > 0;
        var tool = rig.Start(table.PointOn(st.Id.Pass, from - (int)way * RunUp, way));
        for (double d = -RunUp + every; d <= st.Length; d += every)
        {
            var pose = table.PointOn(st.Id.Pass, from + (int)way * d, way);
            tool = rig.Step(tool, pose);
            if (d < 0 || table.Area.Clearance(pose.Easting, pose.Northing) > rig.Reach + 1) continue;   // nothing within its reach
            var f = rig.Footprint(pose, tool);
            foreach (var c in new[] { f.FrontLeft, f.FrontRight, f.RearLeft, f.RearRight })
            {
                fence = Math.Min(fence, judge.FenceDistance(c.Easting, c.Northing));
                if (obstacles) obstacle = Math.Min(obstacle, judge.ObstacleDistance(c.Easting, c.Northing));
            }
        }
        return (fence, obstacle);
    }

    private const double RunUp = 25;

    /// <summary>Found sowing on 27 Dec 2026 (#1237): in a 22.5 m bend beside a hard fence the pass was ended, and
    /// AutoSteer drove onto the next one with the drill down. The drill fits: it cuts the bend.</summary>
    [TestCase(22.5, 2.3)]
    [TestCase(30, 2.1)]
    public void A_trailed_tool_that_fits_round_a_bend_beside_a_hard_fence_does_not_end_the_pass(double radius, double gap)
    {
        var inputs = OnTheQuarterTurn(radius, gap, width: 2.96);
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var whole = table.Stretches(0);
        Assert.That(whole, Has.Count.EqualTo(1), string.Join(" | ", whole.Select(s => FormattableString.Invariant($"{s.From:F1}..{s.To:F1}"))));
        Assert.That(whole[0].Length, Is.GreaterThan(120 + radius * Math.PI / 2 - 2));
        foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
            Assert.That(RoomDriven(new TurnJudge(inputs), new RigFit(inputs, table.Area), table, whole[0], way).Fence, Is.GreaterThan(0), $"driven {way}: the drill is inside the fence all the way");
    }

    [Test]
    public void A_trailed_tool_that_cuts_a_bend_onto_an_obstacle_ends_the_pass()
    {
        // A post inside a 22.5 m bend, its near side 2.7 m from the pass: further than the tractor's U-turn distance. A 6 m
        // drill drawn straight behind the tractor reaches 2.1 m in from the pass there; driven round it reaches 3.3 m.
        const double r = 22.5, near = 2.7, half = 0.25;
        double c = (r - near - half) * Math.Sqrt(0.5);
        var inputs = OnTheQuarterTurn(r, gap: 6, width: 6, obstacles: Square(r - c - half, 60 + c - half, 2 * half));
        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
        var cut = table.Stretches(0);
        // The drill is behind the tractor: going it is on the post with the tractor past it, coming back with the tractor
        // on the other side, and between the two is a short piece of its own.
        Assert.That(cut, Has.Count.GreaterThan(1), "the drill is on the post in the middle of the bend");
        Assert.That(cut[0].High.Cause, Is.EqualTo(EndCause.Obstacle));
        Assert.That(cut[^1].Low.Cause, Is.EqualTo(EndCause.Obstacle));
    }

    // ── The corpus ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// On every field and track of the corpus, with a narrow rig and a wide one, a soft fence and a hard one: every
    /// stretch held against the fence and the obstacles themselves (the judge's geometry, edge by edge), and the line
    /// the table gives against the line the app would steer.
    /// </summary>
    [Test, Category("Corpus")] // the whole corpus: nightly, not in PR CI (Docs/CI.md)
    public void On_the_corpus_every_stretch_is_ground_that_may_be_worked()
    {
        int tables = 0, stretches = 0, curves = 0; double worstLine = 0; string whereLine = "";
        var faults = new List<string>();
        var sw = Stopwatch.StartNew();
        var gate = new object();
        var cases = (from field in PlannerCorpus.Fields
                     from t in Enumerable.Range(0, field.Tracks.Count)
                     from rig in new[] { PlannerCorpus.Rigs[0], PlannerCorpus.Rigs[^1] }
                     from hard in new[] { false, true }
                     select (field, t, rig, hard)).ToList();
        Parallel.ForEach(cases, c =>
                    {
                        var (field, t, rig, hard) = c;
                        int myStretches = 0; double myWorst = 0; string myWhere = ""; var myFaults = new List<string>();
                        var inputs = PlannerCorpus.Inputs(field, t, rig, hard);
                        var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
                        var judge = new TurnJudge(inputs);
                        lock (gate) { tables++; if (inputs.Track.Points.Count > 2) curves++; }
                        if (table.PassRange is not { } range) return;
                        string id = $"{field.Name}|{field.Tracks[t].Name}|{rig.Name}|{(hard ? "hard" : "soft")}";
                        double need = rig.FromBoundary, half = rig.Width / 2;
                        for (int k = range.Lowest; k <= range.Highest; k++)
                            foreach (var st in table.Stretches(k))
                            {
                                myStretches++;
                                void Fault(string what) { if (myFaults.Count < 5) myFaults.Add($"{id} {st.Id} {st.From:F1}..{st.To:F1}: {what}"); }
                                if (!(st.To > st.From)) Fault("no length");
                                for (double s = st.From; ; s = Math.Min(s + 2, st.To))
                                {
                                    var p = table.PointOn(k, s, Along.WithTrack);
                                    double fence = judge.FenceDistance(p.Easting, p.Northing);
                                    bool end = s == st.From || s == st.To;
                                    // A quarter metre is how far apart the pass is looked at, and how well the grid reads.
                                    if (end && st.Low.Cause != EndCause.NoEnd && fence < need - 0.25) Fault($"its end at {s:F1} is {fence:F2} m inside the fence, not {need:F1}");
                                    if (fence < PassTable.InsideFence - 0.25) Fault($"at {s:F1} the tractor is {fence:F2} m inside the fence");
                                    if (field.Obstacles.Count > 0 && judge.ObstacleDistance(p.Easting, p.Northing) < need - 0.25)
                                        Fault($"at {s:F1} the tractor is {judge.ObstacleDistance(p.Easting, p.Northing):F2} m from an obstacle");
                                    double re = Math.Cos(p.Heading), rn = -Math.Sin(p.Heading);
                                    foreach (double o in new[] { -half, half })
                                    {
                                        double be = p.Easting + re * o, bn = p.Northing + rn * o;
                                        if (hard && judge.FenceDistance(be, bn) < -0.25) Fault($"at {s:F1} the implement's end is {-judge.FenceDistance(be, bn):F2} m over the hard fence");
                                        if (field.Obstacles.Count > 0 && judge.ObstacleDistance(be, bn) < -0.25) Fault($"at {s:F1} the implement's end is on an obstacle");
                                    }
                                    if (s >= st.To) break;
                                }
                                // The line: the table's, against the one the app would steer.
                                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                                    foreach (double s in new[] { st.From, (st.From + st.To) / 2, st.To })
                                    {
                                        var p = table.PointOn(k, s, way);
                                        var on = judge.Line(k, way).Project(p.Easting, p.Northing);
                                        if (on.Off > myWorst) { myWorst = on.Off; myWhere = $"{id} {st.Id} at {s:F1}"; }
                                    }
                            }
                        lock (gate)
                        {
                            stretches += myStretches; faults.AddRange(myFaults);
                            if (myWorst > worstLine) { worstLine = myWorst; whereLine = myWhere; }
                        }
                    });
        TestContext.Out.WriteLine(FormattableString.Invariant($"{tables} tables ({curves} of curves), {stretches} stretches, {sw.Elapsed.TotalSeconds:F1} s with the checking (a look every 2 m); the table's line is at most {worstLine:F3} m from the app's ({whereLine})"));
        Assert.That(faults.Take(30), Is.Empty);
        Assert.That(worstLine, Is.LessThan(0.05), whereLine);
        Assert.That(stretches, Is.GreaterThan(10000));
    }

    /// <summary>
    /// The same with a trailed tool, on every curve of the corpus beside a hard fence: driven along each stretch both
    /// ways, the tool where the pass itself puts it, no corner of it is over the fence or on an obstacle.
    /// </summary>
    [Test, Category("Corpus")] // the whole corpus: nightly, not in PR CI (Docs/CI.md)
    public void On_the_corpus_a_trailed_tool_is_driven_along_every_stretch_of_a_curve()
    {
        int stretches = 0; double metres = 0, worstFence = double.MaxValue, worstObstacle = double.MaxValue;
        var faults = new List<string>(); var gate = new object(); var sw = Stopwatch.StartNew();
        var cases = (from field in PlannerCorpus.Fields
                     from t in Enumerable.Range(0, field.Tracks.Count)
                     where field.Tracks[t].Points.Count > 2
                     from width in new[] { 3.0, 12.0 }
                     select (field, t, width)).ToList();
        Parallel.ForEach(cases, c =>
        {
            var like = PlannerCorpus.Inputs(c.field, c.t, PlannerCorpus.Rigs[c.width < 6 ? 0 : 2], hard: true);
            var inputs = like with { Rig = Drill(c.width) };
            var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
            if (table.PassRange is not { } range) return;
            var judge = new TurnJudge(inputs); var rig = new RigFit(inputs, table.Area);
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var st in table.Stretches(k))
                    foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                    {
                        var (fence, obstacle) = RoomDriven(judge, rig, table, st, way, every: 0.5);
                        lock (gate)
                        {
                            stretches++; metres += st.Length; worstFence = Math.Min(worstFence, fence); worstObstacle = Math.Min(worstObstacle, obstacle);
                            // A quarter metre is how far apart the pass is looked at, and how well the grid reads.
                            if (Math.Min(fence, obstacle) < -0.25)
                                faults.Add(FormattableString.Invariant($"{c.field.Name}|{c.field.Tracks[c.t].Name}|{c.width} m {st.Id} {st.From:F1}..{st.To:F1} {way}: {-Math.Min(fence, obstacle):F2} m over the {(fence < obstacle ? "hard fence" : "edge of an obstacle")}"));
                        }
                    }
        });
        TestContext.Out.WriteLine(FormattableString.Invariant($"{cases.Count} tables, {stretches} stretches driven, {metres / 1000:F0} km, {sw.Elapsed.TotalSeconds:F1} s; the least room: {worstFence:F2} m to the fence, {worstObstacle:F2} m to an obstacle; {faults.Count} at fault"));
        Assert.That(faults.Take(30), Is.Empty);
        Assert.That(stretches, Is.GreaterThan(1000));
    }

    [Test]
    public void The_same_inputs_give_the_same_table_every_time()
    {
        foreach (var name in new[] { "Olival", "Tapada da Casa" })
        {
            var field = PlannerCorpus.Field(name);
            for (int t = 0; t < field.Tracks.Count; t++)
            {
                var inputs = PlannerCorpus.Inputs(field, t, PlannerCorpus.Rigs[0], hard: true);
                var area = AllowedArea.Build(inputs.Field);
                var a = PassTable.Build(inputs, area); var b = PassTable.Build(inputs, area);
                Assert.That(b.PassRange, Is.EqualTo(a.PassRange));
                if (a.PassRange is not { } range) continue;
                for (int k = range.Lowest; k <= range.Highest; k++)
                    Assert.That(b.Stretches(k), Is.EqualTo(a.Stretches(k)), $"{name} track {t} pass {k}");
            }
        }
    }

    /// <summary>What it costs, said not judged (step 1.9 sets the budgets).</summary>
    [Test]
    public void What_a_table_costs_to_build()
    {
        var field = PlannerCorpus.Field("Tapada da Casa");
        PassTable.Build(PlannerCorpus.Inputs(field, 0, PlannerCorpus.Rigs[0], false), AllowedArea.Build(PlannerCorpus.Inputs(field, 0, PlannerCorpus.Rigs[0], false).Field));
        for (int t = 0; t < field.Tracks.Count; t++)
            foreach (bool hard in new[] { false, true })
            {
                var inputs = PlannerCorpus.Inputs(field, t, PlannerCorpus.Rigs[0], hard);
                var area = AllowedArea.Build(inputs.Field);
                var sw = Stopwatch.StartNew();
                var table = PassTable.Build(inputs, area);
                double ms = sw.Elapsed.TotalMilliseconds;
                int passes = table.PassRange is { } r ? r.Highest - r.Lowest + 1 : 0;
                TestContext.Out.WriteLine(FormattableString.Invariant($"Tapada da Casa, {field.Tracks[t].Name} ({inputs.Track.Points.Count} points), 3 m, {(hard ? "hard" : "soft")}: {passes} passes, {ms:F0} ms"));
            }
        // And the curve of the corpus with the most points.
        var (curved, track) = (from f in PlannerCorpus.Fields from t in Enumerable.Range(0, f.Tracks.Count) select (f, t)).MaxBy(c => c.f.Tracks[c.t].Points.Count);
        var curveInputs = PlannerCorpus.Inputs(curved, track, PlannerCorpus.Rigs[0], true);
        var curveArea = AllowedArea.Build(curveInputs.Field);
        var watch = Stopwatch.StartNew();
        var curveTable = PassTable.Build(curveInputs, curveArea);
        TestContext.Out.WriteLine(FormattableString.Invariant($"{curved.Name}, {curved.Tracks[track].Name} ({curveInputs.Track.Points.Count} points), 3 m, hard: {(curveTable.PassRange is { } cr ? cr.Highest - cr.Lowest + 1 : 0)} passes, {watch.Elapsed.TotalMilliseconds:F0} ms"));
    }
}
