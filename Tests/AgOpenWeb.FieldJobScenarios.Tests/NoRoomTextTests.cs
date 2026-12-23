// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// Which of AgOpenWeb's messages ask the operator to drive the pass to its end and take over
/// (<see cref="JobRun.IsNoRoom"/>). The texts are the ones the jobs heard (the toast's lines run together).
/// </summary>
[TestFixture]
[Category("Unit")]
public class NoRoomTextTests
{
    [Test]
    public void No_room_on_the_next_pass_asks_the_operator_to_take_over()
    {
        Assert.That(JobRun.IsNoRoom("Status: No U-turn onto the next pass: none of it is in the field at this end"), Is.True);
        Assert.That(JobRun.IsNoRoom("End of field reached - no room on the next pass at this end"), Is.True);
    }

    [Test]
    public void A_turn_to_a_pass_further_on_is_a_notice_the_operator_drives_on()
    {
        // The turn onto the next pass was refused and the turn taken goes further on (#1084): the turn is made.
        // Read as no room, the operator took over before it and the rest of the field was left (J2, J11, W2).
        Assert.That(JobRun.IsNoRoom("Status: No U-turn onto the next pass:No turn fits between here and the next pass."
            + "The turn goes to a pass further on."), Is.False);
        Assert.That(JobRun.IsNoRoom("Status: No U-turn onto the next pass:The next pass cannot be reached from here."
            + "The turn goes to a pass further on."), Is.False);
    }
}
