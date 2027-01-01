// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A parallel loop leaves thread-pool threads free: the 100 Hz control tick, the GPS cycle and the web
/// broadcast run on the pool. The planner's table of a 734-pass field, built with no limit, held every
/// pool thread of a 4-core CM4 for 2.7 s, and the tick, the GPS and the page stopped with it.
/// </summary>
[TestFixture]
public class PlannerThreadsTests
{
    [TestCase(1, 1)]
    [TestCase(2, 1)]
    [TestCase(3, 1)]
    [TestCase(4, 2)]
    [TestCase(8, 6)]
    public void A_loop_leaves_two_threads_free_and_always_has_one(int processors, int threads)
    {
        Assert.That(PlannerThreads.For(processors), Is.EqualTo(threads));
    }

    private static readonly Regex ParallelLoop = new(@"\bParallel\.(For|ForEach|Invoke)\b|\.AsParallel\(\)", RegexOptions.Compiled);

    [Test]
    public void Every_parallel_loop_in_the_shared_code_has_a_thread_limit()
    {
        var root = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AgOpenWeb.sln"))) root = root.Parent;
        Assert.That(root, Is.Not.Null, "the repository root (AgOpenWeb.sln) was not found");

        var unbounded = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "Shared"), "*.cs", SearchOption.AllDirectories))
        {
            var sep = Path.DirectorySeparatorChar;
            if (file.Contains($"{sep}bin{sep}") || file.Contains($"{sep}obj{sep}")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (ParallelLoop.IsMatch(lines[i]) && !lines[i].Contains("PlannerThreads.Options"))
                    unbounded.Add($"{Path.GetFileName(file)}:{i + 1}  {lines[i].Trim()}");
        }

        Assert.That(unbounded, Is.Empty,
            "A parallel loop with no thread limit takes every pool thread while it runs, and the control tick, " +
            "the GPS cycle and the broadcast wait for it. Pass PlannerThreads.Options (or a limit of your own and " +
            "add it here):\n  " + string.Join("\n  ", unbounded));
    }
}
