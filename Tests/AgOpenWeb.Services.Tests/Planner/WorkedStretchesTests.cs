// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Tests.Performance;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>Step 2.3 of Plans/UTURN_PLANNER_BUILD_PLAN.md, the drive's state: a stretch is worked when
/// the coverage map or the driving on AutoSteer covers all of it but the landing room (the
/// maintainer, 2026-12-06).</summary>
[TestFixture]
public class WorkedStretchesTests
{
    private static readonly List<Vec2> Square = new() { new(0, 0), new(300, 0), new(300, 300), new(0, 300) };

    /// <summary>A field 300 m square, an AB line north along its west side, a 6 m tool (pass k is 20 + (k + 0.5) x 6 east).</summary>
    private static TurnPlanner Box(double toolOffset = 0) => TurnPlanner.Make(new PlannerInputs(
        new PlannerField(Square, false, Array.Empty<IReadOnlyList<Vec2>>()),
        new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
        new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 6, toolOffset, -1, 0, 0, 0), 6),
        new TurnSettings(6, 2, TurnSettings.DefaultMaxTurnLength)));

    private static int StretchCount(ITurnPlanner p)
    {
        var (lo, hi) = p.PassRange!.Value;
        return Enumerable.Range(lo, hi - lo + 1).Sum(k => p.Stretches(k).Count);
    }

    private static WorkedStretches LookedAt(ITurnPlanner p, Func<double, double, bool>? covered, int fixes = 200)
    {
        var w = new WorkedStretches();
        w.Use(p);
        for (int i = 0; i < fixes; i++) w.Look(covered);
        return w;
    }

    /// <summary>The pass line's easting for pass k.</summary>
    private static double PassE(int k) => 20 + (k + 0.5) * 6;

    [Test]
    public void Nothing_covered_nothing_worked_and_everything_covered_everything_worked()
    {
        var p = Box();
        Assert.That(LookedAt(p, (_, _) => false).Worked, Is.Empty);
        Assert.That(LookedAt(p, null).Worked, Is.Empty, "no coverage map at all");
        Assert.That(LookedAt(p, (_, _) => true).Worked, Has.Count.EqualTo(StretchCount(p)));
    }

    [Test]
    public void All_but_the_landing_room_covered_is_worked_more_left_is_not()
    {
        var p = Box();
        var s = p.Stretches(10)[0];
        Assert.That(s.Length, Is.GreaterThan(200));
        double mid = (s.From + s.To) / 2;
        // Northing is the distance along an AB line north from (20, 50): the pass starts at s = 0 at northing 50.
        bool Gap(double n, double gap) => Math.Abs(n - 50 - mid) > gap / 2;

        var w = new WorkedStretches();
        w.Use(p);
        Assert.That(w.LookAt(s.Id, (e, n) => Gap(n, 15)), Is.True, "15 m left");
        w.Use(null); w.Use(p);
        Assert.That(w.LookAt(s.Id, (e, n) => Gap(n, 30)), Is.False, "30 m left: taken over part-way");
    }

    /// <summary>The field job harness, J1 (2026-12-12; Olival, a 16 m headland, the turn line 2 m from the fence): a pass
    /// runs to the turn line and the sections are off in the headland, so 14 m at each end of every pass is never
    /// covered, more than the landing room, and no pass was ever worked by the map. With the passes driven forgotten
    /// (a planner made again) the job turned back onto ground it had sprayed. With a headland, the worked ground is what
    /// lies inside it.</summary>
    [Test]
    public void With_a_headland_a_pass_covered_inside_it_is_worked()
    {
        var headland = new List<Vec2> { new(16, 16), new(284, 16), new(284, 284), new(16, 284) };
        var p = TurnPlanner.Make(new PlannerInputs(
            new PlannerField(Square, false, Array.Empty<IReadOnlyList<Vec2>>(), headland),
            new PlannerTrack(new List<Vec3> { new(20, 50, 0), new(20, 150, 0) }),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, 6, 0, -1, 0, 0, 0), 6),
            new TurnSettings(6, 2, TurnSettings.DefaultMaxTurnLength)));
        var s = p.Stretches(10)[0];
        Assert.That(s.Length, Is.GreaterThan(290), "the pass runs to the turn line, through the headland");
        bool InHeadland(double e, double n) => e > 16 && e < 284 && n > 16 && n < 284;

        var w = new WorkedStretches();
        w.Use(p);
        Assert.That(w.LookAt(s.Id, InHeadland), Is.True, "sprayed everywhere inside the headland line");
        w.Use(null); w.Use(p);
        Assert.That(w.LookAt(s.Id, (e, n) => InHeadland(e, n) && n < 250), Is.False, "34 m inside the headland left");
        // A pass with none of it inside the headland (along the edge) is judged whole, as with no headland.
        var edge = p.Stretches(p.PassRange!.Value.Lowest)[0];
        w.Use(null); w.Use(p);
        Assert.That(w.LookAt(edge.Id, (_, _) => false), Is.False);
        Assert.That(w.LookAt(edge.Id, (_, _) => true), Is.True);
    }

    [Test]
    public void Driven_on_AutoSteer_counts_with_no_coverage_map_and_part_way_does_not()
    {
        var p = Box();
        var s = p.Stretches(10)[0];
        var w = new WorkedStretches();
        w.Use(p);

        void Drive(double from, double to, bool working)
        {
            for (double at = from; at <= to; at += 0.28)
                w.Drove(p.Locate(new Vec2(PassE(10), 50 + at), 10, Along.WithTrack), working);
        }

        Drive(s.From, s.From + s.Length / 2, working: true);
        Assert.That(w.LookAt(s.Id, null), Is.False, "half of it");
        Drive(s.From + s.Length / 2, s.To - 10, working: false);
        Assert.That(w.LookAt(s.Id, null), Is.False, "the rest driven by hand: not this rule's (the map has it)");
        Drive(s.From + s.Length / 2, s.To - 10, working: true);
        Assert.That(w.LookAt(s.Id, null), Is.True, "all but 10 m on AutoSteer");
    }

    [Test]
    public void The_coverage_is_looked_at_on_the_tools_line_beside_a_tractor_with_a_tool_to_one_side()
    {
        var p = Box(toolOffset: 2);
        // Covered only within half a metre of each pass's own line: where the tool runs, not the tractor.
        bool OnPassLine(double e, double n) => Math.Abs((e - 20) / 6 - 0.5 - Math.Round((e - 20) / 6 - 0.5)) * 6 < 0.5;
        Assert.That(LookedAt(p, OnPassLine).Worked, Has.Count.EqualTo(StretchCount(p)));
    }

    [Test]
    public void A_stretch_driven_between_two_planner_turns_is_worked_though_each_turn_leaves_the_pass_inside_it()
    {
        var p = Box();
        var s = p.Stretches(10)[0];
        var w = new WorkedStretches();
        w.Use(p);
        // Landed 25 m in from the start, left 15 m before the end: 40 m not driven straight, more than the 20 m left over.
        for (double at = s.From + 25; at <= s.To - 15; at += 0.28)
            w.Drove(p.Locate(new Vec2(PassE(10), 50 + at), 10, Along.WithTrack), working: true);
        Assert.That(w.LookAt(s.Id, null), Is.False, "the straight driving alone");

        w.TurnDriven(s.Id, Along.WithTrack, landedOn: null);
        Assert.That(w.LookAt(s.Id, null), Is.False, "left by a turn, but not landed on by one: 25 m of its start not driven");
        w.Use(null); w.Use(p);
        for (double at = s.From + 25; at <= s.To - 15; at += 0.28)
            w.Drove(p.Locate(new Vec2(PassE(10), 50 + at), 10, Along.WithTrack), working: true);
        w.TurnDriven(p.Stretches(9)[0].Id, Along.AgainstTrack, landedOn: new NextStretch(s.Id, Along.WithTrack));
        w.TurnDriven(s.Id, Along.WithTrack, landedOn: null);
        Assert.That(w.LookAt(s.Id, null), Is.True, "landed on by a turn and left by one");
    }

    [Test]
    public void A_stretch_left_by_a_turn_driven_whole_is_worked_at_once()
    {
        // The next turn is planned the fix after this one ends: the stretch just finished is in the worked set then, not
        // when the round of looks next comes to it (Couto Ribeira: from pass 23 the app turned straight back onto pass 21
        // stretch 2, just driven, and drove it again).
        var p = Box();
        var s = p.Stretches(10)[0];
        var w = new WorkedStretches();
        w.Use(p);
        w.TurnDriven(p.Stretches(9)[0].Id, Along.AgainstTrack, landedOn: new NextStretch(s.Id, Along.WithTrack));
        for (double at = s.From + 25; at <= s.To - 15; at += 0.28)
            w.Drove(p.Locate(new Vec2(PassE(10), 50 + at), 10, Along.WithTrack), working: true);
        w.TurnDriven(s.Id, Along.WithTrack, landedOn: new NextStretch(p.Stretches(11)[0].Id, Along.AgainstTrack));
        Assert.That(w.Worked, Does.Contain(s.Id));
        Assert.That(w.Worked, Does.Not.Contain(p.Stretches(11)[0].Id), "only landed on");
    }

    [Test]
    public void A_fix_looks_at_no_more_than_its_share_of_the_coverage()
    {
        var p = Box();
        int oneStretch = (int)(300 / WorkedStretches.SampleSpacing) + 1;
        foreach (bool covered in new[] { true, false })
        {
            int lookups = 0;
            var w = new WorkedStretches();
            w.Use(p);
            w.Look((_, _) => { lookups++; return covered; });
            // A stretch started before the share is reached is looked at to its end.
            Assert.That(lookups, Is.LessThanOrEqualTo(WorkedStretches.LookupsPerFix + oneStretch), covered ? "all covered" : "none covered");
        }
    }

    [Test]
    public void Another_planner_starts_again()
    {
        var p = Box();
        var w = LookedAt(p, (_, _) => true);
        Assert.That(w.Worked, Is.Not.Empty);
        w.Use(Box(toolOffset: 1));
        Assert.That(w.Worked, Is.Empty);
    }

    [Test]
    public void Forgotten_nothing_is_worked_and_the_coverage_tells_again()
    {
        var p = Box();
        var w = LookedAt(p, (_, _) => true);
        Assert.That(w.Worked, Has.Count.EqualTo(StretchCount(p)));
        w.Forget();
        Assert.That(w.Worked, Is.Empty);
        for (int i = 0; i < 200; i++) w.Look((_, _) => false);
        Assert.That(w.Worked, Is.Empty, "cleared, it is not covered");
        for (int i = 0; i < 200; i++) w.Look((_, _) => true);
        Assert.That(w.Worked, Has.Count.EqualTo(StretchCount(p)), "worked again, it is seen again");
    }

    // ── In the cycle ────────────────────────────────────────────────────────────────────────────

    [Test, NonParallelizable] // the harness sets the ConfigurationStore singleton
    public void In_the_cycle_a_finished_field_is_all_worked_and_a_pass_driven_part_way_is_not()
    {
        foreach (bool finished in new[] { true, false })
        {
            var planner = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
            using var h = new HotPathHarness(PassTrack.ABLine, Skip.Normal, fieldWorked: finished, planner: planner);
            h.Drive(-200, -199);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (planner.Planner == null && clock.Elapsed < TimeSpan.FromSeconds(60)) Thread.Sleep(10);
            h.Drive(-199, 100);

            var link = h.Pipeline.PlannerLink!;
            var made = planner.Planner!;
            var on = link.Here!.Stretch!.Value;
            if (finished)
                Assert.That(link.Worked, Has.Count.EqualTo(StretchCount(made)));
            else
            {
                Assert.That(link.IsWorked(on), Is.False, "300 of some 450 m driven");
                Assert.That(link.Worked, Is.Empty);
            }
        }
    }

    [Test, NonParallelizable] // the harness sets the ConfigurationStore singleton
    public void In_the_cycle_a_field_whose_coverage_is_cleared_is_unworked()
    {
        // The maintainer's drive of 2026-12-11: the whole field driven, the coverage cleared and the tractor put
        // back at the start to drive it again. Every stretch was still held as worked, and at every end: "No
        // U-turn: the next pass in this mode is not in the field - take over manually at the end of this pass."
        var planner = new TurnPlannerService(NullLogger<TurnPlannerService>.Instance);
        using var h = new HotPathHarness(PassTrack.ABLine, Skip.Normal, fieldWorked: true, planner: planner);
        h.Drive(-200, -199);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (planner.Planner == null && clock.Elapsed < TimeSpan.FromSeconds(60)) Thread.Sleep(10);
        h.Drive(-199, -150);
        var link = h.Pipeline.PlannerLink!;
        Assert.That(link.Worked, Has.Count.EqualTo(StretchCount(planner.Planner!)));

        h.Coverage.ClearAll();
        h.Drive(-150, -140);
        Assert.That(link.Worked, Is.Empty);
    }
}
