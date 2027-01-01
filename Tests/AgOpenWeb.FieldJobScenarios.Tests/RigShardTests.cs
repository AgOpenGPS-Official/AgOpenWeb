// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The rig jobs run in three shards on their own runners (<see cref="RigJobScenarioTests.Shards"/>). Every job runs in
/// exactly one, and the lists name only jobs that exist: a code renamed or removed would leave its shard short without
/// a word.
/// </summary>
[TestFixture]
[Category("Unit")]
public class RigShardTests
{
    [Test]
    public void Every_rig_job_runs_in_exactly_one_shard()
    {
        var codes = RigJobs.Jobs().Select(j => j.Code).ToList();
        foreach (var code in codes)
            Assert.That(new[] { "1", "2", "3" }.Count(s => RigJobScenarioTests.InShard(s, code)), Is.EqualTo(1), code);
        Assert.That(codes.Where(c => RigJobScenarioTests.InShard(null, c)), Is.EquivalentTo(codes), "no shard runs every job");
    }

    [Test]
    public void The_shard_lists_name_only_rig_jobs()
    {
        var codes = RigJobs.Jobs().Select(j => j.Code).ToHashSet();
        Assert.That(RigJobScenarioTests.Shards.SelectMany(s => s).Where(c => !codes.Contains(c)), Is.Empty);
    }
}
