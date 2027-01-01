// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The planner on the job's clock without a rig (#1077, item 2): an answer takes the fixes the Pi 4B takes for
/// its poses, whatever the machine running the harness, and only the job's fixes move it.
/// </summary>
[TestFixture]
[Category("Unit")]
public class PlannerClockTests
{
    private static TurnAnswer Searched(int poses) =>
        TurnAnswer.Refused(new TurnRefusal(RefusalReason.BudgetSpent), new SearchReport(poses, Stop: SearchStop.Budget));

    [Test]
    public void A_search_takes_the_fixes_the_Pi_takes_for_its_poses()
    {
        // 10,000 poses a second on the Pi: 1,000 a fix of 0.1 s.
        Assert.That(PlannerClock.FixesFor(Searched(SearchOptions.DefaultMaxPoses)), Is.EqualTo(5));   // the answer time allowed, 0.5 s
        Assert.That(PlannerClock.FixesFor(Searched(TurnTable.DeepPoses)), Is.EqualTo(50));
        Assert.That(PlannerClock.FixesFor(Searched(1001)), Is.EqualTo(2));
    }

    [Test]
    public void Every_answer_takes_at_least_a_fix()
    {
        Assert.That(PlannerClock.FixesFor(Searched(0)), Is.EqualTo(1));
        Assert.That(PlannerClock.FixesFor(new FirstSide(1, 10, 5)), Is.EqualTo(1));
    }

    [Test]
    public void The_planner_is_made_on_the_jobs_clock_unless_the_wall_clock_is_asked_for()
    {
        var had = Environment.GetEnvironmentVariable("AGOPENWEB_PLANNER_CLOCK");
        try
        {
            Environment.SetEnvironmentVariable("AGOPENWEB_PLANNER_CLOCK", null);
            using (var s = PlannerClock.Make(NullLogger<TurnPlannerService>.Instance))
            {
                Assert.That(s.FixesToAnswer, Is.Not.Null);
                Assert.That(s.FillPosesPerFix, Is.EqualTo(1000));
            }
            Environment.SetEnvironmentVariable("AGOPENWEB_PLANNER_CLOCK", "wall");
            using (var s = PlannerClock.Make(NullLogger<TurnPlannerService>.Instance))
                Assert.That(s.FixesToAnswer, Is.Null);
        }
        finally { Environment.SetEnvironmentVariable("AGOPENWEB_PLANNER_CLOCK", had); }
    }
}
