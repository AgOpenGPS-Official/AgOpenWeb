// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Linq;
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
