// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Step 2.3c of Plans/UTURN_PLANNER_BUILD_PLAN.md: the manual U-turn with the search planner switched on, in the app's
/// own pipeline (<see cref="PlannedTurnRig"/>). The button asks the planner for a turn from where the tractor is
/// (<see cref="ITurnPlanner.ManualTurn"/>), searched on its worker; the turn is driven when the answer comes, and a
/// refusal is told to the operator with its reason.
/// </summary>
[TestFixture]
public class PlannedManualTurnTests
{
    private const string Olival = "Olival|AB 159 deg|6m-r6|soft|normal";

    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    /// <summary>The side the button means: left of the way driven is the lower passes driving with the track.</summary>
    private static int Across(bool left, Along way) => left == (way == Along.WithTrack) ? -1 : 1;

    private static ManualTurnRequest Request(PlannedTurnRig rig, int pass, Along way, bool left) =>
        new(new Vec3(rig.Position.Easting, rig.Position.Northing, rig.Heading), pass, way, Across(left, way), 1, PlannedTurnRig.Ahead);

    /// <summary>The middle of the field's longest stretch, and a side the planner has a manual turn to from there.</summary>
    private static (int Pass, double S, bool Left) MidField(ITurnPlanner planner)
    {
        var (lo, hi) = planner.PassRange!.Value;
        var longest = Enumerable.Range(lo + 2, hi - lo - 3).SelectMany(planner.Stretches).MaxBy(s => s.Length)!;
        double s = (longest.From + longest.To) / 2;
        foreach (bool left in new[] { true, false })
        {
            var p = planner.PointOn(longest.Id.Pass, s, Along.WithTrack);
            var answer = planner.ManualTurn(new ManualTurnRequest(p, longest.Id.Pass, Along.WithTrack, Across(left, Along.WithTrack), 1, TurnAsk.Ahead));
            if (answer.Path != null) return (longest.Id.Pass, s, left);
        }
        throw new InconclusiveException("no manual turn from the middle of the longest stretch");
    }

    [Test]
    public void A_manual_turn_is_the_planners_turn_from_where_the_tractor_is()
    {
        using var rig = new PlannedTurnRig(Case(Olival));
        var planner = rig.Planner!;
        var (pass, s, left) = MidField(planner);
        rig.PutOn(pass, s - 10, Along.WithTrack);
        for (int i = 0; i < 20; i++) rig.Fix();

        var expected = planner.ManualTurn(Request(rig, pass, Along.WithTrack, left));
        Assume.That(expected.Path, Is.Not.Null);
        rig.Manual(left);
        var r = rig.Fix();

        Assert.That(r.YouTurn?.IsExecuting, Is.True, "the answer is driven as it comes");
        var path = r.YouTurn!.TurnPath!;
        Assert.That(path, Has.Count.GreaterThanOrEqualTo(expected.Path!.Count), "the planner's path, and its lead-out");
        Assert.That(path[0].Easting, Is.EqualTo(expected.Path[0].Easting).Within(1e-6), "it leaves where the planner says, ahead of the tractor");
        Assert.That(path[0].Northing, Is.EqualTo(expected.Path[0].Northing).Within(1e-6));

        Assert.That(rig.DriveUntil(_ => rig.Turns.Count == 1, 2000), Is.True, "driven to its end");
        rig.DriveUntil(_ => false, 10);
        Assert.That(rig.Turns[0].To, Is.EqualTo(pass + Across(left, Along.WithTrack)), "onto the pass beside, the side pressed");
        Assert.That(rig.Turns[0].SameWayAfter, Is.False, "driven back the other way");
        Assert.That(rig.Notices, Is.Empty);
    }

    [Test]
    public void Two_manual_turns_in_a_row_are_each_driven_to_their_end()
    {
        using var rig = new PlannedTurnRig(Case(Olival));
        var (pass, s, left) = MidField(rig.Planner!);
        rig.PutOn(pass, s - 10, Along.WithTrack);
        for (int i = 0; i < 20; i++) rig.Fix();
        rig.Manual(left);
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count == 1, 2000), Is.True);
        int first = rig.Turns[0].To;
        Assert.That(first, Is.EqualTo(pass + Across(left, Along.WithTrack)));

        // 30 m on along the new pass, then the button again, the same side of the field: the other button now.
        for (int i = 0; i < 120; i++) rig.Fix();
        rig.Manual(!left);
        int executing = 0;
        Assert.That(rig.DriveUntil(r => { if (r.YouTurn?.IsExecuting == true) executing++; return rig.Turns.Count == 2; }, 2000), Is.True);
        Assert.That(rig.Turns[1].To, Is.EqualTo(first + Across(left, Along.WithTrack)), "the next pass on, the same side");
        Assert.That(executing * 0.25, Is.GreaterThan(10), "the second turn is driven, not completed as it starts");
        Assert.That(rig.Notices, Is.Empty);
    }

    [Test]
    public void A_manual_turn_where_the_pass_beside_has_no_room_to_land_is_refused_with_the_reason()
    {
        using var rig = new PlannedTurnRig(Case(Olival));
        var planner = rig.Planner!;
        var (lo, hi) = planner.PassRange!.Value;
        // A stretch entered a few metres, the pass beside beginning about where it does: driven back, it has less than
        // the landing room ahead of where the turn would land.
        foreach (var stretch in Enumerable.Range(lo + 1, hi - lo - 1).SelectMany(planner.Stretches).Where(t => t.Length > 60))
        {
            double s = stretch.From + 6;
            var p = planner.PointOn(stretch.Id.Pass, s, Along.WithTrack);
            foreach (bool left in new[] { true, false })
            {
                var answer = planner.ManualTurn(new ManualTurnRequest(p, stretch.Id.Pass, Along.WithTrack, Across(left, Along.WithTrack), 1, TurnAsk.Ahead));
                if (answer.Refusal?.Reason != RefusalReason.NoRoomToLand) continue;

                rig.PutOn(stretch.Id.Pass, s - 2, Along.WithTrack);
                for (int i = 0; i < 8; i++) rig.Fix();
                var expected = planner.ManualTurn(Request(rig, stretch.Id.Pass, Along.WithTrack, left));
                Assume.That(expected.Refusal?.Reason, Is.EqualTo(RefusalReason.NoRoomToLand));
                rig.Manual(left);
                rig.DriveUntil(_ => false, 3);
                Assert.That(rig.Notices.Select(n => n.Text), Has.Some.Contains(expected.Refusal!.Sentence()), "told why");
                Assert.That(rig.Last!.YouTurn?.IsExecuting, Is.False, "no turn driven (the automatic one at the pass's end may be planned)");
                Assert.That(rig.AutoSteerOn, Is.True, "still steering on its pass");
                Assert.That(rig.Last.Guidance?.HowManyPathsAway, Is.EqualTo(stretch.Id.Pass));
                return;
            }
        }
        Assert.Inconclusive("no stretch with the pass beside too short to land on");
    }

    [Test]
    public void A_manual_turn_with_the_automatic_U_turn_switched_off_is_asked_and_driven()
    {
        using var rig = new PlannedTurnRig(Case(Olival));
        var (pass, s, left) = MidField(rig.Planner!);
        rig.Pipeline.SetYouTurnEnabled(false);
        rig.PutOn(pass, s - 10, Along.WithTrack);
        for (int i = 0; i < 20; i++) rig.Fix();
        var expected = rig.Planner!.ManualTurn(Request(rig, pass, Along.WithTrack, left));
        rig.Manual(left);
        var r = rig.Fix();
        Assert.That(r.YouTurn?.TurnPath?[0].Easting, Is.EqualTo(expected.Path![0].Easting).Within(1e-6), "the planner's turn");
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count == 1, 2000), Is.True, "driven to its end");
        Assert.That(rig.Turns[0].To, Is.EqualTo(pass + Across(left, Along.WithTrack)));
    }

    /// <summary>
    /// The planner answers on its own worker. An answer that comes after the tractor has passed where the turn
    /// would leave the pass is not driven from behind: it is asked again from where the tractor is then. The answer
    /// is held back 6 m; the one asked again is waited for before the next fix (the rig's fixes are faster than real
    /// time, so on a slow machine every answer would be late and the test would measure the machine).
    /// </summary>
    [Test]
    public void A_manual_turn_answered_after_the_tractor_passed_its_start_is_asked_again_from_there()
    {
        using var rig = new PlannedTurnRig(Case(Olival), inline: false);
        var (pass, s, left) = MidField(rig.Planner!);
        rig.PutOn(pass, s - 10, Along.WithTrack);
        for (int i = 0; i < 20; i++) rig.Fix();

        rig.Service.HoldWorker();
        rig.Manual(left);
        for (int i = 0; i < 24; i++) rig.Fix(); // 6 m on, the answer held back
        rig.Service.ReleaseWorker();

        Vec2 at = default;
        double heading = 0;
        bool started = false;
        for (int i = 0; i < 400 && !started; i++)
        {
            at = rig.Position;
            heading = rig.Heading;
            rig.Service.WaitIdle();
            var r = rig.Fix();
            started = r.YouTurn?.IsExecuting == true;
        }
        Assert.That(started, Is.True, "the turn is driven");
        var path = rig.Last!.YouTurn!.TurnPath!;
        double ahead = (path[0].Easting - at.Easting) * Math.Sin(heading) + (path[0].Northing - at.Northing) * Math.Cos(heading);
        Assert.That(ahead, Is.GreaterThan(0), "the turn leaves ahead of the tractor, not behind it");
        Assert.That(rig.DriveUntil(_ => rig.Turns.Count == 1, 2000), Is.True, "driven to its end");
        Assert.That(rig.Turns[0].To, Is.EqualTo(pass + Across(left, Along.WithTrack)));
    }

    [Test]
    public void With_no_field_the_manual_turn_is_the_present_one()
    {
        using var rig = new PlannedTurnRig(Case(Olival));
        var (pass, s, left) = MidField(rig.Planner!);
        rig.PutOn(pass, s - 10, Along.WithTrack);
        rig.Pipeline.SetBoundary(null);
        for (int i = 0; i < 20; i++) rig.Fix();
        Assume.That(rig.Planner, Is.Null, "no field, no planner");
        var at = rig.Position;
        rig.Manual(left);
        var r = rig.Fix();
        Assert.That(r.YouTurn?.IsExecuting, Is.True, "the present manual turn, which needs no field");
        var p0 = r.YouTurn!.TurnPath![0];
        Assert.That(Math.Sqrt((p0.Easting - at.Easting) * (p0.Easting - at.Easting) + (p0.Northing - at.Northing) * (p0.Northing - at.Northing)),
            Is.LessThan(0.01), "its path begins at the tractor");
    }
}
