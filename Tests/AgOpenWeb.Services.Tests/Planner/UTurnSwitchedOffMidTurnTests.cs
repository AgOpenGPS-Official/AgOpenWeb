// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Services.YouTurn.Planner;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Automatic U-turns switched off while a planner turn is driven (#1147). The switch stops the planning of further
/// turns; the turn the tractor is on is left alone, finishes and lands on its pass, AutoSteer on. Dropped, the line
/// went back to the pass the turn left and AutoSteer steered the tractor back to it across the headland (83 m and
/// 125 m off in a tester's simulator runs, with turns 15 and 19 passes over).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class UTurnSwitchedOffMidTurnTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    private static PlannedTurnRig OnPassMinus6()
    {
        var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        return rig;
    }

    /// <summary>The tester's case: on pass -6, a turn driven onto -7, the switch turned off (or not) about 10 m into it.
    /// The turn's passes and the worst cross-track error from there until it completed.</summary>
    private static (PlannedTurnRig Rig, int Target, double WorstXte, bool Landed) TurnWith(bool switchOff)
    {
        var rig = OnPassMinus6();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 40000), Is.True, "a turn is driven");
        for (int i = 0; i < 40; i++) rig.Fix();
        Assume.That(rig.Last!.YouTurn?.IsExecuting, Is.True, "still in the turn");
        int target = rig.Last.YouTurn!.ReturnPassTargetPath!.Value;
        if (switchOff) rig.Pipeline.SetYouTurnEnabled(false);
        double worst = 0;
        bool landed = rig.DriveUntil(r =>
        {
            worst = Math.Max(worst, Math.Abs(r.Guidance?.CrossTrackError ?? 0));
            return rig.Turns.Count > 0;
        }, 2000);
        return (rig, target, worst, landed);
    }

    [Test]
    public void The_turn_being_driven_finishes_and_lands_on_its_pass()
    {
        var (on, _, worstOn, _) = TurnWith(switchOff: false);
        on.Dispose();
        var (rig, target, worst, landed) = TurnWith(switchOff: true);
        using var _rig = rig;

        Assert.Multiple(() =>
        {
            Assert.That(landed, Is.True, "the turn completes");
            Assert.That(rig.Turns.Select(t => (t.From, t.To)), Is.EqualTo(new[] { (-6, target) }), "onto the pass it was driven to");
            Assert.That(rig.AutoSteerOn, Is.True, "AutoSteer stays on");
            // Dropped, it was 5.8 m at once and 10 m 4 s later: steered to the pass left, across the headland.
            Assert.That(worst, Is.LessThanOrEqualTo(worstOn + 0.05), "the turn's path followed as with the switch on");
        });

        // Along the new pass, on AutoSteer, and no automatic turn at its end.
        for (int i = 0; i < 100; i++) rig.Fix();
        Assert.That(Math.Abs(rig.Last!.Guidance?.CrossTrackError ?? 99), Is.LessThan(0.3), $"on pass {target}");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath != null, 3000), Is.False, "no automatic turn is planned");
        Assert.That(rig.Turns, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_turn_planned_but_not_yet_driven_is_dropped()
    {
        using var rig = OnPassMinus6();
        Assert.That(rig.DriveUntil(r => r.YouTurn is { TurnPath: not null, IsExecuting: false }, 40000), Is.True, "a turn is planned ahead");

        rig.Pipeline.SetYouTurnEnabled(false);
        var after = rig.Fix();

        Assert.That(after.YouTurn?.TurnPath, Is.Null, "the turn ahead is gone from the map");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 3000), Is.False, "and is not driven");
        Assert.That(rig.Turns, Is.Empty);
    }
}
