// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

using AgOpenWeb.Models.Configuration;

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

        var landsOn = rig.Last!.YouTurn!.ReturnPassTargetPath;
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True, "the turn completes");
        Assert.That(Drive(rig).Turning, Is.False);
        // The turn completes where it lands, and says the stretch and the way until the tractor is on it and aligned.
        Assert.That(Drive(rig).Landed?.Stretch.Pass, Is.EqualTo(landsOn));
        Assert.That(Drive(rig).Landed?.Way, Is.EqualTo(Along.AgainstTrack));
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.OnStretch), "on the stretch the turn landed on");
        Assert.That(rig.DriveUntil(_ => Drive(rig).Landed == null, 100), Is.True, "on its new pass and aligned with it");
        Assert.That(Drive(rig).State, Is.EqualTo(PlannedDriveState.OnStretch));
        Assert.That(rig.NoticesOfTheTurns, Is.Empty);
    }

    /// <summary>
    /// The end a turn leads to is asked as the turn completes, from the landing (wiring plan, section 2). The path went
    /// on 10 m along the new pass and the turn completed 4 m before that ended, so the end was asked 6 to 7 m past
    /// the landing: on a stretch little longer than the landing room, after the tractor had passed where the turn
    /// from it leaves. The planner answers on the fix here, so the end has its outcome on the fix the turn completes.
    /// </summary>
    [TestCase("Olival|AB 159 deg|6m-r6|soft|normal")]
    [TestCase("Couto Ribeira|2 Norte AB 90 deg|12m-r8|soft|normal")]
    public void The_end_a_turn_leads_to_is_asked_as_the_turn_completes(string id)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 20000), Is.True, "a turn is driven");
        var path = rig.Last!.YouTurn!.TurnPath!;
        var landing = path[^1];
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True, "the turn completes");

        Assert.That(Drive(rig).End, Is.Not.Null, "the end ahead is asked on the fix the turn completes");
        // Not past the landing: ahead of the tractor along the way the path ends.
        var at = rig.Position;
        double ahead = (landing.Easting - at.Easting) * Math.Sin(landing.Heading) + (landing.Northing - at.Northing) * Math.Cos(landing.Heading);
        Assert.That(ahead, Is.GreaterThan(-0.5), "asked no later than the landing");
        Assert.That(rig.NoticesOfTheTurns, Is.Empty);
    }

    /// <summary>
    /// A turn hands the tractor to the pass it lands on when the tractor is on that pass and heading along it. The
    /// path ended where it joined the pass, mid-bend, and the turn completed with 4 m of it left: still in the bend,
    /// so the guidance line stepped across to the pass and the tractor swung onto it (the maintainer's drive of
    /// 2026-12-25: 1.3 m off and 22 degrees across after a way round an obstacle, a jog in the coverage). The path
    /// runs on along the pass for less than the 4 m, so the turn completes where it lands and is steered to there.
    /// Before: 0.2 to 1.5 m off, 21 to 38 degrees across; after: 0.05 to 0.4 m, 3 to 16 degrees (what is left is
    /// the follower's look-ahead cutting the last bend; the line no longer steps).
    /// </summary>
    [TestCase("Olival|AB 159 deg|6m-r6|soft|normal")]
    [TestCase("Couto Ribeira|2 Norte AB 90 deg|12m-r8|soft|normal")]
    [TestCase("I00 slant|AB 173 deg|6m-r6|soft|normal")]
    public void A_turn_completes_with_the_tractor_on_the_pass_it_lands_on(string id)
    {
        using var rig = new PlannedTurnRig(Case(id));
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        var worst = new List<string>();
        double worstOff = 0, worstAcross = 0;
        for (int turn = 0; turn < 3; turn++)
        {
            if (!rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 20000)) break;
            Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True, "the turn completes");
            if (Drive(rig).Landed is not { } landed) continue;
            var place = planner.Locate(rig.Position, landed.Stretch.Pass, landed.Way);
            var on = planner.PointOn(landed.Stretch.Pass, place.S, landed.Way);
            double off = Math.Sqrt((rig.Position.Easting - on.Easting) * (rig.Position.Easting - on.Easting)
                + (rig.Position.Northing - on.Northing) * (rig.Position.Northing - on.Northing));
            double across = Math.Abs(Math.IEEERemainder(rig.Heading - on.Heading, 2 * Math.PI)) * 180 / Math.PI;
            worst.Add($"turn {turn}: {off:F2} m off pass {landed.Stretch.Pass}, {across:F1} deg across");
            worstOff = Math.Max(worstOff, off); worstAcross = Math.Max(worstAcross, across);
        }
        Assert.That(worst, Is.Not.Empty, "turns are driven");
        TestContext.Out.WriteLine(string.Join("\n", worst));
        Assert.That(worstOff, Is.LessThan(0.5), string.Join("; ", worst));
        Assert.That(worstAcross, Is.LessThan(20), string.Join("; ", worst));
    }

    /// <summary>
    /// Every candidate of an end is put to the worker at once (wiring plan, section 2): one a fix, each waiting for
    /// the one before, the fourth was asked 4.5 m after the landing at 18 km/h. With answers that take long to come,
    /// the end a turn leads to has all its questions waiting on the fix the turn completes. (They are put as the turn
    /// is taken, so the answers are made slow before that.)
    /// </summary>
    /// <summary>The field job harness, J1 (2026-12-12): the app gives the cycle the headland line again after every turn
    /// (the guidance state's sync), the cycle kept a new copy of it, and the planner took the copy for another headland:
    /// it was made again after every turn, the passes driven were forgotten with it, and the job worked the same passes
    /// over until its time ran out (37 turns on a field of 17).</summary>
    [Test]
    public void The_same_headland_given_again_keeps_the_planner_and_what_was_driven()
    {
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"));
        var start = rig.Planner!.Stretches(-6).MaxBy(st => st.Length)!;
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count == 1 || !rig.AutoSteerOn, 6000), Is.True);
        Assume.That(rig.AutoSteerOn, Is.True);
        var planner = rig.Planner;

        rig.HostSendsTheHeadlandAgain();
        for (int i = 0; i < 20; i++) rig.Fix();

        Assert.That(rig.Planner, Is.SameAs(planner), "the same headland: the same planner");
        Assert.That(rig.Worked, Does.Contain(start.Id), "the pass driven is still worked");
    }

    /// <summary>The Extension is the planner's landing room: changed while a field is worked, the planner is made
    /// again with it, as for the radius. (It was not among what the cycle compares: the old room stayed until
    /// something else changed.)</summary>
    [Test]
    public void The_extension_changed_makes_the_planner_again()
    {
        ConfigurationStore? cfg = null;
        using var rig = new PlannedTurnRig(Case("Olival|AB 159 deg|6m-r6|soft|normal"), configure: c => cfg = c);
        double room = rig.Planner!.Inputs.Settings.LandingRoom;
        var start = rig.Planner.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);

        cfg!.Guidance.UTurnExtension = room - 8;
        for (int i = 0; i < 5; i++) rig.Fix();

        Assert.That(rig.Planner!.Inputs.Settings.LandingRoom, Is.EqualTo(room - 8));
    }

    [Test]
    public void Every_candidate_of_an_end_is_asked_at_once()
    {
        using var rig = new PlannedTurnRig(Case("Tapada da Casa|3 Nordeste AB 66 deg|3m-r6|hard|skip1"));
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        var start = Enumerable.Range(lo, Math.Min(5, hi - lo + 1)).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 20000), Is.True, "a turn is planned");
        rig.Service.FixesToAnswer = _ => 100_000;
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 20000), Is.True, "the turn is driven");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True, "the turn completes");
        Assert.That(Drive(rig).End, Is.EqualTo(EndOutcome.Asking));
        Assert.That(rig.Pipeline.PlannerLink!.Waiting, Is.GreaterThan(1), "every candidate is waiting, not the first alone");
    }

    /// <summary>
    /// The work goes on to the side of the last turn driven (the normal order). The maintainer's drive of 2026-12-11
    /// on this field began towards the lower passes and worked them to the edge; the order then turned back to the
    /// higher ones, and still held the lower side: four passes on, it took a 108 m turn into a bay on the lower
    /// side with the next pass 10 m away on the other, and later left the bay half worked for a pass on the lower
    /// side. Here the same from three passes above the edge.
    /// </summary>
    [Test]
    public void The_work_goes_on_to_the_side_of_the_last_turn_driven()
    {
        using var rig = new PlannedTurnRig(Case("G04 sidebay|Curve wave|6m-r6|soft|normal"));
        var planner = rig.Planner!;
        int lowest = planner.PassRange!.Value.Lowest;
        var start = planner.Stretches(lowest + 2)[0];
        // The arrow to the left, driving with the track: the lower passes.
        rig.PutOn(start.Id.Pass, start.Entry(Along.WithTrack) + 1, Along.WithTrack, arrowLeft: true);
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count > 0, 40000), Is.True, "a turn is driven");
        Assert.That(rig.Turns[0].To, Is.LessThan(rig.Turns[0].From));
        Assert.That(Drive(rig).Across, Is.EqualTo(-1));

        Assert.That(rig.DriveUntil(_ => rig.Turns[^1].To > rig.Turns[^1].From, 120000), Is.True, "with no pass left lower, a turn back to the higher");
        Assert.That(Drive(rig).Across, Is.EqualTo(+1), "the work goes that way from now on");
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
        Assert.That(rig.NoticesOfTheTurns, Is.Empty);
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
