// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>The refusals of the nightly of 2027-01-01, as the jobs recorded them (#1077, TURN-REFUSED).</summary>
[TestFixture]
[Category("Unit")]
public class PlannerRefusalTests
{
    private static string Problem(string said) =>
        $"2895.0 s: AgOpenWeb refused the U-turn at the end of pass -9 and asked the operator to take over at the end of the field (\"Status: No U-turn:{said}Take over manually at the end of this pass.\")";

    [TestCase("The next pass has only {have} in the field at this end; {needed} is needed to turn onto it.have:m=9needed:m=20")]
    [TestCase("The turn would be {needed} long; Max Turn Length is {have}.needed:m=444have:m=400")]
    [TestCase("No turn fits between here and the next pass.")]
    [TestCase("No turn fits between here and the next pass.With half the distance from boundary a turn would fit here.")]
    [TestCase(" the tractor is past the end of this pass, at an obstacle - take over manually.")]
    public void A_limit_the_planner_states_is_not_a_fault(string said) =>
        Assert.That(PlannerRefusal.IsStatedLimit(Problem(said)), Is.True);

    [TestCase("No turn was found in the time allowed.")]
    [TestCase("No turn was found.")]
    public void A_search_that_found_nothing_is_the_planners_shortfall(string said) =>
        Assert.That(PlannerRefusal.IsStatedLimit(Problem(said)), Is.False);

    [Test]
    public void The_reason_is_what_was_said_between_the_heading_and_the_take_over() =>
        Assert.That(PlannerRefusal.Reason(Problem("No turn fits between here and the next pass.")), Is.EqualTo("No turn fits between here and the next pass"));
}
