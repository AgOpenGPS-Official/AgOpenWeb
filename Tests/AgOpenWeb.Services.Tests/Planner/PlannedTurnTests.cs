// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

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
    /// completes (J6): the end of the pass just left is not judged there.
    /// </summary>
    [TestCase("G08 endbay|Curve wave|3m-r6|hard|alt1")]
    [TestCase("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1")]
    [TestCase("Olival|AB 159 deg|6m-r6|soft|normal")]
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
        Assert.That(rig.Turns.Select(t => t.NoticeAtCompletion).Where(n => n != null), Is.Empty, "nothing said as a turn completes");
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
}
