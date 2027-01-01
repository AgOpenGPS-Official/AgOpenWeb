// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Linq;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// AutoSteer off half way round a turn, and on again (a touch on the wheel, a bump of the button): the turn is taken
/// up where the tractor is and lands on its pass. Dropped, the line was the pass the turn left, and AutoSteer
/// engaged again went where the tractor happened to be (#1077, the field job harness's T10): a second into the
/// turn, back onto the pass it left, told "past the end of this pass" and out of the field; four and eight seconds
/// in, onto the pass two over, the one between never turned onto.
/// </summary>
[TestFixture]
public class TurnStoppedByAutoSteerOffTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    /// <summary>On pass -6 of Olival, driven until the turn at its end is being driven, and <paramref name="into"/>
    /// fixes more.</summary>
    private static PlannedTurnRig InTheTurn(int into)
    {
        var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 40000), Is.True, "the turn at the end of the pass is driven");
        for (int i = 0; i < into; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.IsExecuting, Is.True, "still in the turn");
        return rig;
    }

    [Test]
    public void Engaged_again_on_the_turn_it_lands_on_the_next_pass([Values(10, 40, 80)] int into)
    {
        using var rig = InTheTurn(into);

        rig.Pipeline.SetAutoSteerEngaged(false);
        // Three seconds by hand, the wheel where it was.
        for (int i = 0; i < 30; i++)
        {
            var r = rig.Fix();
            Assert.That(r.YouTurn?.IsExecuting ?? false, Is.False, "AutoSteer off stops the turn");
        }
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.True, "the turn is kept while the tractor is on it");
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Not.Null, "and stays on the map");

        rig.Pipeline.SetAutoSteerEngaged(true);
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count > 0, 4000), Is.True, "the turn is driven to its end");
        // (By hand the pass shown follows the tractor, so where the rig saw the turn start again says nothing.)
        Assert.That(rig.Turns[0].To, Is.EqualTo(-7).Or.EqualTo(-5), "it lands on the pass next to the one it left");
        Assert.That(rig.Last!.Guidance!.HowManyPathsAway, Is.EqualTo(rig.Turns[0].To), "and the line is that pass");
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [Test]
    public void Driven_away_by_hand_the_turn_is_dropped()
    {
        using var rig = InTheTurn(20);

        rig.Pipeline.SetAutoSteerEngaged(false);
        // The operator goes their own way: off the turn by more than its radius.
        Assert.That(rig.DriveUntil(_ => !rig.Pipeline.PlannerDrive!.TurnKept, 600), Is.True);
        Assert.That(rig.Last!.YouTurn?.IsExecuting ?? false, Is.False);
        Assert.That(rig.CycleErrors, Is.Empty);
    }
}
