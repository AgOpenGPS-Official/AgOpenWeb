// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Question 3, which stretch comes next (step 1.7 of Plans/UTURN_PLANNER_BUILD_PLAN.md).</summary>
[TestFixture]
public class PassOrderTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static readonly ToolGeometry Rear6 = new(ToolMount.RearFixed, 6, 0, -1, 0, 0, 0);

    private static List<Vec2> Ring(params (double E, double N)[] points) => points.Select(p => new Vec2(p.E, p.N)).ToList();

    /// <summary>A field 300 m square, an AB line north along its west side, a 6 m tool: passes -3 to 45, pass k at
    /// 23 + 6k m east.</summary>
    private static TurnPlanner Box(IReadOnlyList<IReadOnlyList<Vec2>>? obstacles = null, IReadOnlyList<Vec2>? fence = null, IReadOnlyList<Vec2>? workArea = null) => TurnPlanner.Make(new PlannerInputs(
        new PlannerField(fence ?? Ring((0, 0), (300, 0), (300, 300), (0, 300)), false, obstacles ?? Array.Empty<IReadOnlyList<Vec2>>(), workArea),
        new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
        new PlannerRig(Rear6, PassSpacing: 6),
        new TurnSettings(6, 2, PlannerCorpus.MaxTurnLength)));

    /// <summary>The passes in the order's first choice from a start, with no turn refused, until it has nothing more.</summary>
    private static (List<int> Passes, OrderEnd End) Order(TurnPlanner planner, int start, TurnMode mode, int across, int most = 200)
    {
        var worked = new HashSet<StretchId>(); var passes = new List<int>();
        var on = new StretchId(start, 0); var way = Along.WithTrack;
        while (true)
        {
            worked.Add(on); passes.Add(on.Pass);
            var next = planner.Next(on, way, mode, new DriveState(worked, across, passes.Count - 1));
            if (next.Candidates.Count == 0 || passes.Count >= most) return (passes, next.End);
            Assert.That(next.End, Is.EqualTo(OrderEnd.None));
            Assert.That(worked, Does.Not.Contain(next.Candidates[0].Stretch), "never a stretch that is worked");
            on = next.Candidates[0].Stretch; way = next.Candidates[0].Way;
        }
    }

    // ── The modes ───────────────────────────────────────────────────────────────────────────────

    [Test]
    public void Normal_is_the_next_pass_each_time_and_with_rows_skipped_never_one_the_skip_leaves_out()
    {
        var planner = Box();
        var (lo, hi) = planner.PassRange!.Value;
        Assert.That((lo, hi), Is.EqualTo((-3, 45)));
        var plain = Order(planner, lo, new TurnMode(TurnOrder.Normal), +1);
        Assert.That(plain.Passes, Is.EqualTo(Enumerable.Range(lo, hi - lo + 1)));
        Assert.That(plain.End, Is.EqualTo(OrderEnd.FieldDone));

        var skip2 = Order(planner, 0, new TurnMode(TurnOrder.Normal, 2), +1);
        Assert.That(skip2.Passes, Is.EqualTo(Enumerable.Range(0, 16).Select(i => i * 3).Append(-3)), "to the far side, then the one pass of its lane on the other side");
        Assert.That(skip2.End, Is.EqualTo(OrderEnd.FieldDone), "every pass the mode works is worked; the ones between are the operator's");

        // The work goes to lower passes; and from the middle, when one side is done the other is next.
        Assert.That(Order(planner, 10, new TurnMode(TurnOrder.Normal), -1).Passes.Take(5), Is.EqualTo(new[] { 10, 9, 8, 7, 6 }));
        var fromMiddle = Order(planner, 40, new TurnMode(TurnOrder.Normal), +1);
        Assert.That(fromMiddle.Passes.Take(8), Is.EqualTo(new[] { 40, 41, 42, 43, 44, 45, 39, 38 }));
        Assert.That(fromMiddle.End, Is.EqualTo(OrderEnd.FieldDone));
        Assert.That(fromMiddle.Passes.Distinct().Count(), Is.EqualTo(hi - lo + 1));
    }

    [Test]
    public void Alternate_skip_is_AgOpenGPSs_pattern_read_from_what_is_worked([Values(1, 2, 3, 5)] int skipRows)
    {
        var planner = Box();
        var (lo, hi) = planner.PassRange!.Value;
        // The present method's pattern (YouTurnStateMachine.AdvanceAlternate, AgOpenGPS YouTurnTrigger), from the first pass.
        int width = Math.Max(2, skipRows + 1);
        var turn = new YouTurnWorkingState { AltSign = 1, AltBaseWidth = width, AltWidth = width, AltTurnSkips = width * 2 - 1, AltPrevBig = false };
        var want = new List<int> { lo };
        while (true)
        {
            int next = want[^1] + turn.AltSign * turn.AltWidth;
            if (next > hi) break;
            want.Add(next);
            YouTurnStateMachine.AdvanceAlternate(turn);
        }
        var got = Order(planner, lo, new TurnMode(TurnOrder.Alternate, skipRows), +1);
        Assert.That(got.Passes.Take(want.Count), Is.EqualTo(want));
        // Where that pattern runs off the field the order goes on with what is left, and works every pass once.
        Assert.That(got.Passes.OrderBy(k => k), Is.EqualTo(Enumerable.Range(lo, hi - lo + 1)));
        Assert.That(got.End, Is.EqualTo(OrderEnd.FieldDone));
    }

    [Test]
    public void Alternate_skip_begun_in_the_middle_of_a_field_goes_out_first()
    {
        // Pass 9 behind is unworked, but nothing beyond it is worked: it was not skipped over, so it is not filled in.
        Assert.That(Order(Box(), 10, new TurnMode(TurnOrder.Alternate, 1), +1).Passes.Take(7), Is.EqualTo(new[] { 10, 12, 11, 13, 15, 14, 16 }));
        Assert.That(Order(Box(), 10, new TurnMode(TurnOrder.Alternate, 1), -1).Passes.Take(7), Is.EqualTo(new[] { 10, 8, 9, 7, 5, 6, 4 }));
    }

    [Test]
    public void The_snake_goes_out_on_every_step_th_pass_and_comes_back_on_the_ones_between([Values(0, 1, 2, 4)] int skipRows)
    {
        var planner = Box();
        var (lo, hi) = planner.PassRange!.Value;
        int step = Math.Max(2, skipRows + 1);
        var got = Order(planner, lo, new TurnMode(TurnOrder.Snake, skipRows), +1);
        Assert.That(got.Passes.OrderBy(k => k), Is.EqualTo(Enumerable.Range(lo, hi - lo + 1)), "every pass, once");
        Assert.That(got.End, Is.EqualTo(OrderEnd.FieldDone));
        // Out: the step each time, to the far side.
        int out_ = (hi - lo) / step + 1;
        Assert.That(got.Passes.Take(out_), Is.EqualTo(Enumerable.Range(0, out_).Select(i => lo + i * step)));
        // All but a few moves are the step wide: a lane is worked end to end.
        var moves = got.Passes.Zip(got.Passes.Skip(1), (a, b) => Math.Abs(b - a)).ToList();
        Assert.That(moves.Count(m => m != step), Is.LessThanOrEqualTo(step), F($"{string.Join(",", got.Passes)}"));
        if (step == 2)
            Assert.That(got.Passes.Skip(out_), Is.EqualTo(Enumerable.Range(0, (hi - lo + 1) / 2).Select(i => hi - 1 - 2 * i)), "0, 2, 4 ... then back on the odd ones");
    }

    // ── A refused turn is not the end ───────────────────────────────────────────────────────────

    [Test]
    public void The_answer_is_a_list_the_modes_choice_first_and_its_further_passes_after()
    {
        var planner = Box();
        StretchId[] Next(TurnMode mode, params int[] worked) => planner.Next(new StretchId(10, 0), Along.WithTrack, mode,
            new DriveState(worked.Append(10).Select(k => new StretchId(k, 0)).ToHashSet(), +1)).Candidates.Select(c => c.Stretch).ToArray();

        Assert.That(Next(new TurnMode(TurnOrder.Normal)).Select(s => s.Pass), Is.EqualTo(new[] { 11, 12, 13, 14, 15 }));
        Assert.That(Next(new TurnMode(TurnOrder.Normal, 1)).Select(s => s.Pass), Is.EqualTo(new[] { 12, 14, 16, 18, 20 }), "never one the skip leaves out");
        Assert.That(Next(new TurnMode(TurnOrder.Alternate, 1), 8).Select(s => s.Pass).Take(3), Is.EqualTo(new[] { 9, 12, 11 }), "back to fill in, then out, then the nearest");
        Assert.That(Next(new TurnMode(TurnOrder.Snake), 8, 6).Select(s => s.Pass).Take(3), Is.EqualTo(new[] { 12, 11, 9 }));
        Assert.That(Next(new TurnMode(TurnOrder.Snake), 8, 6, 12, 11).Select(s => s.Pass).Take(2), Is.EqualTo(new[] { 9, 13 }), "never a worked pass");
        // Every one is landed on driving back the other way.
        Assert.That(planner.Next(new StretchId(10, 0), Along.WithTrack, new TurnMode(TurnOrder.Normal), new DriveState(new HashSet<StretchId> { new(10, 0) }, +1)).Candidates.Select(c => c.Way),
            Has.All.EqualTo(Along.AgainstTrack));
    }

    // ── Passes in pieces ────────────────────────────────────────────────────────────────────────

    [Test]
    public void A_stretch_that_ends_at_an_obstacle_is_followed_by_the_rest_of_its_pass_in_every_mode([Values] TurnOrder order)
    {
        // A 10 m square in the way of pass 5 (53 m east).
        var planner = Box(obstacles: new[] { Ring((48, 145), (58, 145), (58, 155), (48, 155)) });
        Assert.That(planner.Stretches(5), Has.Count.EqualTo(2));
        Assert.That(planner.Stretches(5)[0].High.Cause, Is.EqualTo(EndCause.Obstacle));
        var mode = new TurnMode(order, 1);
        var first = planner.Next(new StretchId(5, 0), Along.WithTrack, mode, new DriveState(new HashSet<StretchId> { new(5, 0) }, +1));
        Assert.That(first.Candidates[0], Is.EqualTo(new NextStretch(new StretchId(5, 1), Along.WithTrack)), "round the obstacle, the same way");
        Assert.That(first.Candidates.Skip(1).Select(c => c.Stretch.Pass), Has.None.EqualTo(5), "then the mode's passes, should that turn be refused");
        Assert.That(first.Candidates.Count, Is.GreaterThan(1));
        // Coming the other way it is the other stretch.
        var back = planner.Next(new StretchId(5, 1), Along.AgainstTrack, mode, new DriveState(new HashSet<StretchId> { new(5, 1) }, +1));
        Assert.That(back.Candidates[0], Is.EqualTo(new NextStretch(new StretchId(5, 0), Along.AgainstTrack)));
        // With the rest of the pass worked, and at the fence end of it, it is the mode's next pass.
        var done = planner.Next(new StretchId(5, 1), Along.WithTrack, mode, new DriveState(new HashSet<StretchId> { new(5, 0), new(5, 1) }, +1));
        Assert.That(done.Candidates[0].Stretch.Pass, Is.Not.EqualTo(5));
        // And the turn itself is there to be had.
        var turn = planner.Turn(TurnAsk.From(planner, planner.PointOn(5, 40, Along.WithTrack), new StretchId(5, 0), Along.WithTrack, first.Candidates[0].Stretch, first.Candidates[0].Way));
        Assert.That(turn.Path, Is.Not.Null, turn.Refusal?.Sentence());
    }

    [Test]
    public void A_stretch_offered_round_an_obstacle_the_same_way_is_offered_driven_back_too()
    {
        // The job harness, J6 (Tapada da Casa, 8 m sprayer, radius 8, 2 m from the boundary), 24 Dec 2026: on pass 7
        // against the track, its stretch ends at an obstacle. Pass 8's stretch beyond the obstacle begins 9 m off the
        // same way and 32 m off driven back: it was offered only the same way, a step sideways round the obstacle
        // that has no room, and the U-turn onto it (71 m) was never asked. Every pass after it was refused too and the
        // operator was told to take over.
        var field = PlannerCorpus.Field("Tapada da Casa");
        int track = Enumerable.Range(0, field.Tracks.Count).First(i => field.Tracks[i].Name == "1 Principal AB 162 deg");
        var sprayer = new CorpusRig("8m-r8", new ToolGeometry(ToolMount.RearFixed, 8, 0, -1.5, 0, 0, 0), Radius: 8, FromBoundary: 2);
        var planner = TurnPlanner.Make(PlannerCorpus.Inputs(field, track, sprayer, hard: false));
        var on = new StretchId(7, 1);
        Assert.That(planner.Stretches(on.Pass)[on.Index].Low.Cause, Is.EqualTo(EndCause.Obstacle));
        var taken = planner.Turn(new TurnRequest(new StretchId(6, 2), Along.AgainstTrack, on, Along.AgainstTrack));
        Assert.That(taken.Path, Is.Not.Null, "the turn that brought the tractor onto the stretch");

        var worked = new HashSet<StretchId> { on, new(6, 2) };
        for (int k = planner.PassRange!.Value.Lowest; k < 7; k++) foreach (var st in planner.Stretches(k)) worked.Add(st.Id);
        var next = planner.Next(on, Along.AgainstTrack, new TurnMode(TurnOrder.Normal), new DriveState(worked, +1, 30));
        var sideways = new NextStretch(new StretchId(8, 0), Along.AgainstTrack);
        var back = new NextStretch(new StretchId(8, 0), Along.WithTrack);
        Assert.That(next.Candidates, Does.Contain(sideways), "the same way first, where it is nearer");
        Assert.That(next.Candidates, Does.Contain(back), "and then driven back");
        Assert.That(next.Candidates.ToList().IndexOf(back), Is.EqualTo(next.Candidates.ToList().IndexOf(sideways) + 1));
        Assert.That(planner.Turn(new TurnRequest(on, Along.AgainstTrack, sideways.Stretch, sideways.Way, taken.LandsAt)).Path, Is.Null);
        var turn = planner.Turn(new TurnRequest(on, Along.AgainstTrack, back.Stretch, back.Way, taken.LandsAt));
        Assert.That(turn.Path, Is.Not.Null, turn.Refusal?.Sentence());
    }

    [Test]
    public void On_a_pass_in_pieces_the_nearest_stretch_is_first_and_one_further_off_than_it_is_long_is_not_offered()
    {
        var planner = Box(fence: Ring((0, 0), (300, 0), (300, 300), (0, 300), (0, 200), (120, 200), (120, 170), (0, 170)));
        // A notch from the west side: passes -3 to 15 are in two pieces, south (0 to 170) and north (200 to 300).
        Assert.That(planner.Stretches(5), Has.Count.EqualTo(2));
        Assert.That(planner.Stretches(30), Has.Count.EqualTo(1));
        var worked = new HashSet<StretchId> { new(5, 0) };
        // From the north end of the south piece of pass 5: pass 6's south piece is beside it; its north piece is 34 m off.
        var next = planner.Next(new StretchId(5, 0), Along.WithTrack, new TurnMode(TurnOrder.Normal), new DriveState(worked, +1));
        Assert.That(next.Candidates.Take(2), Is.EqualTo(new[] { new NextStretch(new StretchId(6, 0), Along.AgainstTrack), new NextStretch(new StretchId(6, 1), Along.WithTrack) }),
            "the piece beside, driven back; then the piece beyond the notch, driven on the same way");
        // From the south end of the field, the north pieces are 200 m off and 96 m long: not offered.
        var south = planner.Next(new StretchId(5, 0), Along.AgainstTrack, new TurnMode(TurnOrder.Normal), new DriveState(worked, +1));
        Assert.That(south.Candidates.Select(c => c.Stretch), Has.None.Matches<StretchId>(s => s.Index == 1));
        Assert.That(south.Candidates[0], Is.EqualTo(new NextStretch(new StretchId(6, 0), Along.WithTrack)));
    }

    // ── The first turn's side ───────────────────────────────────────────────────────────────────

    [Test]
    public void The_first_turn_goes_to_the_side_with_ground_to_work()
    {
        var planner = Box();
        var normal = new TurnMode(TurnOrder.Normal);
        // On the first pass there is no pass on the lower side.
        var edge = planner.FirstTurnSide(new StretchId(-3, 0), Along.WithTrack, normal);
        Assert.That((edge.Across, edge.GroundLower), Is.EqualTo((1, 0.0)));
        Assert.That(edge.GroundHigher, Is.EqualTo(296).Within(1));
        Assert.That(planner.FirstTurnSide(new StretchId(45, 0), Along.WithTrack, normal).Across, Is.EqualTo(-1));
        // In the middle both sides have ground: the side with more of the field.
        Assert.That(planner.FirstTurnSide(new StretchId(10, 0), Along.WithTrack, normal).Across, Is.EqualTo(1));
        Assert.That(planner.FirstTurnSide(new StretchId(40, 0), Along.WithTrack, normal).Across, Is.EqualTo(-1));
        // With rows skipped it is the pass the mode goes to that counts: two passes from the edge, skipping 2, there is none.
        Assert.That(planner.FirstTurnSide(new StretchId(-1, 0), Along.WithTrack, new TurnMode(TurnOrder.Normal, 2)).GroundLower, Is.Zero);

        // A headland 30 m wide: the work area. Pass 0 (23 m from the fence) lies in the headland, inside the turn line;
        // pass 1 (29 m) is at its edge, with nothing of it in the work area; pass 2 (35 m) is in it.
        var withHeadland = Box(workArea: Ring((30, 30), (270, 30), (270, 270), (30, 270)));
        var onEdge = withHeadland.FirstTurnSide(new StretchId(1, 0), Along.WithTrack, normal);
        Assert.That(onEdge.GroundLower, Is.Zero, "the pass along the fence is not ground to work");
        Assert.That(onEdge.GroundHigher, Is.EqualTo(240).Within(1.5));
        Assert.That(onEdge.Across, Is.EqualTo(1));
        // Without the work area both sides count, and from there the lower side is the edge: the round's finding.
        Assert.That(Box().FirstTurnSide(new StretchId(1, 0), Along.WithTrack, normal).GroundLower, Is.GreaterThan(200));
    }

    [Test]
    public void With_nothing_to_turn_onto_the_field_is_done()
    {
        // The job harness, 2026-12-12: at the end of some twenty fields the operator was told to take over, with
        // ground "left": pieces of a pass too short to land on, or further off than they are long. The order has
        // nothing more: the field ends as it always does (the maintainer: talk of little pieces only confuses).
        var c = PlannerCorpus.AllCases().First(x => x.Id == "Olival|AB 159 deg|6m-r6|soft|normal");
        var planner = TurnPlanner.Make(c.Inputs);
        var (lo, hi) = planner.PassRange!.Value;
        var all = Enumerable.Range(lo, hi - lo + 1).SelectMany(k => planner.Stretches(k)).ToList();
        var sliver = all.Where(q => q.Low.Cause != EndCause.NoEnd).OrderBy(q => q.Length).First();
        Assert.That(sliver.Length, Is.LessThan(5));
        // From the pass furthest from it: the piece is further off than it is long.
        var from = all.Where(q => q.Low.Cause != EndCause.NoEnd).OrderByDescending(q => Math.Abs(q.Id.Pass - sliver.Id.Pass)).First();
        var worked = all.Select(q => q.Id).Where(id => id != sliver.Id).ToHashSet();
        var next = planner.Next(from.Id, Along.WithTrack, c.Mode, new DriveState(worked, -1, 5));
        Assert.That(next.Candidates, Is.Empty);
        Assert.That(next.End, Is.EqualTo(OrderEnd.FieldDone));
    }

    [Test]
    public void With_no_ground_left_to_work_a_pass_in_the_headland_is_not_ground_left([Values(TurnOrder.Normal, TurnOrder.Alternate, TurnOrder.Snake)] TurnOrder order)
    {
        // #1145, job J1: at the last pass the planner offered the passes along the side fence, every metre of them in
        // the headland, searched for a turn onto them across the field until its time ran out, and told the operator
        // "No turn was found in the time allowed" with the field done. A headland 30 m wide: passes -3 to 0 (5 to
        // 23 m east, 6 m wide) and 42 to 45 (275 to 293 m) have nothing in the work area. Pass 1's line (29 m) is in the
        // headland, but the east half of its width (to 32 m) is cultivated ground no other pass covers (J11, a 21 m
        // cultivator): passes 1 to 41 are the field's.
        var planner = Box(workArea: Ring((30, 30), (270, 30), (270, 270), (30, 270)));
        var got = Order(planner, 2, new TurnMode(order), +1);
        Assert.That(got.Passes, Is.SupersetOf(Enumerable.Range(1, 41)), "every pass with ground in the work area");
        Assert.That(got.Passes[^1], Is.InRange(1, 41), "the field ends on a pass with ground: none in the headland after the last");
        Assert.That(got.End, Is.EqualTo(OrderEnd.FieldDone));

        // While ground is left a pass in the headland is offered as before: driven, it can be the way to pieces that
        // are otherwise too far off (J14, Baetas).
        var worked = Enumerable.Range(2, 40).Select(k => new StretchId(k, 0)).ToHashSet();
        var next = planner.Next(new StretchId(41, 0), Along.WithTrack, new TurnMode(TurnOrder.Normal), new DriveState(worked, +1, 39));
        Assert.That(next.Candidates[0].Stretch, Is.EqualTo(new StretchId(42, 0)), "pass 1 is left: the order goes on as it did");
    }
}
