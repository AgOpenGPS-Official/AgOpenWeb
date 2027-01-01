// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Steering by hand with U-turns on, the turn at the end ahead is on the map, as AgOpenGPS plans its turns whether
/// AutoSteer is on or not (#702). It is shown, never taken: AutoSteer off is how a turn is stopped.
/// </summary>
[TestFixture]
public class TurnShownByHandTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    private static PlannedTurnRig OnThePassByHand()
    {
        var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        rig.Pipeline.SetAutoSteerEngaged(false);
        return rig;
    }

    [Test]
    public void By_hand_the_turn_ahead_is_shown_and_not_taken()
    {
        using var rig = OnThePassByHand();

        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 200), Is.True, "the turn at the end ahead is on the map");
        Assert.That(rig.Last!.YouTurn!.IsTriggered, Is.False);
        Assert.That(rig.Last.YouTurn.IsExecuting, Is.False);
        Assert.That(rig.Pipeline.PlannerDrive!.State, Is.EqualTo(PlannedDriveState.ByHand));
        Assert.That(rig.AutoSteerOn, Is.False);
    }

    [Test]
    public void Driven_along_by_hand_the_turn_is_never_taken()
    {
        using var rig = OnThePassByHand();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 200), Is.True);

        // The operator steers onto the turn shown and along it.
        rig.JoinPlannedTurn(3);
        for (int i = 0; i < 20; i++)
        {
            var r = rig.Fix();
            Assert.That(r.YouTurn?.IsTriggered ?? false, Is.False, "fix " + i);
            Assert.That(r.YouTurn?.IsExecuting ?? false, Is.False, "fix " + i);
        }
        Assert.That(rig.Turns, Is.Empty);
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [Test]
    public void AutoSteer_engaged_before_the_turn_drives_the_turn_shown()
    {
        using var rig = OnThePassByHand();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 200), Is.True);

        rig.Pipeline.SetAutoSteerEngaged(true);
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count > 0, 40000), Is.True, "the turn is driven");
        Assert.That(rig.Turns[0].From, Is.EqualTo(-6));
    }

    /// <summary>The side the work goes is kept once AutoSteer takes over the end looked at by hand (#1276): left as
    /// that end's only, it was measured again at the next end, and from a pass near the middle of the field (more
    /// of the field then lies on the side the tractor came from) the second turn went back over the pass just
    /// worked. Engaged after driving by hand until the turn is shown, and engaged after a few fixes as any pass is
    /// started: both look at the end by hand first.</summary>
    [Test]
    public void Engaged_on_the_end_looked_at_by_hand_the_work_keeps_its_side(
        [Values(-1, 0)] int fromMiddle, [Values] bool untilTheTurnIsShown)
    {
        var turns = TurnsFrom(fromMiddle, untilTheTurnIsShown);
        string drive = string.Join(", ", turns.Select(t => $"{t.From} > {t.To}"));
        Assert.That(turns, Has.Count.EqualTo(Turns), drive);
        int side = Math.Sign(turns[0].To - turns[0].From);
        // Three turns one after the other to the next pass on the same side.
        for (int i = 0; i < Turns; i++)
            Assert.That(turns[i].To - turns[i].From, Is.EqualTo(side), drive);
    }

    private const int Turns = 3;

    private static List<DrivenTurn> TurnsFrom(int fromMiddle, bool byHandFirst)
    {
        // The reporter's field: 78 m by 160 m, the AB line up the middle of it, a 6 m tool.
        var field = new CorpusField("Middle line",
            new[] { new Vec2(-39, 0), new Vec2(39, 0), new Vec2(39, 160), new Vec2(-39, 160) },
            Array.Empty<IReadOnlyList<Vec2>>(),
            new (string, IReadOnlyList<Vec3>)[] { ("AB 0 deg", new[] { new Vec3(0, 30, 0), new Vec3(0, 130, 0) }) });
        var like = Case("Olival|AB 159 deg|6m-r6|soft|normal");
        using var rig = new PlannedTurnRig(like with { Field = field, Track = 0 });
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        int pass = (lo + hi) / 2 + fromMiddle;
        var start = planner.Stretches(pass).MaxBy(s => s.Length)!;
        // PutOn drives three fixes by hand before AutoSteer, as an operator starts a pass.
        rig.PutOn(pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        if (byHandFirst)
        {
            rig.Pipeline.SetAutoSteerEngaged(false);
            Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 200), Is.True, "the turn is shown by hand");
            rig.Pipeline.SetAutoSteerEngaged(true);
        }
        rig.DriveUntil(_ => rig.Turns.Count >= Turns || !rig.AutoSteerOn, 160000);
        return rig.Turns.Take(Turns).ToList();
    }

    [Test]
    public void With_the_U_turn_switch_off_nothing_is_shown_by_hand()
    {
        using var rig = OnThePassByHand();
        rig.Pipeline.SetYouTurnEnabled(false);

        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath != null, 200), Is.False);
    }

    [Test]
    public void Switched_off_by_hand_the_turn_shown_goes()
    {
        using var rig = OnThePassByHand();
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 200), Is.True);

        rig.Pipeline.SetYouTurnEnabled(false);
        rig.Fix();
        Assert.That(rig.Fix().YouTurn?.TurnPath, Is.Null);
    }

    [Test]
    public void By_hand_the_operator_is_told_nothing_of_the_end()
    {
        using var rig = OnThePassByHand();
        rig.DriveUntil(_ => false, 400);
        Assert.That(rig.Notices, Is.Empty);
    }
}
