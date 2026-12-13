// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;

namespace AgOpenWeb.Models.Tests;

/// <summary>What the operator is told, as the toast carries it to the page (2.5b of Plans/UTURN_PLANNER_BUILD_PLAN.md).</summary>
[TestFixture]
public class OperatorTextTests
{
    [Test]
    public void A_sentence_with_no_values_is_the_plain_template_as_host_messages_always_were()
    {
        var text = OperatorText.Say("Enable autosteer first");
        Assert.That(text.Wire, Is.EqualTo("Enable autosteer first"));
        Assert.That(text.ToString(), Is.EqualTo("Enable autosteer first"));
        Assert.That(OperatorText.English("Some plain message"), Is.EqualTo("Some plain message"));
    }

    [Test]
    public void Sentences_and_values_go_on_the_wire_and_read_back_in_English()
    {
        var text = OperatorText.Say("No U-turn:")
            .ThenSay("The turn would be {needed} long; Max Turn Length is {have}.", OperatorText.Metres("needed", 55.4), OperatorText.Metres("have", 20))
            .ThenSay("Take over manually at the end of this pass.");
        Assert.That(text.Wire, Is.EqualTo(
            "No U-turn:\u001EThe turn would be {needed} long; Max Turn Length is {have}.\u001Fneeded:m=55\u001Fhave:m=20\u001ETake over manually at the end of this pass."));
        Assert.That(text.ToString(), Is.EqualTo(
            "No U-turn: The turn would be 55 m long; Max Turn Length is 20 m. Take over manually at the end of this pass."));
    }

    [Test]
    public void Words_are_carried_as_they_are()
    {
        var text = OperatorText.Say("No U-turn: the turns could not be planned for this field: {why}", OperatorText.Words("why", "a fence of no area"));
        Assert.That(text.ToString(), Is.EqualTo("No U-turn: the turns could not be planned for this field: a fence of no area"));
    }
}
