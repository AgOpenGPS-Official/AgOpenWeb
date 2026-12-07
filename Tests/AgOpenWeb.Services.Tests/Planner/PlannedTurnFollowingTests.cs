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
        Assert.That(rig.Notices, Is.Empty);
    }

    /// <summary>T8: the operator backs up 7 m in the middle of a turn that goes over its own line, then drives on.</summary>
    [Test]
    public void A_turn_over_its_own_line_backed_up_7_m_mid_turn_is_driven_to_its_end(
        [Values(0.25, 0.5, 0.75)] double backedAt, [Values(false, true)] bool stanley)
    {
        using var rig = new PlannedTurnRig(Case("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1"), stanley: stanley);
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);

        // Drive turns until one that crosses its own line is half driven.
        for (int turns = 0; turns < 20; turns++)
        {
            Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true || !rig.AutoSteerOn, 20000), Is.True);
            Assume.That(rig.AutoSteerOn, Is.True);
            var path = rig.Last!.YouTurn!.TurnPath!.ToList();
            int target = rig.Last.YouTurn.ReturnPassTargetPath!.Value;
            if (!Crosses(path))
            {
                int before = rig.Turns.Count;
                Assert.That(rig.DriveUntil(_ => rig.Turns.Count > before || !rig.AutoSteerOn, 3000), Is.True);
                continue;
            }

            double length = PathLength(path);
            for (double d = 0; d < length * backedAt; d += 0.25) rig.Fix();
            Assume.That(rig.Last.YouTurn?.IsExecuting, Is.True, "still in the turn");
            int made = rig.Turns.Count;
            rig.Reverse(7);
            Assert.That(rig.Last.YouTurn?.IsExecuting, Is.True, "backing up does not drop the turn");
            Assert.That(rig.DriveUntil(_ => rig.Turns.Count > made || !rig.AutoSteerOn, 3000), Is.True);
            Assert.That(rig.AutoSteerOn, Is.True);
            Assert.That(rig.Turns, Has.Count.EqualTo(made + 1), "driven to its end");
            Assert.That(rig.Turns[^1].To, Is.EqualTo(target));
            Assert.That(rig.Notices, Is.Empty);
            return;
        }
        Assert.Inconclusive("no turn over its own line in 20 turns");
    }

    private static double PathLength(IReadOnlyList<Vec3> path)
    {
        double l = 0;
        for (int i = 1; i < path.Count; i++)
            l += Math.Sqrt((path[i].Easting - path[i - 1].Easting) * (path[i].Easting - path[i - 1].Easting)
                + (path[i].Northing - path[i - 1].Northing) * (path[i].Northing - path[i - 1].Northing));
        return l;
    }

    /// <summary>Whether two segments of the path that are not neighbours cross.</summary>
    private static bool Crosses(IReadOnlyList<Vec3> p)
    {
        static double Cross(Vec3 o, Vec3 a, Vec3 b) => (a.Easting - o.Easting) * (b.Northing - o.Northing) - (a.Northing - o.Northing) * (b.Easting - o.Easting);
        for (int i = 0; i + 1 < p.Count; i++)
            for (int j = i + 2; j + 1 < p.Count; j++)
            {
                double d1 = Cross(p[i], p[i + 1], p[j]), d2 = Cross(p[i], p[i + 1], p[j + 1]);
                double d3 = Cross(p[j], p[j + 1], p[i]), d4 = Cross(p[j], p[j + 1], p[i + 1]);
                if (d1 * d2 < 0 && d3 * d4 < 0) return true;
            }
        return false;
    }
}
