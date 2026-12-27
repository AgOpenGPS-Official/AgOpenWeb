// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// Whole jobs with the testers' rigs and tracks (<see cref="RigJobs"/>): implements shifted to
/// one side, a curve recorded by driving, a wide implement skipping rows. Long, so
/// [Category("Scenario")]. Switches: AGOPENWEB_SCENARIO_ONLY=J8,J10 picks jobs;
/// AGOPENWEB_SCENARIO_REPORT=path.md; AGOPENWEB_SCENARIO_PACE=ms per fix (8); AGOPENWEB_RIG_SHARD=1, 2 or 3
/// runs a third of the jobs (<see cref="Shards"/>).
/// </summary>
[TestFixture]
[Category("Scenario")]
[NonParallelizable]
public class RigJobScenarioTests
{
    public const string Title = "Rig job scenarios: offset implements, a recorded curve, skip rows, a tester's own rigs, a combine, TBT, a spreader, a harrow, a plough, a roller";
    public const string Intro =
        "The field job harness with the rigs and tracks testers use: a mower shifted 2.5 m to one side of the tractor (mounted, and " +
        "trailed), a curve recorded by driving it, a 21 m implement skipping a row at every U-turn, a tester's own tractor with the front " +
        "sprayer of unequal sections and the semi-mounted drill (with the settings the suggested-settings page gives them), a combine, a seed drill behind its tank (TBT), a manure spreader, a disc harrow, a reversible plough and a seeding roller on a bar on the lift arms. The careful operator, the same " +
        "simulated machine, emulated machine module and truth coverage as the field jobs; on these jobs the implement is also measured " +
        "against the pass it should be on. Codes and job names stay the same from run to run, so two reports can be diffed.";

    /// <summary>
    /// The jobs of shards 1 and 2, for the workflow's three runners (job-scenarios.yml, rig-1 to rig-3). Run one after
    /// another they took 100 min, the longest job of a harness round by twice, and it held the round to 168 min. Split
    /// by the simulated minutes each took (night of 27 Dec 2026): 1 = J15 163, J19 108, J11 31, J13 24 (326); 2 = J14
    /// 129, J10 126, J16 39 (294). Shard 3 is every other job (J8, J9, J12, J17, J18, J20: 342), so a new job runs
    /// there without being listed; move one here when shard 3 grows past the others.
    /// </summary>
    public static readonly string[][] Shards = { new[] { "J15", "J19", "J11", "J13" }, new[] { "J14", "J10", "J16" } };

    /// <summary>Whether <paramref name="code"/> is in AGOPENWEB_RIG_SHARD's shard (every job without one).</summary>
    public static bool InShard(string? shard, string code) => shard switch
    {
        null or "" => true,
        "1" => Shards[0].Contains(code),
        "2" => Shards[1].Contains(code),
        "3" => !Shards.Any(s => s.Contains(code)),
        _ => throw new ArgumentException($"AGOPENWEB_RIG_SHARD={shard}: 1, 2 or 3"),
    };

    [Test]
    [CancelAfter(9_000_000)]
    public async Task Rig_jobs(CancellationToken ct)
    {
        // The field jobs' lock: every fixture's emulated module binds UDP 8888.
        using var exclusive = FieldJobScenarioTests.OneRunAtATime();
        await Jobs.RunFixtureAsync(RigJobs.Jobs()
            .Where(j => InShard(Environment.GetEnvironmentVariable("AGOPENWEB_RIG_SHARD"), j.Code)).Select(j => ("Careful", j)), "rig-job-scenarios-report.md", j => j.ToMarkdown(Title, Intro), ct);
    }
}
