// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Step 2.3b of Plans/UTURN_PLANNER_BUILD_PLAN.md: the automatic turns planned by the search planner, in the app's own
/// pipeline (<see cref="PlannedTurnRig"/>). The spike's findings the plan put here (the first turn's side on Olival from
/// pass -6, a job started in the notch of Quinta Torta, J5, and nothing judged in the fix a turn completes, J6), and
/// what the first walks through the pipeline found: a turn completed with the tractor still turning, and a pass end
/// with no turn not told after a move by hand.
/// </summary>
[TestFixture]
public class PlannedTurnTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    private static int? Landing(PlannedTurnRig rig) => rig.Last?.YouTurn?.ReturnPassTargetPath;

    [TestCase(Along.WithTrack)]
    [TestCase(Along.AgainstTrack)]
    public void The_first_turn_from_Olival_pass_minus_6_goes_to_the_side_with_ground(Along way)
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var planner = rig.Planner!;
        // The pass's last stretch the way driven: its end is the fence, where the first U-turn is (an end at an
        // obstacle goes on along the same pass past it).
        var all = planner.Stretches(-6);
        var start = way == Along.WithTrack ? all[^1] : all[0];
        Assume.That(start.EndAhead(way).Cause, Is.EqualTo(EndCause.Fence));
        var side = planner.FirstTurnSide(start.Id, way, new TurnMode(TurnOrder.Normal));
        Assume.That(side.Across, Is.Not.Zero, "pass -6 has ground on one side at least");

        rig.PutOn(-6, start.Entry(way) + (int)way * 5, way);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 } || r.YouTurnNotice != null, 4000), Is.True, "a turn or a word before the end");
        Assert.That(rig.Notices, Is.Empty, "no refusal: the side chosen has ground");
        Assert.That(Landing(rig), Is.EqualTo(-6 + side.Across), "the side the planner gives the first turn");
    }

    [Test]
    public void A_job_started_in_the_notch_of_Quinta_Torta_plans_the_turn_at_the_end_of_the_stretch_ahead()
    {
        using var rig = new PlannedTurnRig(Case("Quinta Torta|AB 0°|6m-r6|soft|normal"));
        var stretches = rig.Planner!.Stretches(-28);
        Assume.That(stretches, Has.Count.GreaterThanOrEqualTo(2));
        var (before, ahead) = (stretches[0], stretches[1]);
        Assume.That(ahead.From - before.To, Is.GreaterThan(60), "a notch outside the fence between the two stretches");

        // In the notch, outside the fence, driving onto the second stretch (J5).
        rig.PutOn(-28, (before.To + ahead.From) / 2, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 } || r.YouTurnNotice != null, 6000), Is.True);
        Assert.That(rig.Notices, Is.Empty, "the end ahead is planned for, not refused as behind");
        Assert.That(rig.Last!.YouTurn!.IsExecuting, Is.False, "planned before the tractor reaches the end ahead");
    }

    /// <summary>
    /// The planner's path ends where it joins the next pass. The follower cuts its last bend, and the way the new pass
    /// is driven is read from the tractor's heading on the next fix: completed too early, the tractor drove its new
    /// pass the wrong way (G08, a 3 m rig on a curve, in the first walks). And nothing is said in the fix a turn
    /// completes of the pass just left (J6): its end is not judged there. What lies ahead may be told there: that
    /// the turn went to a pass further on than the next (#1085, told when the planner has said what would have given
    /// that turn), and that the planner has answered that the end the turn leads to has none.
    /// </summary>
    [TestCase("G08 endbay|Curve wave|3m-r6|hard|alt1")]
    [TestCase("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1")]
    [TestCase("Olival|AB 159 deg|6m-r6|soft|normal")]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void A_planner_turn_ends_with_the_tractor_on_its_new_pass_driving_the_way_the_turn_landed(string id)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var planner = rig.Planner!;
        // The longest stretch of the lowest passes, the work going up from it.
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        for (int i = 0; i < 200_000 && rig.Turns.Count < 25; i++)
        {
            var r = rig.Fix();
            if (!rig.AutoSteerOn || (r.YouTurn?.IsExecuting != true && rig.FenceDistance < -5)) break;
        }

        Assert.That(rig.Turns, Has.Count.GreaterThanOrEqualTo(5), "turns driven");
        foreach (var t in rig.Turns.Where(t => t.PassHeadingAfter != null))
            Assert.That(PlannedTurnRig.AngleBetween(t.PathEndHeading, t.PassHeadingAfter!.Value) * 180 / Math.PI, Is.LessThan(30),
                $"pass {t.From} to {t.To}: the path ends one way, the guidance drives the pass another");
        Assert.That(rig.Turns.Where(t => t.NoticeAtCompletion is { } said && !said.StartsWith("No U-turn onto the next pass:", StringComparison.Ordinal) && !t.NoTurnAheadAtCompletion)
            .Select(t => $"pass {t.From} to {t.To}: {t.NoticeAtCompletion}"), Is.Empty, "nothing said of the pass just left as a turn completes");
    }

    /// <summary>
    /// The planner keeps the turns of its stretch ends and fills them in ahead, so the end a turn leads to has its
    /// answer on the fix the turn lands. Searched only when the turn landed, with answers that take a second and a
    /// half (a slow search on the Pi), the tractor was 4 m (9 km/h) or 8 m (18 km/h) along its new pass before it
    /// had a turn or was told there was none: at 18 km/h a tenth of the moves by hand were ends passed before they
    /// were answered.
    /// </summary>
    [TestCase("Olival|AB 159 deg|6m-r6|soft|normal")]
    [TestCase("Olival|AB 159 deg|6m-r6|soft|skip1")]
    [Category("Corpus")] // a whole field of the corpus: nightly, not in PR CI (Docs/CI.md)
    public void The_end_a_turn_leads_to_has_its_answer_when_the_turn_lands(string id)
    {
        using var rig = new PlannedTurnRig(Case(id), fixesToAnswer: 15, fillPosesPerFix: 800);
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        for (int i = 0; i < 200_000 && rig.Turns.Count < 10; i++)
        {
            var r = rig.Fix();
            if (!rig.AutoSteerOn || (r.YouTurn?.IsExecuting != true && rig.FenceDistance < -5)) break;
        }

        Assert.That(rig.Turns, Has.Count.GreaterThanOrEqualTo(5), "turns driven");
        Assert.That(rig.Turns.Where(t => !t.EndAnsweredAtCompletion).Select(t => $"pass {t.From} to {t.To}"), Is.Empty,
            "turns that landed with the end ahead still to be answered");
    }

    /// <summary>
    /// A pass with no turn at its end is told while the turn onto it is still driven, with the reason (the maintainer,
    /// 2026-12-09: told early it is no surprise, and there is time to read why). Told only on the pass itself, a
    /// short one left the operator a second or two.
    /// </summary>
    [Test]
    public void A_pass_with_no_turn_at_its_end_is_told_while_the_turn_onto_it_is_driven()
    {
        using var rig = new PlannedTurnRig(Case("Tapada da Casa|1 Principal AB 162 deg|6m-r6|hard|normal"));
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        int ahead = 0, onThePass = 0, notices = 0;
        bool toldInTurn = false;
        // The first end with no turn is after 143 turns (it was within 40 until a far turn was found in the time allowed).
        for (int i = 0; i < 400_000 && rig.Turns.Count < 200 && onThePass == 0; i++)
        {
            int turns = rig.Turns.Count;
            var r = rig.Fix();
            if (!rig.AutoSteerOn || (r.YouTurn?.IsExecuting != true && rig.FenceDistance < -5)) break;
            for (; notices < rig.Notices.Count; notices++)
            {
                string text = rig.Notices[notices].Text;
                if (text.StartsWith("No U-turn at the end of the next pass")) { ahead++; toldInTurn = r.YouTurn?.IsExecuting == true; }
                // Not a pass passed over: that end has a turn, to a pass further on.
                else if (text.StartsWith("No U-turn") && !text.StartsWith("No U-turn onto the next pass")) onThePass++;
            }
        }
        Assert.That(onThePass, Is.EqualTo(1), "a pass with no turn at its end was reached: " + string.Join(" | ", rig.Notices.Select(n => n.Text)));
        Assert.That(ahead, Is.EqualTo(1), "and was told ahead: " + string.Join(" | ", rig.Notices.Select(n => n.Text)));
        Assert.That(toldInTurn, Is.True, "while the turn onto it was driven");
    }

    /// <summary>The present method sounds "no U-turn" once until a turn is built. After a move by hand onto another
    /// pass with no turn either the operator heard nothing (I00 in the first walks): each end is told.</summary>
    [Test]
    public void Each_pass_end_with_no_turn_is_told_also_after_a_move_by_hand()
    {
        using var rig = new PlannedTurnRig(Case("I00 slant|AB 173 deg|6m-r6|soft|normal"));
        var planner = rig.Planner!;
        int highest = planner.PassRange!.Value.Highest;
        int told = 0;
        foreach (int pass in new[] { highest - 1, highest })
        foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
        {
            var s = planner.Stretches(pass)[0];
            int before = rig.Notices.Count;
            rig.PutOn(pass, s.Entry(way) + (int)way * 1, way);
            bool turn = false;
            rig.DriveUntil(r =>
            {
                turn |= r.YouTurn?.TurnPath is { Count: > 2 };
                return turn || rig.Notices.Count > before || rig.FenceDistance < -2;
            }, 6000);
            if (turn) continue; // this end has a turn
            Assert.That(rig.Notices.Count, Is.GreaterThan(before), $"pass {pass} {way}: no turn, and the operator is told");
            told++;
        }
        Assert.That(told, Is.GreaterThanOrEqualTo(2), "at least two ends without a turn, one after the other");
    }

    /// <summary>2.5: Max Turn Length is the operator's setting. A turn longer than it is not made, and the operator is
    /// told the length the turn needs and the setting, so the setting is raised or the end driven by hand.</summary>
    [Test]
    public void A_turn_longer_than_the_operators_Max_Turn_Length_is_refused_naming_the_setting()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"), configure: c => c.Guidance.MaxTurnLength = 12);
        Assert.That(rig.Planner!.Inputs.Settings.MaxTurnLength, Is.EqualTo(12), "the setting is the planner's");
        var all = rig.Planner.Stretches(-6);
        var start = all[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 } || r.YouTurnNotice != null, 4000), Is.True);
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains("Max Turn Length is 12 m"),
            () => $"notices: [{string.Join(" | ", rig.Notices.Select(n => n.Text))}]; turn path {rig.Last?.YouTurn?.TurnPath?.Count}, executing {rig.Last?.YouTurn?.IsExecuting}, notice now '{rig.Last?.YouTurnNotice}'");
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Null, "no turn made");
    }

    /// <summary>2.5c: AutoSteer engaged past where a stretch of the pass ends, the fence or an obstacle ahead (a move by
    /// hand in the walks: on G13 past pass 70's last half metre, 2 m from the fence; on Tapada in the gap pass 92's
    /// first stretch leaves at an obstacle, with the next stretch's turn planned 205 m on). No end was asked, so the
    /// operator heard nothing and drove on. The end behind the tractor is told, once.</summary>
    [TestCase("G13 tip|Curve wave|3m-r6|soft|alt1", 70, Along.AgainstTrack, false, "boundary")]
    [TestCase("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1", 92, Along.WithTrack, true, "obstacle")]
    public void AutoSteer_engaged_past_the_end_of_a_stretch_is_told(string id, int pass, Along way, bool arrowLeft, string ahead)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var all = rig.Planner!.Stretches(pass);
        var first = way == Along.WithTrack ? all[0] : all[^1];
        rig.PutOn(pass, first.Entry(way) + (int)way * 1, way, arrowLeft);
        Assert.That(rig.Planner.Locate(rig.Position, pass, way).Kind, Is.Not.EqualTo(PlaceKind.OnStretch), "the tractor starts past the stretch");
        rig.DriveUntil(r => r.YouTurnNotice != null || rig.FenceDistance < 0, 40);
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains("past the end").And.Some.Contains(ahead),
            () => $"notices: [{string.Join(" | ", rig.Notices.Select(n => n.Text))}]");
        int told = rig.Notices.Count;
        rig.DriveUntil(_ => false, 20);
        Assert.That(rig.Notices, Has.Count.EqualTo(told), "told once");
    }

    /// <summary>2.6, from the corpus walk (G25's tip, 56 moves by hand with nothing said): on a curve a pass far
    /// from the reference curve runs another way than the curve's nearest point (pass -28 at 187 degrees, the curve
    /// 164 m away at 161). The tractor was taken as not aligned with the track, so on AutoSteer no end was asked
    /// and nothing told: it drove out of the field. Each end is asked, or told, on such a pass too.</summary>
    [TestCase("G25 tip|Curve wave|6m-r6|hard|normal", -28)]
    [TestCase("G25 tip|Curve wave|6m-r6|hard|normal", -29)]
    public void A_pass_running_another_way_than_the_reference_curve_is_planned(string id, int pass)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var first = rig.Planner!.Stretches(pass)[0];
        rig.PutOn(pass, first.Entry(Along.WithTrack) + 1, Along.WithTrack);
        rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 } || r.YouTurnNotice != null || rig.FenceDistance < 0, 400);
        Assert.That(rig.Last!.YouTurn?.TurnPath is { Count: > 2 } || rig.Notices.Count > 0, Is.True,
            () => $"neither a turn nor a word before the fence (fence distance {rig.FenceDistance:F1} m)");
    }

    /// <summary>2.6, from the corpus walk (G33 neck, the one drive-out with nothing said left after the pass's heading):
    /// AutoSteer engaged on pass -8 (the guidance's pick where the walk put the tractor on pass -7's 3.5 m stretch),
    /// before pass -8's first stretch, which lies beyond the neck: the pass leaves the field on the way. Taken as driving
    /// in from the headland, and 20 to 23 degrees off the pass (out of the alignment tolerance), nothing was told. The
    /// way the tractor goes on AutoSteer is enough: the operator is told the pass leaves the field ahead.</summary>
    [Test]
    public void A_pass_leaving_the_field_before_its_first_stretch_is_told()
    {
        using var rig = new PlannedTurnRig(Case("G33 neck|Curve wave|3m-r6|soft|snake"));
        var on = rig.Planner!.Stretches(-7)[0];
        rig.PutAt(-8, rig.Planner.PointOn(-7, on.Entry(Along.WithTrack) + 1, Along.WithTrack));
        rig.DriveUntil(r => r.YouTurnNotice != null || rig.FenceDistance < 0, 200);
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains("leaves the field ahead"),
            () => $"fence distance {rig.FenceDistance:F1} m, notices: [{string.Join(" | ", rig.Notices.Select(n => n.Text))}]");
    }

    /// <summary>2.6, from the corpus walk (Tapada da Casa and 32 more fields: the tractor drove onto an obstacle or out of
    /// the field on AutoSteer): put a metre into a short stretch, the tractor was past its end before every turn from it
    /// was asked. The end was settled there with "take over manually at the end of this pass", which was behind the
    /// tractor, and an obstacle a few metres ahead. Past the end, in a gap the obstacle crosses, the operator is told
    /// that the tractor is past the end, at the obstacle. (The planner's worker is held here: with every turn asked at
    /// once and answered on the fix, the end is settled while the tractor is still on the stretch.)</summary>
    [Test]
    public void An_end_settled_once_past_it_in_front_of_an_obstacle_says_so()
    {
        using var rig = new PlannedTurnRig(Case("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|soft|skip1"), inline: false);
        var on = rig.Planner!.Stretches(92)[0];
        Assume.That(on.EndAhead(Along.WithTrack).Cause, Is.EqualTo(EndCause.Obstacle));
        rig.Service.HoldWorker();
        try
        {
            rig.PutAt(92, rig.Planner.PointOn(92, on.Entry(Along.WithTrack) + 0.1, Along.WithTrack));
            rig.DriveUntil(r => r.YouTurnNotice != null || rig.ObstacleDistance < 0, 200);
        }
        finally { rig.Service.ReleaseWorker(); }
        Assert.That(rig.ObstacleDistance, Is.GreaterThan(0), "told before the obstacle");
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains("past the end of this pass, at an obstacle"),
            () => $"stretch {on.From:F1} to {on.To:F1}, obstacle distance {rig.ObstacleDistance:F1} m, notices: [{string.Join(" | ", rig.Notices.Select(n => n.Text))}]");
    }

    /// <summary>2.6, from the corpus walk (Quinta Torta, six drive-outs with nothing said): put on pass 60's 12 m
    /// stretch at the bend, the guidance took pass 61, which has no stretch (it is only in the headland). Nothing was
    /// asked or told, and the tractor drove out of the field on AutoSteer. A pass with no stretch is told, once.</summary>
    [Test]
    public void AutoSteer_on_a_pass_with_no_stretch_is_told()
    {
        using var rig = new PlannedTurnRig(Case("Quinta Torta|Curve|3m-r6|hard|normal"));
        var on = rig.Planner!.Stretches(60)[0];
        Assume.That(rig.Planner.Stretches(61), Is.Empty);
        rig.PutAt(61, rig.Planner.PointOn(60, on.Entry(Along.AgainstTrack) - 1, Along.AgainstTrack));
        rig.DriveUntil(r => r.YouTurnNotice != null || rig.FenceDistance < 0, 200);
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains("not in the field"),
            () => $"fence distance {rig.FenceDistance:F1} m, notices: [{string.Join(" | ", rig.Notices.Select(n => n.Text))}]");
        int told = rig.Notices.Count;
        rig.DriveUntil(_ => false, 20);
        Assert.That(rig.Notices, Has.Count.EqualTo(told), "told once");
    }

    /// <summary>The pass's heading is the planner's only where the planner has the pass: on AutoSteer forty passes
    /// out beyond the last pass with ground in the field, where it has no line, the tick goes on (the track's
    /// heading is taken).</summary>
    [Test]
    public void AutoSteer_on_a_pass_the_planner_has_no_line_for_goes_on()
    {
        using var rig = new PlannedTurnRig(Case("Baetas|1 Principal AB 8 deg|3m-r6|soft|normal"));
        int last = rig.Planner!.PassRange!.Value.Highest;
        var s = rig.Planner.Stretches(last)[0];
        double mid = (s.From + s.To) / 2;
        var a = rig.Planner.PointOn(last, mid, Along.WithTrack);
        var b = rig.Planner.PointOn(last - 1, mid, Along.WithTrack);
        var far = new Vec3(a.Easting + 40 * (a.Easting - b.Easting), a.Northing + 40 * (a.Northing - b.Northing), a.Heading);
        rig.PutAt(last + 40, far);
        rig.DriveUntil(_ => false, 20);
        Assert.That(rig.CycleErrors, Is.Empty, () => string.Join("\n", rig.CycleErrors.Select(e => e.Message)));
    }

    /// <summary>2.5c: an end told with no turn, then AutoSteer off (the operator takes over: round an obstacle on
    /// Quinta Torta in the walks) and on again: the end is asked again, and told again if there is still no turn.
    /// Before, the end stayed told and the operator heard nothing on the way to it.</summary>
    [Test]
    public void An_end_told_is_told_again_after_AutoSteer_is_engaged_again()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"), configure: c => c.Guidance.MaxTurnLength = 12);
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurnNotice != null, 4000), Is.True, "told: no turn within Max Turn Length");
        int told = rig.Notices.Count;
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurnNotice != null, 400), Is.True, "told again");
        Assert.That(rig.Notices, Has.Count.EqualTo(told + 1));
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Null, "still no turn");
    }
}
