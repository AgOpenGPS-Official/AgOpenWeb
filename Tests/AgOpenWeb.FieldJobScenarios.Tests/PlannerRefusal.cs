// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// What a refused U-turn is, from what AgOpenWeb told the operator. The planner refuses by its own
/// rules and says which (`TurnPlannerAnswers`, `PlannedDrive`): the next pass has less than the landing
/// room in the field at this end, the turn is longer than the operator's Max Turn Length, no turn fits
/// between here and the next pass, the tractor is past the end of its pass. Each is a limit it states,
/// the operator takes over for that end and the field gets worked; the harness counted every one with
/// ground left as a bug (#1077: J6, 24 refusals on a field of 13 obstacles; W1, a pass with 9 m of the
/// 20 m needed). A search that ran out of time, or one with no reason, is the planner's shortfall.
/// </summary>
public static class PlannerRefusal
{
    private static readonly string[] Limits =
    {
        "is needed to turn onto it",
        "Max Turn Length is",
        "No turn fits between here and the next pass",
        "the tractor is past the end of this pass",
    };

    /// <summary>The refusal names a limit of the planner's rules or the operator's settings.</summary>
    public static bool IsStatedLimit(string said) => Limits.Any(l => said.Contains(l, StringComparison.Ordinal));

    /// <summary>What AgOpenWeb said, the reason only: the text between "No U-turn:" and "Take over".</summary>
    public static string Reason(string problem)
    {
        int q = problem.IndexOf("(\"", StringComparison.Ordinal);
        string said = q >= 0 ? problem[(q + 2)..].TrimEnd(')', '"') : problem;
        said = said.Replace("Status: ", "", StringComparison.Ordinal).Replace("No U-turn:", "", StringComparison.Ordinal);
        int t = said.IndexOf("Take over", StringComparison.OrdinalIgnoreCase);
        return (t > 0 ? said[..t] : said).Trim(' ', '.', '-');
    }
}
