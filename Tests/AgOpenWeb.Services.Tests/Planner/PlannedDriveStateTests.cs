// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The planner's drive says where it is each fix (Plans/UTURN_PLANNER_WIRING_PLAN.md, section 3): one stated
/// <see cref="PlannedDriveState"/>, and for the end ahead its <see cref="EndOutcome"/>. Through the app's GPS
/// pipeline on fields of the corpus (<see cref="PlannedTurnRig"/>), the situations <see cref="PlannedTurnTests"/> tells of.
/// </summary>
[TestFixture]
public class PlannedDriveStateTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    private static PlannedDrive Drive(PlannedTurnRig rig) => rig.Pipeline.PlannerDrive!;

    [Test]
    public void On_a_stretch_with_a_turn_then_turning_then_on_the_stretch_landed_on()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        Assume.That(start.EndAhead(Along.WithTrack).Cause, Is.EqualTo(EndCause.Fence));
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);

        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 4000), Is.True, "a turn is planned");
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.OnStretch));
        Assert.That(Drive(rig).End, Is.EqualTo(EndOutcome.Turn));

        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 4000), Is.True, "the turn is driven");
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.Turning));
        Assert.That(Drive(rig).Turning, Is.True);

        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True, "the turn completes");
        Assert.That(Drive(rig).Turning, Is.False);
        Assert.That(Drive(rig).End, Is.Null, "the end left is no longer kept");
        rig.Fix();
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.OnStretch), "on the stretch the turn landed on");
        Assert.That(rig.Notices, Is.Empty);
    }

    [Test]
    public void By_hand_with_AutoSteer_off()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        rig.Fix();
        Assert.That(Drive(rig).State, Is.Not.EqualTo(PlannedDriveState.ByHand));
        rig.Pipeline.SetAutoSteerEngaged(false);
        rig.Fix();
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.ByHand));
    }

    [Test]
    public void Off_with_the_U_turn_switched_off()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        rig.Pipeline.SetYouTurnEnabled(false);
        rig.Fix();
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.Off));
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Null, "nothing is planned");
    }

    [TestCase("G13 tip|Curve wave|3m-r6|soft|alt1", 70, Along.AgainstTrack, false)]
    [TestCase("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1", 92, Along.WithTrack, true)]
    public void Past_the_end_where_AutoSteer_was_engaged_past_a_stretch(string id, int pass, Along way, bool arrowLeft)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var all = rig.Planner!.Stretches(pass);
        var first = way == Along.WithTrack ? all[0] : all[^1];
        rig.PutOn(pass, first.Entry(way) + (int)way * 1, way, arrowLeft);
        Assume.That(rig.Planner.Locate(rig.Position, pass, way).Kind, Is.Not.EqualTo(PlaceKind.OnStretch), "the tractor starts past the stretch");
        Assert.That(rig.DriveUntil(r => r.YouTurnNotice != null, 40), Is.True, "told");
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.PastEnd));
    }

    [Test]
    public void On_no_stretch_on_a_pass_with_none()
    {
        using var rig = new PlannedTurnRig(Case("Quinta Torta|Curve|3m-r6|hard|normal"));
        var on = rig.Planner!.Stretches(60)[0];
        Assume.That(rig.Planner.Stretches(61), Is.Empty);
        rig.PutAt(61, rig.Planner.PointOn(60, on.Entry(Along.AgainstTrack) - 1, Along.AgainstTrack));
        Assert.That(rig.DriveUntil(r => r.YouTurnNotice != null, 200), Is.True, "told");
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.OnNoStretch));
    }

    [Test]
    public void Driving_in_through_the_notch_of_Quinta_Torta_to_the_stretch_ahead()
    {
        using var rig = new PlannedTurnRig(Case("Quinta Torta|AB 0°|6m-r6|soft|normal"));
        var stretches = rig.Planner!.Stretches(-28);
        Assume.That(stretches, Has.Count.GreaterThanOrEqualTo(2));
        var (before, ahead) = (stretches[0], stretches[1]);
        // In the notch, outside the fence, driving onto the second stretch (J5): the pass does not leave the field
        // from here to it, so there is nothing to tell.
        rig.PutOn(-28, (before.To + ahead.From) / 2, Along.WithTrack);
        rig.Fix();
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.DrivingIn));
        Assert.That(rig.Notices, Is.Empty);
    }

    [Test]
    public void A_manual_turn_asked_on_the_planners_worker_is_asked_until_it_is_answered()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"), inline: false);
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        rig.Fix();
        rig.Manual(left: true);
        rig.Fix();
        // The answer comes on a later fix: asked, or already driven or refused when the worker was quick.
        Assert.That(Drive(rig).State, Is.AnyOf(PlannedDriveState.ManualAsked, PlannedDriveState.Turning, PlannedDriveState.OnStretch));
        Assert.That(rig.DriveUntil(_ => !Drive(rig).ManualAsked, 600), Is.True, "answered");
    }
}
