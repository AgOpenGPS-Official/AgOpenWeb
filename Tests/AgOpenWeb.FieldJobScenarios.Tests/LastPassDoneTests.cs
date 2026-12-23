// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// When the operator has driven the last pass to its end after "End of field reached" (<see cref="JobRun.LastPassDone"/>).
/// </summary>
[TestFixture]
[Category("Unit")]
public class LastPassDoneTests
{
    [Test]
    public void A_last_pass_whose_work_starts_far_from_the_landing_is_driven_to_it()
    {
        // #1145, J11 and J4 (Couto Ribeira, 21 m) and C15: "End of field reached" as the last turn lands, in a headland
        // 42 m wide on a slanted end, the cultivated part of the pass more than 40 m ahead. The operator drives on to
        // it; stopped 6 s after the landing, the whole pass was left (8.4 % of the field in J11).
        Assert.That(JobRun.LastPassDone(inWorkSinceEnd: false, outOfWorkS: 10, workWithin40m: false, workAheadInField: true), Is.False);
        Assert.That(JobRun.LastPassDone(inWorkSinceEnd: false, outOfWorkS: 60, workWithin40m: false, workAheadInField: true), Is.False);
    }

    [Test]
    public void With_no_work_ahead_in_the_field_or_the_pass_worked_to_its_end_the_job_is_done()
    {
        // Nothing of the pass ahead in the cultivated area: a pass with no work on it, done once the implement is out.
        Assert.That(JobRun.LastPassDone(false, 7, false, false), Is.True);
        Assert.That(JobRun.LastPassDone(false, 3, false, false), Is.False, "the implement may still be coming in from the turn");
        // Worked, then out of the cultivated area with none of it near ahead: the end of the pass.
        Assert.That(JobRun.LastPassDone(true, 1, false, true), Is.True);
        // Worked, crossing a bite of headland with work just beyond: drives on, for at most 45 s.
        Assert.That(JobRun.LastPassDone(true, 10, true, true), Is.False);
        Assert.That(JobRun.LastPassDone(true, 46, true, true), Is.True);
    }
}
