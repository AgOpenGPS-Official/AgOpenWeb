// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Tests.Performance;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 2.2 of Plans/UTURN_PLANNER_BUILD_PLAN.md: the GPS cycle keeps the planner's inputs
/// those of its field and track, locates the tractor on its stretch, and puts questions to the
/// planner's worker. The turns are still the present method's.</summary>
[TestFixture]
[NonParallelizable] // the harness sets the ConfigurationStore singleton
public class UTurnPlannerLinkTests
{
    private static T Until<T>(Func<T?> get) where T : class
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (get() is { } v) return v;
            Thread.Sleep(5);
        }
        throw new TimeoutException();
    }

    private static (HotPathHarness H, TurnPlannerService Planner) Harness(int obstacles = 0)
    {
        var planner = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        return (new HotPathHarness(PassTrack.ABLine, Skip.Normal, fieldWorked: false, hasHeadland: true, obstacles, planner), planner);
    }

    [Test]
    public void Switched_off_the_cycle_has_no_planner()
    {
        using var h = new HotPathHarness(PassTrack.ABLine, Skip.Normal, fieldWorked: false);
        h.Drive(126, 130);
        Assert.That(h.Pipeline.PlannerLink, Is.Null);
    }

    [Test]
    public void The_planner_is_made_once_for_the_field_and_track_not_every_fix()
    {
        var (h, planner) = Harness();
        using var _ = h;
        h.Drive(126, 127);
        var inputs = planner.Inputs;
        Assert.That(inputs, Is.Not.Null);
        Assert.That(inputs!.Rig.PassSpacing, Is.EqualTo(HotPathHarness.ToolWidth));
        Assert.That(inputs.Settings.Radius, Is.EqualTo(8));
        Assert.That(inputs.Field.WorkArea, Is.Not.Null, "the operator's headland");

        h.Drive(127, 180);
        Assert.That(planner.Inputs, Is.SameAs(inputs), "the same inputs, fix after fix");
    }

    [Test]
    public void The_tractor_is_located_on_its_stretch_and_the_end_ahead_comes_nearer()
    {
        var (h, planner) = Harness();
        using var _ = h;
        h.Drive(126, 127);
        Until(() => planner.Planner);

        h.Drive(127, 150);
        var at150 = h.Pipeline.PlannerLink!.Here!;
        h.Drive(150, 170);
        var at170 = h.Pipeline.PlannerLink!.Here!;

        Assert.That(at150.Stretch?.Pass, Is.EqualTo(HotPathHarness.Pass));
        Assert.That(at150.EndAhead, Is.EqualTo(EndCause.Fence));
        Assert.That(at150.ToEnd - at170.ToEnd, Is.EqualTo(20).Within(1), "20 m nearer the end after 20 m");
    }

    [Test]
    public void A_nudge_another_tool_width_or_a_drive_through_obstacle_makes_a_new_planner()
    {
        var (h, planner) = Harness(obstacles: 4);
        using var _ = h;
        h.Drive(126, 127);
        var first = planner.Inputs!;
        Assert.That(first.Field.Obstacles, Has.Count.EqualTo(4));

        h.Pipeline.SetActiveTrack(h.Track, HotPathHarness.Pass, 0.5);
        h.Drive(127, 128);
        var nudged = planner.Inputs!;
        Assert.That(nudged, Is.Not.SameAs(first));
        Assert.That(nudged.Track.Nudge, Is.EqualTo(0.5));

        h.Boundary.InnerBoundaries[0].IsDriveThrough = true;
        h.Drive(128, 129);
        Assert.That(planner.Inputs!.Field.Obstacles, Has.Count.EqualTo(3));

        var config = Models.Configuration.ConfigurationStore.Instance;
        config.Tool.Overlap = 0.5;
        h.Drive(129, 130);
        Assert.That(planner.Inputs!.Rig.PassSpacing, Is.EqualTo(HotPathHarness.ToolWidth - 0.5));
    }

    [Test]
    public void Max_Turn_Length_is_the_operators_setting_and_a_change_makes_a_new_planner()
    {
        var (h, planner) = Harness();
        using var _ = h;
        var config = Models.Configuration.ConfigurationStore.Instance;
        h.Drive(126, 127);
        Assert.That(planner.Inputs!.Settings.MaxTurnLength, Is.EqualTo(config.Guidance.MaxTurnLength));

        var first = planner.Inputs!;
        config.Guidance.MaxTurnLength = 180;
        h.Drive(127, 128);
        Assert.That(planner.Inputs, Is.Not.SameAs(first));
        Assert.That(planner.Inputs!.Settings.MaxTurnLength, Is.EqualTo(180));
    }

    [Test]
    public void The_field_gone_lets_the_planner_go()
    {
        var (h, planner) = Harness();
        using var _ = h;
        h.Drive(126, 127);
        Until(() => planner.Planner);

        h.Pipeline.SetBoundary(null);
        h.Drive(127, 128);
        Assert.That(planner.Inputs, Is.Null);
        Assert.That(planner.Planner, Is.Null);
        Assert.That(h.Pipeline.PlannerLink!.Here, Is.Null);
    }

    [Test]
    public void A_question_is_answered_on_the_worker_and_called_off_when_the_inputs_change()
    {
        var (h, planner) = Harness();
        using var _ = h;
        h.Drive(126, 127);
        var made = Until(() => planner.Planner);
        h.Drive(127, 130);

        var link = h.Pipeline.PlannerLink!;
        var here = link.Here!;
        var to = made.Stretches(HotPathHarness.Pass + 1)[0];
        var request = new TurnRequest(here.Stretch!.Value, Along.WithTrack, to.Id, Along.AgainstTrack, here.S + TurnAsk.Ahead);
        var question = link.Ask(request);
        Assert.That(Until(() => question.Answer).Path, Is.Not.Null);
        Assert.That(link.Question, Is.SameAs(question));

        planner.HoldWorker();
        // A turn that must leave later than the one found is searched (the same asked again is answered from the
        // planner's table of turns, with nothing to call off).
        var second = link.Ask(request with { NotBefore = question.Answer!.LeavesAt + 1 });
        Assert.That(question.IsDone, Is.True, "the first is answered and kept as it was");
        h.Pipeline.SetActiveTrack(h.Track, HotPathHarness.Pass, 0.3);
        h.Drive(130, 131);
        planner.ReleaseWorker();
        Until(() => second.IsDone ? "" : null);
        Assert.That(second.IsDropped, Is.True, "asked of the planner before the nudge");
        Assert.That(link.Question, Is.Null);
    }
}
