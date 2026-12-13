// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Question 4 on top of the search (step 1.6 of Plans/UTURN_PLANNER_BUILD_PLAN.md): the
/// automatic turn and the manual turn, and the form a path leaves in.</summary>
[TestFixture]
public class TurnPlannerTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static List<Vec2> Square(double side) => new() { new(0, 0), new(side, 0), new(side, side), new(0, side) };

    /// <summary>A field 300 m square, an AB line north along its west side (pass k is 20 + (k + 0.5) x width east).</summary>
    private static PlannerInputs Box(CorpusRig rig, bool hard = false) => new(
        new PlannerField(Square(300), hard, Array.Empty<IReadOnlyList<Vec2>>()),
        new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
        new PlannerRig(rig.Tool, PassSpacing: rig.Width),
        new TurnSettings(rig.Radius, rig.FromBoundary, PlannerCorpus.MaxTurnLength));

    private static CorpusRig Rig(string name) => PlannerCorpus.Rigs.First(r => r.Name == name);

    // ── Inputs not fit to plan in ───────────────────────────────────────────────────────────────

    [Test]
    public void Inputs_not_fit_to_plan_in_are_refused_with_the_reason_never_planned_round()
    {
        var good = Box(Rig("6m-r6"));
        Assert.That(good.Fault(), Is.Null);
        Assert.That(PlannerCorpus.Cases().Where(c => c.Inputs.Fault() != null).Select(c => c.Id), Is.Empty);

        var bad = new (string What, PlannerInputs Inputs)[]
        {
            ("a fence point not a number", good with { Field = good.Field with { Fence = new List<Vec2> { new(0, 0), new(double.NaN, 0), new(0, 300) } } }),
            ("a fence with no area", good with { Field = good.Field with { Fence = new List<Vec2> { new(0, 0), new(100, 0), new(200, 0) } } }),
            ("an obstacle of two points", good with { Field = good.Field with { Obstacles = new[] { (IReadOnlyList<Vec2>)new List<Vec2> { new(50, 50), new(60, 60) } } } }),
            ("a track of one point", good with { Track = new PlannerTrack(new List<Vec3> { new(20, 50, 0) }) }),
            ("a nudge not a number", good with { Track = good.Track with { Nudge = double.NaN } }),
            ("no pass spacing", good with { Rig = good.Rig with { PassSpacing = 0 } }),
            ("no radius", good with { Settings = good.Settings with { Radius = 0 } }),
            ("a distance from the boundary below nothing", good with { Settings = good.Settings with { DistanceFromBoundary = -1 } }),
            ("no Max Turn Length", good with { Settings = good.Settings with { MaxTurnLength = 0 } }),
        };
        foreach (var (what, inputs) in bad)
        {
            Assert.That(inputs.Fault(), Is.Not.Null.And.Not.Empty, what);
            Assert.That(() => TurnPlanner.Make(inputs), Throws.ArgumentException.With.Message.StartsWith(inputs.Fault()!), what);
        }
    }

    // ── The automatic turn ──────────────────────────────────────────────────────────────────────

    [Test]
    public void A_turn_is_asked_for_with_the_tractors_pose_and_two_stretches()
    {
        var inputs = Box(Rig("6m-r6"));
        var planner = TurnPlanner.Make(inputs);
        var tractor = planner.PointOn(5, 150, Along.WithTrack);
        var answer = planner.Turn(TurnAsk.From(planner, tractor, new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack));
        Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
        var verdict = new TurnJudge(inputs).Judge(new JudgedTurn(answer.Path!, 5, Along.WithTrack, 6, Along.AgainstTrack, tractor));
        Assert.That(verdict.Clean, Is.True, verdict.ToString());
        Assert.That(answer.Lands, Is.EqualTo(new StretchId(6, 0)));
        // The pass is worked as far as the turn allows: the loop of a 6 m turn needs some of the end.
        Assert.That(planner.Stretches(5)[0].To - answer.LeavesAt, Is.InRange(0, 20));

        // A tractor not yet on its stretch (driving in from the fence): planned from where the stretch begins.
        var drivingIn = planner.Turn(TurnAsk.From(planner, new Vec3(53, 0.5, 0), new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack));
        Assert.That(drivingIn.Path, Is.EqualTo(answer.Path));

        // A stretch there is none of.
        foreach (var (from, to) in new[] { (new StretchId(5, 3), new StretchId(6, 0)), (new StretchId(5, 0), new StretchId(600, 0)) })
            Assert.That(planner.Turn(TurnAsk.From(planner, tractor, from, Along.WithTrack, to, Along.AgainstTrack)).Refusal!.Reason, Is.EqualTo(RefusalReason.PassNotInField));
    }

    // ── The form of a path ──────────────────────────────────────────────────────────────────────

    [Test]
    public void A_path_is_points_half_a_metre_apart_each_with_the_tractors_heading([Values("3m-r6", "21m-r8")] string rigName)
    {
        var planner = TurnPlanner.Make(Box(Rig(rigName)));
        var answer = planner.Turn(TurnAsk.From(planner, planner.PointOn(5, 150, Along.WithTrack), new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack));
        var p = answer.Path!;
        double length = 0;
        for (int i = 1; i < p.Count; i++)
        {
            double gap = GeometryMath.Distance(p[i - 1], p[i]);
            length += gap;
            Assert.That(gap, Is.InRange(0.2, TurnSearch.PointSpacing + 0.001), $"point {i}");
            // The heading is the tractor's: along the chord to within half the bend between two points.
            double chord = Math.Atan2(p[i].Easting - p[i - 1].Easting, p[i].Northing - p[i - 1].Northing);
            Assert.That(Math.Abs(Math.IEEERemainder(chord - p[i].Heading, 2 * Math.PI)), Is.LessThan(TurnSearch.PointSpacing / Rig(rigName).Radius), $"point {i}");
            Assert.That(p[i].Heading, Is.InRange(0, 2 * Math.PI));
        }
        Assert.That(length, Is.EqualTo(answer.Length).Within(0.01));
        // It begins on the pass driven where it says, heading along it, and ends on the pass landed on, heading along that.
        var leaves = planner.PointOn(5, answer.LeavesAt, Along.WithTrack); var lands = planner.PointOn(6, answer.LandsAt, Along.AgainstTrack);
        Assert.That(GeometryMath.Distance(p[0], leaves), Is.LessThan(0.01));
        Assert.That(p[0].Heading, Is.EqualTo(leaves.Heading).Within(1e-9));
        Assert.That(GeometryMath.Distance(p[^1], lands), Is.LessThan(0.06));
        Assert.That(Math.Abs(Math.IEEERemainder(p[^1].Heading - lands.Heading, 2 * Math.PI)), Is.LessThan(0.011));
        // A new list for every answer.
        var again = planner.Turn(TurnAsk.From(planner, planner.PointOn(5, 150, Along.WithTrack), new StretchId(5, 0), Along.WithTrack, new StretchId(6, 0), Along.AgainstTrack));
        Assert.That(again.Path, Is.EqualTo(p));
        Assert.That(again.Path, Is.Not.SameAs(p));
    }

    // ── The manual turn ─────────────────────────────────────────────────────────────────────────

    [Test]
    public void A_manual_turn_leaves_the_pass_two_metres_ahead_and_lands_beside_where_it_left(
        [Values("3m-r6", "6m-r6", "12m-r8", "21m-r8")] string rigName, [Values(-1, 1)] int across, [Values(1, 3)] int over, [Values] bool hard)
    {
        var rig = Rig(rigName);
        var inputs = Box(rig, hard);
        var planner = TurnPlanner.Make(inputs);
        int pass = (int)Math.Round(130 / rig.Width);   // mid-field
        foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
        {
            var tractor = planner.PointOn(pass, 100, way);
            var answer = planner.ManualTurn(new ManualTurnRequest(tractor, pass, way, across, over, TurnAsk.Ahead));
            Assert.That(answer.Path, Is.Not.Null, answer.Refusal?.Sentence());
            int target = pass + across * over; var landWay = (Along)(-(int)way);
            var verdict = new TurnJudge(inputs).Judge(new JudgedTurn(answer.Path!, pass, way, target, landWay, tractor));
            Assert.That(verdict.Clean, Is.True, verdict.ToString());
            Assert.That(answer.Lands!.Value.Pass, Is.EqualTo(target));
            Assert.That(answer.LeavesAt, Is.EqualTo(100 + (int)way * TurnAsk.Ahead).Within(1e-6));
            // In open ground it is the plain turn, landing beside where it left or a little after.
            Assert.That(answer.Length, Is.LessThan(answer.PlainLength * 1.1 + 1));
            Assert.That((answer.LandsAt - answer.LeavesAt) * (int)landWay, Is.InRange(-0.01, 2 * rig.Radius));
        }
    }

    [Test]
    public void A_manual_turn_is_refused_with_its_reason()
    {
        var rig = Rig("6m-r6");
        var planner = TurnPlanner.Make(Box(rig));
        // Past the turn line, beside the fence: the rig may not be there in a turn.
        var atFence = planner.ManualTurn(new ManualTurnRequest(new Vec3(53, 298, 0), 5, Along.WithTrack, 1, 1, TurnAsk.Ahead));
        Assert.That(atFence.Refusal!.Reason, Is.EqualTo(RefusalReason.NoRoomToTurnHere));
        Assert.That(atFence.Refusal.Sentence(), Does.Contain("no room to turn here"));
        // The pass asked for is not in the field: pass 0 is 23 m from the west fence, five passes of 6 m over is beyond it.
        var outside = planner.ManualTurn(new ManualTurnRequest(planner.PointOn(0, 100, Along.WithTrack), 0, Along.WithTrack, -1, 5, TurnAsk.Ahead));
        Assert.That(outside.Refusal!.Reason, Is.EqualTo(RefusalReason.PassNotInField));
        // Too near the end for the loop to fit before the turn line: every turn tried leaves the allowed ground.
        var nearEnd = planner.ManualTurn(new ManualTurnRequest(planner.PointOn(5, 243, Along.WithTrack), 5, Along.WithTrack, 1, 1, TurnAsk.Ahead));
        Assert.That(nearEnd.Path, Is.Null);
        Assert.That(nearEnd.Refusal!.Reason, Is.AnyOf(RefusalReason.NoTurnFits, RefusalReason.BudgetSpent));
        Console.WriteLine(F($"near the end: {nearEnd.Refusal.Reason}, {nearEnd.Report}"));
        // Driving the other way from the same place there is the whole field to turn in, but the pass beside has
        // only a few metres ahead of where the turn would land on it: the landing room is every turn's rule.
        var noRoom = planner.ManualTurn(new ManualTurnRequest(planner.PointOn(5, 243, Along.AgainstTrack), 5, Along.AgainstTrack, 1, 1, TurnAsk.Ahead));
        Assert.That(noRoom.Refusal!.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
        Assert.That(noRoom.Refusal.Needed, Is.EqualTo(20));
        Assert.That(noRoom.Refusal.Have, Is.LessThan(10));
        // Thirty metres further from the end it is made.
        Assert.That(planner.ManualTurn(new ManualTurnRequest(planner.PointOn(5, 213, Along.AgainstTrack), 5, Along.AgainstTrack, 1, 1, TurnAsk.Ahead)).Path, Is.Not.Null);
    }

    [Test, Category("Corpus")] // the whole corpus: nightly, not in PR CI (Docs/CI.md)
    public void Manual_turns_on_the_corpus_keep_every_rule()
    {
        var cases = (from field in PlannerCorpus.Fields
                     from track in Enumerable.Range(0, field.Tracks.Count)
                     from rig in PlannerCorpus.Rigs
                     from hard in new[] { false, true }
                     select (field, track, rig, hard)).ToList();
        var all = new System.Collections.Concurrent.ConcurrentBag<(string Id, TurnAnswer Answer, Verdict? Verdict)>();
        Parallel.For(0, cases.Count, ci =>
        {
            if (ci % 8 != 0) return;
            var c = cases[ci];
            var inputs = PlannerCorpus.Inputs(c.field, c.track, c.rig, c.hard);
            var planner = TurnPlanner.Make(inputs);
            if (planner.PassRange is not { } range) return;
            var judge = new TurnJudge(inputs);
            int n = ci;
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var st in planner.Stretches(k))
                {
                    if (st.Low.Cause == EndCause.NoEnd || n++ % 5 != 0) continue;
                    // Somewhere along the stretch, either way, to either side, one or two passes over.
                    var way = n % 2 == 0 ? Along.WithTrack : Along.AgainstTrack;
                    int across = n % 3 == 0 ? -1 : 1, over = 1 + n % 2;
                    var tractor = planner.PointOn(k, st.From + st.Length * (0.1 + 0.8 * (n % 7) / 6.0), way);
                    var a = planner.ManualTurn(new ManualTurnRequest(tractor, k, way, across, over, TurnAsk.Ahead));
                    var v = a.Path == null ? null : judge.Judge(new JudgedTurn(a.Path, k, way, k + across * over, (Along)(-(int)way), tractor));
                    all.Add((F($"{c.field.Name}|{c.field.Tracks[c.track].Name}|{c.rig.Name}|{(c.hard ? "hard" : "soft")}: pass {k} {way} {across * over:+0;-0}"), a, v));
                }
        });
        var found = all.Where(s => s.Answer.Path != null).ToList();
        Console.WriteLine(F($"{all.Count} manual turns asked for, {found.Count} found"));
        foreach (var g in all.Where(s => s.Answer.Path == null).GroupBy(s => s.Answer.Refusal!.Reason).OrderByDescending(g => g.Count()))
            Console.WriteLine(F($"  no turn, {g.Key}: {g.Count()}"));
        var times = found.Select(s => s.Verdict!.TimesPlain).OrderBy(x => x).ToList();
        Console.WriteLine(F($"  times the plain turn: half under {times[times.Count / 2]:F2}, 90 % under {times[times.Count * 9 / 10]:F2}, the most {times[^1]:F2}"));
        var broken = found.Where(s => !s.Verdict!.Clean).Select(s => s.Id + ": " + s.Verdict).OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var b in broken.Take(10)) Console.WriteLine("  BREAKS " + b);
        Assert.That(found.Count, Is.GreaterThan(1500));
        Assert.That(broken, Is.Empty);
    }

    /// <summary>
    /// The turn is the end's, not the tractor's (Plans/UTURN_PLANNER_WIRING_PLAN.md, section 1). Asked with the
    /// tractor's pose, the search began its steps 2 m ahead of the tractor, so the places a turn could leave the pass
    /// moved with the tractor, and the answer with them: on Quinta Torta, pass -5 driven against the track onto pass
    /// -2's second stretch, a turn was found with the tractor 0, 0.5, 2, 2.5 and 4 m onto the stretch and "no turn was
    /// found in the time allowed" at 1, 1.5, 3, 3.5 and 6.5 m, and where the turn left the pass went round three places
    /// half a metre apart. On G03's neck every place gave a turn, of three lengths. Asked from anywhere before where
    /// it leaves, the turn is the same turn. (Quinta Torta's is a hard one to find: at pose 4,460 of the 5,000 of
    /// the time allowed, and at 6,088 with a bend beyond the plain turn's counted three times, where an asker gets
    /// "no turn was found in the time allowed" from every place alike and the filling finds it. It is asked here
    /// with twice the poses.)
    /// </summary>
    [TestCase("Quinta Torta|AB 0°|6m-r6|soft|alt1", -5, 0, Along.AgainstTrack, -2, 1, Along.WithTrack, 2 * SearchOptions.DefaultMaxPoses)]
    [TestCase("G03 neck|AB 12 deg|3m-r6|soft|snake", -17, 0, Along.WithTrack, -20, 1, Along.WithTrack, null)]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void The_turn_at_an_end_is_the_same_from_wherever_before_it_the_tractor_is(string id, int pass, int index, Along way, int toPass, int toIndex, Along landWay, int? poses)
    {
        var planner = TurnPlanner.Make(PlannerCorpus.Cases().Single(c => c.Id == id).Inputs);
        var from = planner.Stretches(pass)[index]; var to = planner.Stretches(toPass)[toIndex];
        int dir = (int)way;
        var ofTheEnd = planner.Turn(new TurnRequest(from.Id, way, to.Id, landWay, null, poses));
        Assert.That(ofTheEnd.Path, Is.Not.Null, () => $"no turn at this end: {ofTheEnd.Refusal?.Sentence()}");
        Assert.That(Math.Abs(ofTheEnd.LeavesAt - from.Entry(way)), Is.GreaterThan(10), "the turn leaves well into the stretch");

        int asked = 0;
        for (double on = 0; ; on += 0.5, asked++)
        {
            double notBefore = from.Entry(way) + dir * on;
            if ((ofTheEnd.LeavesAt - notBefore) * dir < 0) break;
            var a = planner.Turn(new TurnRequest(from.Id, way, to.Id, landWay, notBefore, poses));
            Assert.That(a.Path, Is.Not.Null, () => F($"{on:F1} m onto the stretch: {a.Refusal?.Sentence()}"));
            Assert.That((a.LeavesAt, a.LandsAt, a.Length, a.Path!.Count), Is.EqualTo((ofTheEnd.LeavesAt, ofTheEnd.LandsAt, ofTheEnd.Length, ofTheEnd.Path!.Count)),
                () => F($"{on:F1} m onto the stretch"));
        }
        Assert.That(asked, Is.GreaterThan(20));

        // Past where it leaves: another turn, leaving no earlier than asked, or none.
        double late = ofTheEnd.LeavesAt + dir * 1.0;
        var later = planner.Turn(new TurnRequest(from.Id, way, to.Id, landWay, late, poses));
        if (later.Path != null) Assert.That((later.LeavesAt - late) * dir, Is.GreaterThanOrEqualTo(0), "the later turn leaves no earlier than asked");
    }

    [Test]
    public void The_budget_is_what_the_Pi_searches_in_the_answer_time_allowed()
    {
        Assert.That(new SearchOptions().MaxPoses, Is.EqualTo((int)(SearchOptions.AnswerTime * SearchOptions.PiPosesPerSecond)));
        Assert.That(new SearchOptions().MaxPoses, Is.EqualTo(5000), "the budget the corpus was walked with");
        // A distance that depends on the answer time is what the tractor drives in it: 18 km/h is 5 m a second.
        Assert.That(SearchOptions.DrivenInAnswerTime(18 / 3.6), Is.EqualTo(5.0 * SearchOptions.AnswerTime).Within(1e-9));
        Assert.That(SearchOptions.DrivenInAnswerTime(-2.5), Is.EqualTo(2.5 * SearchOptions.AnswerTime).Within(1e-9), "reversing");
    }
}
