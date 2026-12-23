// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.FieldJobScenarios.Tests;

/// <summary>
/// The U-turn planner in the job's own time (#1077, item 2). In the app the planner searches on a worker of its
/// own, in wall-clock time; the harness drives 12 to 50 times faster than real time, so there the worker had a
/// twelfth to a fiftieth of the time a tractor gives it: answers came metres late and the table of turns was
/// not filled ahead (its deep round finds the turns a question's own budget does not), and jobs ended on "No
/// turn was found in the time allowed" that a tractor would not see.
/// <para>Here the planner answers as on the slowest hardware supported, in simulated time: a search takes the
/// fixes the Pi 4B takes for its poses (<see cref="SearchOptions.PiPosesPerSecond"/>), one search at a time, and
/// a fix with nothing asked fills the table with the poses the Pi has time for. It runs on the harness's thread,
/// which is the GPS cycle's (the pipeline is in synchronous mode), stepped once a fix before the fix is sent
/// (<see cref="TurnPlannerService.NextFix"/>, as the services' walk rig does). A run is then the same whatever
/// the pace.</para>
/// <para><c>AGOPENWEB_PLANNER_CLOCK=wall</c> keeps the app's worker, for a run that wants answers as late as the
/// pace makes them. Answers that come late on purpose are held by the services' tests
/// (<c>PlannedDriveStateTests</c>).</para>
/// </summary>
public static class PlannerClock
{
    /// <summary>Seconds a fix stands for.</summary>
    private const double FixSeconds = 0.1;

    /// <summary>The poses the Pi searches in one fix.</summary>
    public const double PosesPerFix = SearchOptions.PiPosesPerSecond * FixSeconds;

    /// <summary>The planner on the job's clock (the default), or the app's worker on the wall clock.</summary>
    public static bool Simulated => !string.Equals(Environment.GetEnvironmentVariable("AGOPENWEB_PLANNER_CLOCK"), "wall", StringComparison.OrdinalIgnoreCase);

    /// <summary>The planner service for a rig: on the job's clock, or as the app makes it.</summary>
    public static TurnPlannerService Make(ILogger<TurnPlannerService> logger) => Simulated
        ? new TurnPlannerService(logger, inline: true) { FixesToAnswer = FixesFor, FillPosesPerFix = PosesPerFix }
        : new TurnPlannerService(logger);

    /// <summary>The fixes an answer takes on the Pi: a turn's from the poses its search expanded, at least one.
    /// The other questions (the first turn's side, the help for the operator) have no pose count and take one.</summary>
    public static int FixesFor(object answer) => answer is TurnAnswer a
        ? Math.Max(1, (int)Math.Ceiling(a.Report.Poses / PosesPerFix))
        : 1;
}
