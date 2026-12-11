// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// What the operator gets from a turn and from the order, as the present method's tests state it, asked of the
/// planner (step 1.8 of Plans/UTURN_PLANNER_BUILD_PLAN.md; the sort is Plans/UTURN_PRESENT_TESTS.md). Each test
/// names the present tests whose outcome it carries; the fields and the figures are theirs.
/// </summary>
[TestFixture]
public class PresentOutcomeTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static List<Vec2> Ring(params (double E, double N)[] points) => points.Select(p => new Vec2(p.E, p.N)).ToList();
    private static readonly IReadOnlyList<IReadOnlyList<Vec2>> None = Array.Empty<IReadOnlyList<Vec2>>();

    private static TurnPlanner Make(List<Vec2> fence, IReadOnlyList<Vec3> track, double width, double offset, double radius, double fromBoundary,
        bool hard = false, bool noPassOffset = false) => TurnPlanner.Make(new PlannerInputs(
            new PlannerField(fence, hard, None),
            new PlannerTrack(track, NoPassOffset: noPassOffset),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, width, offset, -1, 0, 0, 0), PassSpacing: width),
            new TurnSettings(radius, fromBoundary, PlannerCorpus.MaxTurnLength)));

    private static readonly List<Vec3> North = new() { new(0, -20, 0), new(0, 20, 0) };

    private static List<Vec2> Square(double half) => Ring((-half, -half), (half, -half), (half, half), (-half, half));

    // ── A tool to one side (ManualTurnTargetTests, AutoTurnMatchesAgOpenGpsTests, CurveTurnAlignmentTests) ──────

    [TestCase(2.5, +1, 14.5)]   // pass 1 (12 m) and the tool 2.5 m to the right of the tractor, driven back: 14.5
    [TestCase(2.5, -1, -1.5)]
    [TestCase(5.0, -1, 1.0)]    // over half the pass: the turn to the left ends to the right of where it began
    [TestCase(5.0, +1, 17.0)]
    public void A_manual_turn_with_the_tool_to_one_side_ends_on_the_line_steered_on_that_pass(double offset, int across, double endsAt)
    {
        var planner = Make(Square(100), North, 8, offset, 6, 2);
        var from = planner.PointOn(0, 20, Along.WithTrack);
        Assert.That(from.Easting, Is.EqualTo(4 - offset).Within(1e-9), "the tractor steers beside the pass, the tool on it");
        var turn = planner.ManualTurn(new ManualTurnRequest(from, 0, Along.WithTrack, across, 1, TurnAsk.Ahead));
        Assert.That(turn.Path, Is.Not.Null, turn.Refusal?.Sentence());
        Assert.That(turn.Path![^1].Easting, Is.EqualTo(endsAt).Within(0.05));
        Assert.That(Math.Abs(Math.IEEERemainder(turn.Path[^1].Heading - Math.PI, 2 * Math.PI)), Is.LessThan(0.01), "heading back");
    }

    [Test]
    public void A_turn_with_the_tool_to_one_side_lands_on_the_next_line([Values(2.5, -2.5, 0.5)] double offset, [Values] bool north)
    {
        var planner = Make(Square(60), North, 3, offset, 6, 2);
        var way = north ? Along.WithTrack : Along.AgainstTrack;
        var back = north ? Along.AgainstTrack : Along.WithTrack;
        var turn = planner.Turn(TurnAsk.From(planner, planner.PointOn(0, 20, way), new StretchId(0, 0), way, new StretchId(1, 0), back));
        Assert.That(turn.Path, Is.Not.Null, turn.Refusal?.Sentence());
        var end = turn.Path![^1];
        var place = planner.Locate(new Vec2(end.Easting, end.Northing), 1, back);
        var line = planner.PointOn(1, place.S, back);
        Assert.That(GeometryMath.Distance(end, line), Is.LessThan(0.3), "on the line the tractor steers on the next pass");
        Assert.That(line.Easting, Is.EqualTo(4.5 + (north ? offset : -offset)).Within(1e-9), "which is the pass, and the tool's offset the way it is then driven");
    }

    // ── The tip of a fence beside the pass (PassEndRigFitsTests, PassEndAtFenceTipPipelineTests) ──────────────

    /// <summary>A field 100 m square with a spike of fence from the east to <paramref name="tip"/> metres right of
    /// the pass, which is the line itself; the spike is abreast of s = 20.</summary>
    private static TurnPlanner Tip(double tip, double width, double offset, bool hard) => Make(
        Ring((50, -50), (50, -1), (tip, 0), (50, 1), (50, 50), (-50, 50), (-50, -50)), North, width, offset, 6, 1, hard, noPassOffset: true);

    [Test]
    public void Beside_a_hard_fence_the_pass_ends_before_a_tip_the_implement_does_not_fit_past()
    {
        Assert.That(Tip(0.7, 3, 0, hard: true).Stretches(0)[0].To, Is.LessThan(20), "the 3 m drill reaches 1.5 m: the tip at 0.7 m is in its way");
        Assert.That(Tip(0.7, 3, 0, hard: false).Stretches(0), Has.Count.EqualTo(1), "beside a soft fence the implement hangs over it");
        Assert.That(Tip(1.8, 3, 0, hard: true).Stretches(0), Has.Count.EqualTo(1), "a tip that leaves the rig room is driven past");
        Assert.That(Tip(1.8, 6, 0, hard: true).Stretches(0)[0].To, Is.LessThan(20), "a wider implement ends the pass there");
        Assert.That(Tip(2.0, 3, -1.5, hard: true).Stretches(0).First(s => s.Allows(Along.WithTrack)).To, Is.LessThan(20), "the tractor beside the pass on the tip's side is within the U-turn distance of it");
    }

    [Test]
    public void An_offset_implement_is_driven_past_a_tip_the_way_the_tractor_is_clear_of_it([Values] bool hard)
    {
        // PassEndRigFitsTests.An_offset_implement_is_driven_past_a_tip_on_the_side_away_from_the_tractor and
        // Walked_the_other_way_the_sides_change_places: a 3 m implement 1.5 m to the right, a tip 2 m right of the pass.
        // Going north the tractor is 1.5 m left of the pass, 3.5 m from the tip; coming back it is 0.5 m from it.
        var planner = Tip(2.0, 3, 1.5, hard);
        var all = planner.Stretches(0);
        var north = all.Single(s => s.Allows(Along.WithTrack));
        var south = all.Where(s => s.Allows(Along.AgainstTrack)).ToList();
        Assert.That(north.Only, Is.EqualTo(Along.WithTrack));
        Assert.That((north.From, north.To), Is.EqualTo((-29.0, 69.0)).Within(0.3), "driven north the pass goes past the tip to the north end");
        Assert.That(south, Has.Count.EqualTo(2), "driven south it ends at the tip");
        Assert.That((south[0].To, south[1].From), Is.EqualTo((19.0, 21.0)).Within(0.3));
        Assert.That(south.Select(s => s.Only), Has.All.EqualTo(Along.AgainstTrack));

        // Where the tractor is, is asked the way it drives.
        var abreast = new Vec2(0, 0);
        Assert.That(planner.Locate(abreast, 0, Along.WithTrack), Has.Property("Kind").EqualTo(PlaceKind.OnStretch).And.Property("Stretch").EqualTo(north.Id));
        Assert.That(planner.Locate(abreast, 0, Along.AgainstTrack), Has.Property("Kind").EqualTo(PlaceKind.BeforeStretch).And.Property("Stretch").EqualTo(south[0].Id));

        // A turn is onto a stretch the way it may be driven.
        var from = planner.Stretches(-1).Single();
        var here = planner.PointOn(-1, 40, Along.AgainstTrack);
        Assert.That(planner.Turn(TurnAsk.From(planner, here, from.Id, Along.AgainstTrack, north.Id, Along.WithTrack)).Path, Is.Not.Null);
        Assert.That(planner.Turn(TurnAsk.From(planner, here, from.Id, Along.AgainstTrack, north.Id, Along.AgainstTrack)).Refusal?.Reason, Is.EqualTo(RefusalReason.PassNotInField));

        // The order offers each the way it may be driven, and ground worked one way is worked the other.
        var mode = new TurnMode(TurnOrder.Normal);
        var goingSouth = planner.Next(from.Id, Along.AgainstTrack, mode, new DriveState(new HashSet<StretchId> { from.Id }, +1));
        Assert.That(goingSouth.Candidates[0], Is.EqualTo(new NextStretch(north.Id, Along.WithTrack)), "at the south end, pass 0 driven north is the whole pass");
        var goingNorth = planner.Next(from.Id, Along.WithTrack, mode, new DriveState(new HashSet<StretchId> { from.Id }, +1));
        Assert.That(goingNorth.Candidates[0], Is.EqualTo(new NextStretch(south[1].Id, Along.AgainstTrack)), "at the north end, driven south it is the piece north of the tip");
        Assert.That(goingNorth.Candidates.Where(c => c.Stretch.Pass == 0), Has.All.Matches<NextStretch>(c => planner.Stretches(0)[c.Stretch.Index].Allows(c.Way)));
        var workedNorth = planner.Next(from.Id, Along.WithTrack, mode, new DriveState(new HashSet<StretchId> { from.Id, north.Id }, +1));
        Assert.That(workedNorth.Candidates.Select(c => c.Stretch.Pass), Has.None.EqualTo(0), "worked going north, the pieces for the way back are worked too");
        var workedSouth = planner.Next(from.Id, Along.AgainstTrack, mode, new DriveState(new HashSet<StretchId> { from.Id, south[0].Id, south[1].Id }, +1));
        Assert.That(workedSouth.Candidates.Select(c => c.Stretch.Pass), Has.None.EqualTo(0));

        // Away from the tip the two ways are one stretch, as before.
        Assert.That(planner.Stretches(-3), Has.Count.EqualTo(1));
        Assert.That(planner.Stretches(-3)[0].Only, Is.Null);
    }

    // ── The order, in the present tests' own figures (AlternateSkipPatternTests, SnakeSkipRowsTests) ────────────

    /// <summary>Twelve passes, 0 to 11, 6 m wide.</summary>
    private static TurnPlanner TwelvePasses() => Make(Ring((-0.5, -100), (72.5, -100), (72.5, 100), (-0.5, 100)), North, 6, 0, 6, 2);

    private static int[] Order(TurnPlanner planner, TurnMode mode, int count)
    {
        var worked = new HashSet<StretchId>(); var passes = new List<int>();
        var on = new StretchId(0, 0); var way = Along.WithTrack;
        while (passes.Count < count)
        {
            worked.Add(on); passes.Add(on.Pass);
            var next = planner.Next(on, way, mode, new DriveState(worked, +1, passes.Count - 1));
            if (next.Candidates.Count == 0) break;
            (on, way) = (next.Candidates[0].Stretch, next.Candidates[0].Way);
        }
        return passes.ToArray();
    }

    [Test]
    public void The_orders_the_present_tests_write_out()
    {
        var planner = TwelvePasses();
        Assert.That(planner.PassRange, Is.EqualTo((0, 11)));
        Assert.That(Order(planner, new TurnMode(TurnOrder.Alternate, 1), 7), Is.EqualTo(new[] { 0, 2, 1, 3, 5, 4, 6 }));
        Assert.That(Order(planner, new TurnMode(TurnOrder.Alternate, 2), 11), Is.EqualTo(new[] { 0, 3, 1, 4, 2, 5, 8, 6, 9, 7, 10 }));
        Assert.That(Order(planner, new TurnMode(TurnOrder.Snake, 3), 12), Is.EqualTo(new[] { 0, 4, 8, 9, 5, 1, 2, 6, 10, 11, 7, 3 }));
    }

    // ── The first turn's side (FirstTurnSideTests) ──────────────────────────────────────────────────────────────

    [Test]
    public void A_pass_with_a_sliver_in_the_work_area_does_not_draw_the_first_turn()
    {
        // 100 x 300 m, 8 m passes: pass 1 lies in the work area all its length, pass -1 for 12 m.
        var planner = TurnPlanner.Make(new PlannerInputs(
            new PlannerField(Ring((-50, -150), (50, -150), (50, 150), (-50, 150)), false, None,
                WorkArea: Ring((0, -140), (40, -140), (40, 140), (0, 140), (0, -128), (-10, -128), (-10, -140))),
            new PlannerTrack(North),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 8, 0, -1, 0, 0, 0), PassSpacing: 8),
            new TurnSettings(6, 2, PlannerCorpus.MaxTurnLength)));
        foreach (var mode in new[] { new TurnMode(TurnOrder.Normal), new TurnMode(TurnOrder.Alternate, 1) })
        {
            var side = planner.FirstTurnSide(new StretchId(0, 0), Along.AgainstTrack, mode);
            int step = mode.Order == TurnOrder.Normal ? 1 : 2;
            Assert.That(side.Across, Is.EqualTo(1), "the side the work is");
            if (step == 1) Assert.That(side.GroundLower, Is.EqualTo(12).Within(1.5));
            else Assert.That(side.GroundLower, Is.Zero, "pass -2 can be landed on, but none of it is ground to work");
        }
    }

    // ── No room to land at this end (LandingLengthTests, EndOfFieldMessageTests, SnakeOpenPassTests) ───────────

    /// <summary>The present tests' hourglass: 80 m square with a notch from the east to 6 m east of the middle;
    /// 4 m passes. Pass 6 has some 22 m in each lobe, pass 7 under 19 m.</summary>
    private static TurnPlanner Hourglass(double radius = 4) => Make(Ring((-40, -40), (40, -40), (40, -30), (6, 0), (40, 30), (40, 40), (-40, 40)), North, 4, 0, radius, 0.5);

    [Test]
    public void With_no_room_to_land_on_the_side_the_work_goes_the_order_offers_the_other_side([Values] TurnOrder order)
    {
        var planner = Hourglass();
        var six = planner.Stretches(6); var seven = planner.Stretches(7);
        Assert.That(six.Select(s => s.Length), Has.Exactly(2).GreaterThan(20), "pass 6 is in two pieces, each with the landing room");
        Assert.That(seven.Select(s => s.Length), Has.Exactly(2).InRange(15, 20), "pass 7's are too short to land on");
        Assert.That(seven.SelectMany(s => new[] { s.Low, s.High }), Has.All.Matches<StretchEnd>(e => !e.CanLand && e.WhyNot!.Reason == RefusalReason.NoRoomToLand));

        // On the south piece of pass 6, driving south, the work going east; pass 5 not yet worked.
        var from = six[0];
        var next = planner.Next(from.Id, Along.AgainstTrack, new TurnMode(order, order == TurnOrder.Normal ? 0 : 1), new DriveState(new HashSet<StretchId> { from.Id }, +1));
        Assert.That(next.End, Is.EqualTo(OrderEnd.None), "not the end of the field");
        var first = next.Candidates[0];
        Assert.That(first.Stretch.Pass, Is.LessThan(6), "west, onto a pass with room: no pass to the east can be landed on at this end");
        // Asked as the tractor comes onto the piece: with 10 m of it left the only turn onto a pass 4 m away at a
        // radius of 4 m crossed over itself, which is no turn.
        var turn = planner.Turn(TurnAsk.From(planner, planner.PointOn(6, from.To - 1, Along.AgainstTrack), from.Id, Along.AgainstTrack, first.Stretch, first.Way));
        Assert.That(turn.Path, Is.Not.Null, turn.Refusal?.Sentence());
        // The short pieces come after, and asked for, the reason is the present method's: how much there is, how much is needed.
        var shortOne = next.Candidates.First(c => c.Stretch.Pass > 6);
        Assert.That(next.Candidates.ToList().IndexOf(shortOne), Is.GreaterThan(0));
        var refused = planner.Turn(TurnAsk.From(planner, planner.PointOn(6, from.From + 10, Along.AgainstTrack), from.Id, Along.AgainstTrack, shortOne.Stretch, shortOne.Way));
        Assert.That(refused.Refusal?.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
        Assert.That(refused.Refusal!.Have, Is.InRange(1, 20));
        Assert.That(refused.Refusal.Needed, Is.EqualTo(20));
    }

    [Test]
    public void In_a_corner_that_widens_a_turn_lands_on_a_pass_shorter_than_the_landing_room_but_longer_than_the_one_driven()
    {
        // LandingLengthTests.A_shorter_pass_is_landable_from_a_pass_shorter_still_a_widening_corner: north of the
        // notch pass 9 has some 12 m, pass 8 some 15 m, pass 7 some 19 m. (A radius of 2 m: pass 9 is 2 m from the
        // east fence, and a wider turn has no room there.)
        var planner = Hourglass(radius: 2);
        Stretch NorthOf(int pass) => planner.Stretches(pass)[^1];
        Assert.That(new[] { NorthOf(9).Length, NorthOf(8).Length, NorthOf(7).Length }, Is.Ordered.And.All.InRange(8, 20));
        TurnAnswer Turn(int from, int to)
        {
            var st = NorthOf(from);
            return planner.Turn(TurnAsk.From(planner, planner.PointOn(from, st.From + 1, Along.WithTrack), st.Id, Along.WithTrack, NorthOf(to).Id, Along.AgainstTrack));
        }
        var widening = Turn(9, 8);
        Assert.That(widening.Path, Is.Not.Null, widening.Refusal?.Sentence());
        Assert.That(widening.Lands, Is.EqualTo(NorthOf(8).Id));
        // Narrowing is still refused, with what there is and the landing room.
        var narrowing = Turn(7, 8);
        Assert.That(narrowing.Refusal?.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
        Assert.That((narrowing.Refusal!.Have, narrowing.Refusal.Needed), Is.EqualTo((NorthOf(8).Length, 20.0)));
        // And the order puts it first: from pass 9 the work goes on to 8, then 7, into the longer passes.
        var worked = new HashSet<StretchId> { NorthOf(9).Id };
        var next = planner.Next(NorthOf(9).Id, Along.WithTrack, new TurnMode(TurnOrder.Normal), new DriveState(worked, -1));
        Assert.That(next.Candidates[0], Is.EqualTo(new NextStretch(NorthOf(8).Id, Along.AgainstTrack)));
        // From a pass with the landing room, the same short stretch is among the last.
        var fromLong = planner.Next(NorthOf(5).Id, Along.WithTrack, new TurnMode(TurnOrder.Normal), new DriveState(new HashSet<StretchId> { NorthOf(5).Id }, +1));
        Assert.That(fromLong.Candidates[0].Stretch.Pass, Is.EqualTo(6));
        Assert.That(fromLong.Candidates.Select(c => c.Stretch).ToList().IndexOf(NorthOf(8).Id), Is.Not.Zero);
    }

    // ── Curves that end in the field (OpenCurveEndTurnTests, the fields of issue 694) ──────────────────────────

    private static TurnPlanner Fixture(string file, double width, double offset, double radius, double fromBoundary, bool noPassOffset = false)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Pipeline", "Fixtures", file)));
        List<(double E, double N)> Read(string name) => doc.RootElement.GetProperty(name).EnumerateArray().Select(q => (q[0].GetDouble(), q[1].GetDouble())).ToList();
        var curve = AgOpenWeb.Models.Guidance.CurveProcessing.CalculateHeadings(Read("curve").Select(q => new Vec3(q.E, q.N, 0)).ToList());
        return Make(Read("fence").Select(q => new Vec2(q.E, q.N)).ToList(), curve, width, offset, radius, fromBoundary, noPassOffset: noPassOffset);
    }

    private static TurnAnswer TurnAtEnd(TurnPlanner planner, int from, Along way, int to)
    {
        var st = planner.Stretches(from)[0];
        var back = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        return planner.Turn(TurnAsk.From(planner, planner.PointOn(from, (st.From + st.To) / 2, way), st.Id, way, planner.Stretches(to)[0].Id, back));
    }

    [TestCase("issue694_open_curve_field.json", 9, 10)]      // the opening is turned at like a headland, at both ends
    [TestCase("issue694_open_curve_field.json", 9, 8)]
    [TestCase("issue694_corner_curve_field.json", 4, 5)]     // A and B on two sides of a corner left out
    [TestCase("issue694_inner_passes_field.json", -11, -12)] // the inner passes whose ends meet
    [TestCase("issue694_inner_passes_field.json", -11, -14)] // a pass that ends before this end: the present method has no turn
    public void On_a_curve_whose_ends_lie_in_the_field_the_pass_ends_where_its_line_does_and_is_turned_at(string file, int from, int to)
    {
        var planner = Fixture(file, 6, 1.5, 6, 4);
        var st = planner.Stretches(from);
        Assert.That(st, Has.Count.EqualTo(1));
        Assert.That((st[0].Low.Cause, st[0].High.Cause), Is.EqualTo((EndCause.LineEnd, EndCause.LineEnd)), "the pass is not run on past its ends");
        foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
        {
            var turn = TurnAtEnd(planner, from, way, to);
            Assert.That(turn.Path, Is.Not.Null, F($"{way}: {turn.Refusal?.Sentence()}"));
            Assert.That(turn.Lands?.Pass, Is.EqualTo(to));
            Assert.That(turn.Length, Is.LessThan(120));
        }
    }

    [Test]
    public void At_the_corner_left_out_a_wide_tool_turns_onto_the_next_pass()
    {
        var planner = Fixture("uturn_corner_opening_wide_tool_field.json", 16, 0, 8, 2, noPassOffset: true);
        foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
            Assert.That(TurnAtEnd(planner, 1, way, 2).Path, Is.Not.Null);
    }
}
