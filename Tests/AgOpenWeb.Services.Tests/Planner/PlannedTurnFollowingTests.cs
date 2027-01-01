// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Step 2.4 of Plans/UTURN_PLANNER_BUILD_PLAN.md: following a planner turn, which may go over its own line (1.6), in
/// the app's own pipeline (<see cref="PlannedTurnRig"/>). The spike's follower kept how far along a turn the tractor
/// was and looked only ahead of it; three findings of the round came from it: a second manual turn complete as it
/// started (held in <see cref="PlannedManualTurnTests"/>), a turn joined 17 m along its path complete at once (J8), and
/// a turn dropped when the tractor backed up 7 m in it (T8).
/// </summary>
[TestFixture]
public class PlannedTurnFollowingTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    [TestCase(false)]
    [TestCase(true)]
    public void A_turn_joined_17_m_along_its_path_is_driven_to_its_end(bool stanley)
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"), stanley: stanley);
        var planner = rig.Planner!;
        var all = planner.Stretches(-6);
        var start = all[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 } || r.YouTurnNotice != null, 4000), Is.True);
        Assume.That(rig.Notices, Is.Empty);
        int target = rig.Last!.YouTurn!.ReturnPassTargetPath!.Value;
        double length = PathLength(rig.Last.YouTurn.TurnPath!);
        Assume.That(length, Is.GreaterThan(30), "a turn long enough to join part-way");

        rig.JoinPlannedTurn(17);
        int executing = 0;
        Assert.That(rig.DriveUntil(r => { if (r.YouTurn?.IsExecuting == true) executing++; return rig.Turns.Count == 1 || !rig.AutoSteerOn; }, 3000), Is.True);
        Assert.That(rig.Turns, Has.Count.EqualTo(1), "driven to its end, AutoSteer on");
        Assert.That(rig.Turns[0].To, Is.EqualTo(target));
        Assert.That(executing * 0.25, Is.GreaterThan((length - 17) * 0.5), "the rest of the turn driven, not complete at once");
        Assert.That(rig.NoticesOfTheTurns, Is.Empty);
    }

    /// <summary>T8: the operator backs up 7 m in the middle of a turn, then drives on. (The turn went over its own
    /// line when this was written; since a turn found is straightened none on this field does, so any turn is taken.)
    /// The turn style is the present method's setting and is not shown with the planner, but a profile may still hold
    /// K-turn (1), whose turns end when the tractor reverses: a planner turn has no style.</summary>
    [Test]
    public void A_turn_backed_up_7_m_mid_turn_is_driven_to_its_end(
        [Values(0.25, 0.5, 0.75)] double backedAt, [Values(false, true)] bool stanley, [Values(0, 1)] int savedStyle)
    {
        using var rig = new PlannedTurnRig(Case("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1"), stanley: stanley,
            configure: c => c.Guidance.UTurnStyle = savedStyle);
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);

        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true || !rig.AutoSteerOn, 20000), Is.True);
        Assert.That(rig.AutoSteerOn, Is.True);
        var path = rig.Last!.YouTurn!.TurnPath!.ToList();
        int target = rig.Last.YouTurn.ReturnPassTargetPath!.Value;
        double length = PathLength(path);
        Assert.That(length, Is.GreaterThan(20), "a turn long enough to back up in");
        for (double d = 0; d < length * backedAt; d += 0.25) rig.Fix();
        Assert.That(rig.Last.YouTurn?.IsExecuting, Is.True, "still in the turn");
        int made = rig.Turns.Count;
        rig.Reverse(7);
        Assert.That(rig.Last.YouTurn?.IsExecuting, Is.True, "backing up does not drop the turn");
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count > made || !rig.AutoSteerOn, 3000), Is.True);
        Assert.That(rig.AutoSteerOn, Is.True);
        Assert.That(rig.Turns, Has.Count.EqualTo(made + 1), "driven to its end");
        Assert.That(rig.Turns[^1].To, Is.EqualTo(target));
        Assert.That(rig.NoticesOfTheTurns, Is.Empty);
    }

    private static double PathLength(IReadOnlyList<Vec3> path)
    {
        double l = 0;
        for (int i = 1; i < path.Count; i++)
            l += Math.Sqrt((path[i].Easting - path[i - 1].Easting) * (path[i].Easting - path[i - 1].Easting)
                + (path[i].Northing - path[i - 1].Northing) * (path[i].Northing - path[i - 1].Northing));
        return l;
    }
}
