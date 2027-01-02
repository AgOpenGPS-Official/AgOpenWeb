// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Step 1.1 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the planner's contract, and the two tools every
/// later step is tested with, tried on turns worked out by hand.
/// </summary>
[TestFixture]
public class PlannerToolsTests
{
    private static readonly TurnMode Normal = new(TurnOrder.Normal);
    private static readonly StretchId First = new(0, 0);

    // ── The contract ────────────────────────────────────────────────────────────────────────────

    [TestCase(false)]
    [TestCase(true)]
    public void A_pass_lies_where_the_app_puts_it(bool noPassOffset)
    {
        var track = Models.Track.Track.FromABLine("AB", new Vec3(0, 0, 0), new Vec3(0, 100, 0));
        track.NoPassOffset = noPassOffset;
        var inputs = new RectanglePlanner().Inputs with
        {
            Track = new PlannerTrack(track.Points, NoPassOffset: noPassOffset, Nudge: 0.7),
            Rig = new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 6, 1.5, -1, 0, 0, 0), 5.8),
        };
        foreach (int pass in new[] { -7, -1, 0, 1, 12 })
        {
            Assert.That(inputs.PassOffset(pass), Is.EqualTo(PassGeometry.Offset(track, pass, 5.8, 0.7)).Within(1e-9), $"pass {pass}");
            foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                Assert.That(inputs.SteerOffset(pass, way),
                    Is.EqualTo(PassGeometry.Offset(track, pass, 5.8, 0.7, PassGeometry.ToolShift(1.5, way == Along.WithTrack))).Within(1e-9), $"pass {pass} {way}");
        }
    }

    [Test]
    public void Every_reason_for_no_turn_is_a_sentence_of_its_own()
    {
        var said = Enum.GetValues<RefusalReason>().Select(r => new TurnRefusal(r, 15, 20).Sentence()).ToList();
        Assert.That(said, Is.Unique);
        Assert.That(said, Has.All.EndsWith("."));
        Assert.That(said, Has.None.EqualTo("No turn."));
        Assert.That(new TurnRefusal(RefusalReason.NoRoomToLand, 15, 20).Sentence(), Does.Contain("15 m").And.Contain("20 m"));
    }

    // ── The judge ───────────────────────────────────────────────────────────────────────────────

    private static Verdict JudgeFirstTurn(RectanglePlanner planner, out TurnAnswer answer)
    {
        var pose = planner.PointOn(0, 50, Along.WithTrack);
        answer = planner.Turn(TurnAsk.From(planner, pose, First, Along.WithTrack, new StretchId(1, 0), Along.AgainstTrack));
        return new TurnJudge(planner.Inputs).Judge(new JudgedTurn(answer.Path!, 0, Along.WithTrack, 1, Along.AgainstTrack, pose));
    }

    [Test]
    public void A_half_circle_inside_the_field_breaks_no_rule()
    {
        var v = JudgeFirstTurn(new RectanglePlanner(), out var answer);
        Assert.That(v.Breaches, Is.Empty, v.ToString());
        Assert.That(v.Length, Is.EqualTo(Math.PI * 6).Within(0.5));
        Assert.That(v.PlainLength, Is.EqualTo(Math.PI * 6).Within(1e-6));
        Assert.That(v.MinFence, Is.EqualTo(2).Within(0.05));
        Assert.That(v.MinRadius, Is.EqualTo(6).Within(0.3));
        Assert.That(v.LandRoom, Is.GreaterThan(100));
        Assert.That(answer.Length, Is.EqualTo(v.Length).Within(0.5));
    }

    [TestCase(RectanglePlanner.Fault.OverTheFence, "LEAVES-FIELD")]
    [TestCase(RectanglePlanner.Fault.TooTight, "TIGHTER-THAN-RADIUS")]
    [TestCase(RectanglePlanner.Fault.LandsBeside, "LANDS-OFF-PASS")]
    public void A_turn_made_wrong_breaks_its_rule(RectanglePlanner.Fault fault, string rule)
    {
        var v = JudgeFirstTurn(new RectanglePlanner(fault: fault), out _);
        Assert.That(v.Breaches.Select(b => b.Rule), Does.Contain(rule), v.ToString());
    }

    [Test]
    public void Beside_a_hard_fence_the_implement_counts_and_beside_a_soft_one_it_does_not()
    {
        // 12 m of implement on a 6 m radius: its outer end swings 4 m past the tractor's line, over the fence 2 m away.
        var soft = JudgeFirstTurn(new RectanglePlanner(hard: false), out _);
        var hard = JudgeFirstTurn(new RectanglePlanner(hard: true), out _);
        Assert.That(soft.Breaches, Is.Empty, soft.ToString());
        Assert.That(hard.Breaches.Select(b => b.Rule), Is.EquivalentTo(new[] { "IMPLEMENT-OVER-HARD-FENCE" }), hard.ToString());
        Assert.That(hard.MinImplementFence, Is.LessThan(0));
        // A 3 m implement keeps its distance: 2 m set, the bar a metre behind the tractor.
        var narrow = JudgeFirstTurn(new RectanglePlanner(hard: true, toolWidth: 3), out _);
        Assert.That(narrow.Breaches.Select(b => b.Rule), Is.EquivalentTo(new[] { "IMPLEMENT-NEAR-HARD-FENCE" }), narrow.ToString());
    }

    [Test]
    public void An_obstacle_in_the_turn_is_seen_for_the_tractor_and_the_implement()
    {
        var planner = new RectanglePlanner(toolWidth: 3);
        var pose = planner.PointOn(0, 50, Along.WithTrack);
        var path = planner.Turn(TurnAsk.From(planner, pose, First, Along.WithTrack, new StretchId(1, 0), Along.AgainstTrack)).Path!;
        IReadOnlyList<Vec2> Pole(double e, double n) => new List<Vec2> { new(e - 0.5, n - 0.5), new(e + 0.5, n - 0.5), new(e + 0.5, n + 0.5), new(e - 0.5, n + 0.5) };
        Verdict With(double e, double n) => new TurnJudge(planner.Inputs with { Field = planner.Inputs.Field with { Obstacles = new[] { Pole(e, n) } } })
            .Judge(new JudgedTurn(path, 0, Along.WithTrack, 1, Along.AgainstTrack, pose));

        // The half circle's top is at (12, 198) on passes at 6 and 18 east.
        Assert.That(With(12, 198).Breaches.Select(b => b.Rule), Does.Contain("ON-OBSTACLE"));
        Assert.That(With(12, 196).Breaches.Select(b => b.Rule), Does.Contain("NEAR-OBSTACLE"));
        Assert.That(With(50, 100).Breaches, Is.Empty);
        // On the pass landed on, 30 m ahead of the landing: room to land, and no more than that.
        var ahead = With(18, 160);
        Assert.That(ahead.LandRoom, Is.EqualTo(192 - 160 - 0.5 - 2).Within(1.0));
        Assert.That(ahead.Breaches, Is.Empty, ahead.ToString());
        Assert.That(With(18, 180).Breaches.Select(b => b.Rule), Does.Contain("LANDS-WITHOUT-ROOM"));
    }

    /// <summary>2.6, from the corpus walk (G06 slant, one turn in six modes): the app drives the planner's path with a
    /// lead-out of up to 10 m along the pass landed on. Where that pass's line has a corner (11 degrees, near its end),
    /// the metre of the lead-out across it runs between the two headings, more than the leg's 3 degrees off either, and
    /// the judge took the landing to be at the corner: 4 m of room where the planner's path has 9.5. A lead-out along
    /// the pass is the leg.</summary>
    [Test]
    public void A_lead_out_over_a_corner_of_the_pass_is_the_leg_landed_on()
    {
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G06 slant|Curve wave|3m-r6|hard|normal");
        var planner = TurnPlanner.Make(c.Inputs);
        var judge = new TurnJudge(c.Inputs);
        var from = planner.Stretches(-51)[0];
        var to = planner.Stretches(-50)[0];
        var pose = planner.PointOn(-51, from.From + 7.0, Along.AgainstTrack);
        var answer = planner.Turn(TurnAsk.From(planner, pose, from.Id, Along.AgainstTrack, to.Id, Along.WithTrack));
        var runs = JudgedTurn.ShortRuns(from, Along.AgainstTrack, to, Along.WithTrack);
        var bare = judge.Judge(new JudgedTurn(answer.Path!, -51, Along.AgainstTrack, -50, Along.WithTrack, pose, runs));
        var path = answer.Path!.ToList();
        for (double d = 1; d <= Math.Min(10, to.To - answer.LandsAt); d += 1)
            path.Add(planner.PointOn(-50, answer.LandsAt + d, Along.WithTrack));
        var led = judge.Judge(new JudgedTurn(path, -51, Along.AgainstTrack, -50, Along.WithTrack, pose, runs));
        Assert.That(bare.Breaches, Is.Empty, bare.ToString());
        Assert.That(led.LandRoom, Is.EqualTo(bare.LandRoom).Within(0.5), led.ToString());
    }

    [Test]
    public void A_lead_out_ending_past_a_corner_of_the_pass_lands_along_it()
    {
        // G08: the lead-out on pass -15 ends a metre past a corner of 14 degrees in the pass's line. Its last step
        // runs between the line's headings either side of the corner, as the pass does.
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G08 endbay|Curve wave|6m-r6|hard|alt1");
        var planner = TurnPlanner.Make(c.Inputs);
        var judge = new TurnJudge(c.Inputs);
        var from = planner.Stretches(-17)[0];
        var to = planner.Stretches(-15)[0];
        var pose = planner.PointOn(-17, 445.6, Along.WithTrack);
        var answer = planner.Turn(TurnAsk.From(planner, pose, from.Id, Along.WithTrack, to.Id, Along.AgainstTrack));
        var runs = JudgedTurn.ShortRuns(from, Along.WithTrack, to, Along.AgainstTrack);
        var path = answer.Path!.ToList();
        for (double d = 1; d <= Math.Min(10, answer.LandsAt - to.From); d += 1)
            path.Add(planner.PointOn(-15, answer.LandsAt - d, Along.AgainstTrack));
        var led = judge.Judge(new JudgedTurn(path, -17, Along.WithTrack, -15, Along.AgainstTrack, pose, runs));
        Assert.That(led.LandOff, Is.LessThan(0.01), led.ToString());
        Assert.That(led.Breaches, Is.Empty, led.ToString());
    }

    [Test]
    public void A_pass_bending_tighter_than_the_radius_past_the_landing_is_not_the_turns_bend()
    {
        // G12 slant: the turn lands on pass -33 along it, with the set radius, where the pass itself then bends by
        // 37 degrees in 3 m (an inner offset of the wave). The lead-out follows the pass round it; the turn's own bend
        // is what lies between the two passes.
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G12 slant|Curve wave|6m-r6|hard|alt1");
        var planner = TurnPlanner.Make(c.Inputs);
        var judge = new TurnJudge(c.Inputs);
        var from = planner.Stretches(-35)[0];
        var to = planner.Stretches(-33)[0];
        var pose = planner.PointOn(-35, from.From + 7.2, Along.AgainstTrack);
        var answer = planner.Turn(TurnAsk.From(planner, pose, from.Id, Along.AgainstTrack, to.Id, Along.WithTrack));
        var runs = JudgedTurn.ShortRuns(from, Along.AgainstTrack, to, Along.WithTrack);
        var path = answer.Path!.ToList();
        for (double d = 1; d <= Math.Min(10, to.To - answer.LandsAt); d += 1)
            path.Add(planner.PointOn(-33, answer.LandsAt + d, Along.WithTrack));
        var led = judge.Judge(new JudgedTurn(path, -35, Along.AgainstTrack, -33, Along.WithTrack, pose, runs));
        Assert.That(led.Breaches, Is.Empty, led.ToString());
    }

    [Test]
    public void A_turn_from_the_very_end_of_a_pass_starts_on_it()
    {
        // G27 neck: pass 1's stretch runs to the end of its line, and the turn is planned there. The walk judges the
        // path from its first point ahead of the tractor (as the follower takes it up), half a metre past the line's
        // end, beside the line's end carried on by some centimetres only.
        // (The only turn from there comes round over the pass it left, which is no turn since; the judge's rule is
        // shown on a search that may curl and swing.)
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G27 neck|Curve wave|3m-r6|hard|snake");
        var inputs = c.Inputs with { Search = c.Inputs.Search with { Curls = true, MostSwingOut = 10 } };
        var planner = TurnPlanner.Make(inputs);
        var judge = new TurnJudge(inputs);
        var from = planner.Stretches(1)[0];
        var to = planner.Stretches(3)[0];
        var answer = planner.Turn(TurnAsk.From(planner, planner.PointOn(1, from.From + 3, Along.AgainstTrack), from.Id, Along.AgainstTrack, to.Id, Along.WithTrack));
        var pose = planner.PointOn(1, from.From, Along.AgainstTrack);
        var path = answer.Path!.SkipWhile(q => (q.Easting - pose.Easting) * Math.Sin(pose.Heading) + (q.Northing - pose.Northing) * Math.Cos(pose.Heading) < 0.25).ToList();
        var runs = JudgedTurn.ShortRuns(from, Along.AgainstTrack, to, Along.WithTrack);
        var v = judge.Judge(new JudgedTurn(path, 1, Along.AgainstTrack, 3, Along.WithTrack, pose, runs));
        Assert.That(judge.Line(1, Along.AgainstTrack).Project(path[0].Easting, path[0].Northing).S, Is.EqualTo(0), "the path starts past the line's end");
        Assert.That(v.Breaches.Select(b => b.Rule), Does.Not.Contain("STARTS-OFF-PASS"), v.ToString());
        // The same path a metre to the side starts beside the pass, past its end as well.
        var aside = path.Select(q => new Vec3(q.Easting + Math.Cos(pose.Heading), q.Northing - Math.Sin(pose.Heading), q.Heading)).ToList();
        var moved = judge.Judge(new JudgedTurn(aside, 1, Along.AgainstTrack, 3, Along.WithTrack, pose, runs));
        Assert.That(moved.Breaches.Select(b => b.Rule), Does.Contain("STARTS-OFF-PASS"), moved.ToString());
    }

    [Test]
    public void In_a_gap_the_walk_is_on_no_stretch()
    {
        // Tapada da Casa: pass 92's first stretch is 0.7 m, an obstacle crosses the pass after it, and the next stretch
        // begins 86 m on. The walk's operator, told there is no turn, takes over at once off every stretch; in the gap
        // it waited for the end of the stretch ahead, and drove onto the obstacle. Nor is the gap that stretch's ground.
        var c = PlannerCorpus.Cases().Single(x => x.Id == "Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|soft|skip1");
        var table = TurnPlanner.Make(c.Inputs);
        var next = table.Stretches(92)[1];
        var gap = table.PointOn(92, next.Entry(Along.WithTrack) - 40, Along.WithTrack);
        var inside = table.PointOn(92, next.Entry(Along.WithTrack) + 40, Along.WithTrack);
        Assert.That(PipelineWalk.StretchAt(table, 92, Along.WithTrack, gap.Easting, gap.Northing, onIt: true), Is.Null);
        Assert.That(PipelineWalk.StretchAt(table, 92, Along.WithTrack, gap.Easting, gap.Northing, onIt: false)?.Id, Is.EqualTo(next.Id));
        Assert.That(PipelineWalk.StretchAt(table, 92, Along.WithTrack, inside.Easting, inside.Northing, onIt: true)?.Id, Is.EqualTo(next.Id));
    }

    [Test]
    public void A_path_that_turns_back_or_starts_behind_the_tractor_is_seen()
    {
        var planner = new RectanglePlanner();
        var pose = planner.PointOn(0, 50, Along.WithTrack);
        var path = planner.Turn(TurnAsk.From(planner, pose, First, Along.WithTrack, new StretchId(1, 0), Along.AgainstTrack)).Path!.ToList();
        var judge = new TurnJudge(planner.Inputs);
        var ahead = planner.PointOn(0, 80, Along.WithTrack);
        Assert.That(judge.Judge(new JudgedTurn(path, 0, Along.WithTrack, 1, Along.AgainstTrack, ahead)).Breaches.Select(b => b.Rule), Does.Contain("STARTS-BEHIND"));
        path.Insert(10, path[8]);
        Assert.That(judge.Judge(new JudgedTurn(path, 0, Along.WithTrack, 1, Along.AgainstTrack, pose)).Breaches.Select(b => b.Rule), Does.Contain("REVERSES"));
        Assert.That(judge.Judge(new JudgedTurn(path, 0, Along.WithTrack, 1, Along.WithTrack, pose)).Breaches.Select(b => b.Rule), Does.Contain("LANDS-ACROSS"));
    }

    [Test]
    public void The_plain_turn_is_a_half_circle_or_the_loop_of_three_arcs()
    {
        Assert.That(TurnJudge.PlainTurnLength(6, 12), Is.EqualTo(Math.PI * 6).Within(1e-9));
        Assert.That(TurnJudge.PlainTurnLength(6, 30), Is.EqualTo(Math.PI * 6 + 18).Within(1e-9));
        Assert.That(TurnJudge.PlainTurnLength(6, 0), Is.EqualTo(7 * Math.PI / 3 * 6).Within(1e-9));
        Assert.That(TurnJudge.PlainTurnLength(6, 3), Is.InRange(Math.PI * 6, 7 * Math.PI / 3 * 6));
    }

    // ── The plain walk ──────────────────────────────────────────────────────────────────────────

    // ── The comparison of the two walks ─────────────────────────────────────────────────────────

    [Test]
    public void A_step_parting_where_the_app_was_refused_the_plain_walks_turn_is_explained()
    {
        // The app asks one stretch a fix: the plain walk's turn was asked from further on than the plain walk asked it,
        // and refused. The app's own refusal says so.
        var planner = new RectanglePlanner();
        var plain = PlainWalk.Run(planner, First, Along.WithTrack, Normal);
        var step = plain.Steps[0];
        var piped = new PipelineWalkResult();
        piped.Steps.Add(new WalkStep(step.From, step.Way, new StretchId(1, 0), Along.WithTrack, true, "told"));
        var at = planner.PointOn(0, 190, Along.WithTrack);
        piped.Refused[0] = new() { (step.To!.Value.ToString(), at, "The tractor is too near the end of the pass to start the turn.") };
        var d = WalkComparison.First(planner, plain, piped);
        Assert.That(d?.Explained, Does.StartWith("the app asked the plain walk's turn"), d?.ToString());
    }

    [Test]
    public void A_step_parting_where_the_plain_walk_was_refused_the_apps_turn_is_explained()
    {
        // The app turned onto a stretch the plain walk, asking from where it was, was refused.
        var planner = new RectanglePlanner();
        var plain = PlainWalk.Run(planner, First, Along.WithTrack, Normal);
        var step = plain.Steps[0];
        var piped = new PipelineWalkResult();
        piped.Steps.Add(new WalkStep(step.From, step.Way, new StretchId(2, 0), Along.AgainstTrack, false));
        var d = WalkComparison.First(planner, plain, piped);
        Assert.That(d?.Explained, Does.StartWith("the plain walk was refused the app's turn"), d?.ToString());
        // Not when the plain walk had the app's turn too: that is a difference to look at.
        var same = new PipelineWalkResult();
        same.Steps.Add(new WalkStep(step.From, step.Way, step.To, Along.WithTrack, false));
        Assert.That(WalkComparison.First(planner, plain, same)?.Explained, Is.Null);
    }

    [Test]
    public void Both_walks_going_by_hand_to_the_same_stretch_another_way_is_explained()
    {
        // The plain walk takes over at the stretch's end, the app's operator where it was told or AutoSteer went off:
        // from another place the nearer end of the stretch gone to may be the other one.
        var planner = new RectanglePlanner();
        var plain = new WalkResult();
        plain.Steps.Add(new WalkStep(First, Along.WithTrack, new StretchId(1, 0), Along.AgainstTrack, true, "no turn"));
        var piped = new PipelineWalkResult();
        piped.Steps.Add(new WalkStep(First, Along.WithTrack, new StretchId(1, 0), Along.WithTrack, true, "told"));
        var d = WalkComparison.First(planner, plain, piped);
        Assert.That(d?.Explained, Does.StartWith("both by hand from pass 0"), d?.ToString());
        // To another stretch too: the nearest stretch to go on from is another from another place (G27 neck: told past the
        // end, the app's operator took over beyond the stretch's exit and went to pass 19, the plain walk to 18).
        var other = new PipelineWalkResult();
        other.Steps.Add(new WalkStep(First, Along.WithTrack, new StretchId(2, 0), Along.WithTrack, true, "told"));
        Assert.That(WalkComparison.First(planner, plain, other)?.Explained, Does.StartWith("both by hand from pass 0"));
        // Not when the app turned: that is the app's.
        var turned = new PipelineWalkResult();
        turned.Steps.Add(new WalkStep(First, Along.WithTrack, new StretchId(2, 0), Along.WithTrack, false));
        Assert.That(WalkComparison.First(planner, plain, turned)?.Explained, Is.Not.StartWith("both by hand"));
    }

    [Test]
    public void The_walks_start_on_a_stretch_with_room_to_drive()
    {
        // G25 tip: the lowest pass's first stretch is 0.3 m at the field's tip. Put there, the tractor is off it at once,
        // and the app's guidance, looking ahead, takes pass -57: the two walks parted at their first step over the start.
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G25 tip|Curve wave|3m-r6|soft|normal");
        var table = TurnPlanner.Make(c.Inputs);
        var start = PipelineWalkTests.WalkStart(table);
        Assert.That(start?.Length, Is.GreaterThanOrEqualTo(table.Inputs.Settings.LandingRoom), start?.Id.ToString());
    }

    [Test]
    public void The_apps_guidance_taking_another_pass_where_the_tractor_was_put_is_explained()
    {
        // G26 endbay: put on pass -69, 205.5 m from a wavy reference curve, the tractor is 204 m from its nearest part,
        // and the app's guidance, picking the pass from that, takes -68. The plain walk has no guidance.
        var planner = new RectanglePlanner();
        var plain = new WalkResult();
        plain.Steps.Add(new WalkStep(First, Along.WithTrack, new StretchId(1, 0), Along.AgainstTrack, false));
        var piped = new PipelineWalkResult();
        piped.Steps.Add(new WalkStep(new StretchId(1, 0), Along.WithTrack, new StretchId(2, 0), Along.AgainstTrack, false));
        var d = WalkComparison.First(planner, plain, piped);
        Assert.That(d?.Explained, Does.StartWith("put on pass 0, the app's guidance took pass 1"), d?.ToString());
        // After a turn the app is where it landed: another pass there is a difference to look at.
        plain.Steps.Insert(0, new WalkStep(new StretchId(3, 0), Along.AgainstTrack, First, Along.WithTrack, false));
        piped.Steps.Insert(0, plain.Steps[0]);
        Assert.That(WalkComparison.First(planner, plain, piped)?.Explained, Is.Null);
    }

    [Test]
    public void The_walk_works_a_rectangle_pass_by_pass_and_says_how_it_ended()
    {
        var planner = new RectanglePlanner();   // 100 m wide, passes 12 m apart: passes 0 to 7
        var res = PlainWalk.Run(planner, First, Along.WithTrack, Normal);
        Assert.That(res.Faults, Is.Empty, string.Join("; ", res.Faults));
        Assert.That(res.Breaches, Is.Empty);
        Assert.That(res.Turns, Has.Count.EqualTo(7));
        Assert.That(res.Worked.Select(w => w.Stretch.Pass), Is.EqualTo(Enumerable.Range(0, 8)));
        Assert.That(res.Unworked, Is.Empty);
        Assert.That(res.End, Is.EqualTo("the field is done"));
        // Each pass is driven from where the turn lands to where the next leaves: its length less a radius at each end.
        Assert.That(res.Worked[3].Metres, Is.EqualTo(196 - 12).Within(0.01));
    }

    [Test]
    public void After_a_move_by_hand_the_walk_works_to_the_side_with_ground_left()
    {
        // G05 blob, skip 1: at the top of the field (pass 41) the walk goes on by hand to pass 40, with nothing left
        // above it. The operator (as the pipeline walk's) points the U-turn arrow down from there; the plain walk kept
        // working up, and from pass 34 went back up to pass 36's second stretch where the app went on down to 32.
        var c = PlannerCorpus.Cases().Single(x => x.Id == "G05 blob|AB 69 deg|3m-r6|soft|skip1");
        var table = TurnPlanner.Make(c.Inputs);
        var plain = PlainWalk.Run(table, table.Stretches(table.PassRange!.Value.Lowest)[0].Id, Along.WithTrack, c.Mode, across: +1, byHand: true);
        int at = plain.Steps.FindIndex(st => st.ByHand && st.From == new StretchId(41, 0));
        Assume.That(at, Is.GreaterThan(0), "the move by hand from pass 41");
        var from34 = plain.Steps.Skip(at).First(st => !st.ByHand && st.From == new StretchId(34, 0));
        Assert.That(from34.To, Is.EqualTo(new StretchId(32, 0)), from34.ToString());
    }

    [Test]
    public void The_same_walk_twice_is_the_same_walk()
    {
        var a = PlainWalk.Run(new RectanglePlanner(), First, Along.WithTrack, Normal);
        var b = PlainWalk.Run(new RectanglePlanner(), First, Along.WithTrack, Normal);
        Assert.That(b.Turns.Select(t => string.Join(" ", t.Answer.Path!.Select(p => $"{p.Easting:R},{p.Northing:R}"))),
            Is.EqualTo(a.Turns.Select(t => string.Join(" ", t.Answer.Path!.Select(p => $"{p.Easting:R},{p.Northing:R}")))));
    }

    [Test]
    public void A_walk_that_ends_early_gives_every_stretch_left_its_reason()
    {
        // From pass 3 towards pass 0: passes 4 to 7 are never asked for.
        var res = PlainWalk.Run(new RectanglePlanner(), new StretchId(3, 0), Along.WithTrack, Normal, across: -1);
        Assert.That(res.Worked.Select(w => w.Stretch.Pass), Is.EqualTo(new[] { 3, 2, 1, 0 }));
        Assert.That(res.End, Is.EqualTo("the mode's next pass is not in the field"));
        Assert.That(res.Unworked.Select(u => u.Stretch.Pass), Is.EqualTo(new[] { 4, 5, 6, 7 }));
        Assert.That(res.Unworked.Select(u => u.Reason), Has.All.EqualTo("never asked for: the mode's next pass is not in the field"));
    }

    [Test]
    public void With_no_turn_the_walk_goes_on_by_hand_and_the_field_gets_worked()
    {
        var res = PlainWalk.Run(new RectanglePlanner(), new StretchId(3, 0), Along.WithTrack, Normal, across: -1, byHand: true);
        Assert.That(res.Worked.Select(w => w.Stretch.Pass), Is.EqualTo(new[] { 3, 2, 1, 0, 4, 5, 6, 7 }));
        Assert.That(res.HandMoves, Has.Count.EqualTo(1));
        Assert.That(res.HandMoves[0], Is.EqualTo((new StretchId(0, 0), new StretchId(4, 0), "the mode's next pass is not in the field")));
        Assert.That(res.Unworked, Is.Empty);
        Assert.That(res.End, Is.EqualTo("the field is done"));
        Assert.That(res.Faults, Is.Empty, string.Join("; ", res.Faults));
        // What the planner worked before anyone drove by hand, and what was worked in all.
        Assert.That(res.MetresBeforeHand, Is.LessThan(res.Metres * 0.55).And.GreaterThan(res.Metres * 0.45));
    }

    [Test]
    public void The_walk_carries_the_judges_breaches_and_finds_what_the_judge_cannot()
    {
        var bad = PlainWalk.Run(new RectanglePlanner(fault: RectanglePlanner.Fault.OverTheFence), First, Along.WithTrack, Normal);
        Assert.That(bad.Breaches.Select(b => b.Rule).Distinct(), Does.Contain("LEAVES-FIELD"));
        Assert.That(bad.Turns, Has.Count.EqualTo(7), "the walk goes on: every turn is judged");

        var lied = PlainWalk.Run(new RectanglePlanner(fault: RectanglePlanner.Fault.WrongLength), First, Along.WithTrack, Normal);
        Assert.That(lied.Breaches, Is.Empty);
        Assert.That(lied.Faults, Has.Count.EqualTo(7));
        Assert.That(lied.Faults[0], Does.Contain("the answer says 49 m, the path measures 19 m"));
    }
}
