// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// How many threads the planner's parallel loops (the allowed area's rows, the pass table's passes) may
/// take: two fewer than the machine has, and at least one.
///
/// <para>The loops run on the .NET thread pool, and so do the 100 Hz control tick, the GPS cycle and the
/// web broadcast. A loop with no limit takes every pool thread for as long as it runs: on a 4-core CM4 the
/// table of a 734-pass field held them all for 2.7 s, and the tick, the GPS and the page stopped with it
/// (no PGN 254 to the steer module, "link down" in the browser). Two threads left free keep them running;
/// the table takes longer to make, in the background.</para>
/// </summary>
public static class PlannerThreads
{
    /// <summary>The threads a loop may take on a machine with <paramref name="processorCount"/> processors.</summary>
    public static int For(int processorCount) => Math.Max(1, processorCount - 2);

    /// <summary>The options every parallel loop of the planner runs with.</summary>
    public static readonly ParallelOptions Options = new() { MaxDegreeOfParallelism = For(Environment.ProcessorCount) };
}
