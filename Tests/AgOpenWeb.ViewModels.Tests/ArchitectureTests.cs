// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The rules the MainViewModel refactor left (CLAUDE.md, "MainViewModel is the control brain";
/// <c>Plans/Completed/MAINVIEWMODEL_REFACTOR_PLAN.md</c>), checked so they hold without a reviewer
/// remembering them. Each check counts something in the code and compares it with
/// <c>TestData/ArchitectureBudgets.txt</c>: more than the file allows fails, and so does less, so the
/// file follows every improvement and nothing grows back into the room it left.
///
/// A change the file should take (a fix that needs a line in the view model, a service that keeps a
/// static for a stated reason) is made on purpose: <c>AGOPENWEB_UPDATE_ARCHITECTURE=1 dotnet test
/// --filter ArchitectureTests</c>, and the file's diff is reviewed with the change.
/// </summary>
[TestFixture]
public class ArchitectureTests
{
    private const string UpdateVariable = "AGOPENWEB_UPDATE_ARCHITECTURE";

    /// <summary>
    /// A new feature does not add to MainViewModel: its state and logic go in a service, and the view
    /// model only forwards the web command. Its lines (all its partial files) and its instance fields
    /// (its state) may not grow.
    /// </summary>
    [Test]
    public void MainViewModel_does_not_grow() =>
        Check("MainViewModel ",
            "MainViewModel grew. A feature's state and logic go in a service of its own, and the view " +
            "model only forwards the web command to it.");

    /// <summary>A service takes its config and state by injection, not through a static instance.</summary>
    [Test]
    public void No_new_uses_of_the_static_instances() =>
        Check("static ",
            "A static instance is used where it was not. Take ConfigurationStore, ApplicationState, " +
            "PersistentAppState or SensorState by injection (constructor) instead.");

    /// <summary>Services are built by DI (<c>BackendServices</c>), never by the view model.</summary>
    [Test]
    public void The_view_model_builds_no_services() =>
        Check("built by the view model ",
            "The view model builds a service. Register it in RemoteWiring/BackendServices.cs and take it " +
            "in the constructor.");

    /// <summary>A new service states, in its class's doc comment, the thread that owns its state.</summary>
    [Test]
    public void A_new_service_states_its_thread() =>
        Check("no thread stated ",
            "A service's doc comment does not say which thread owns its state. Say it: who writes its " +
            "state, from which thread, who may read it from where, and how a change crosses (a post, a " +
            "snapshot, an intent). See ControlTick or GuidanceStep.");

    /// <summary>
    /// The backend starts and stops the services (<c>WebBackend.StartServices</c>,
    /// <c>StopServices</c>), in a stated order; the view model starts and stops none. Its own timers
    /// are its own.
    /// </summary>
    [Test]
    public void The_view_model_starts_and_stops_no_services()
    {
        var starts = new List<string>();
        foreach (var (file, text) in SourceFiles("Shared/AgOpenWeb.ViewModels"))
            foreach (Match m in ServiceStartStop.Matches(text))
                starts.Add($"{file}: {m.Value}");
        Assert.That(starts, Is.Empty,
            "The view model starts or stops a service; the backend does that, in its stated order " +
            "(WebBackend.StartServices / StopServices).");
    }

    // ---- What is counted --------------------------------------------------------------------

    private static readonly string[] Statics =
        { "ConfigurationStore", "ApplicationState", "PersistentAppState", "SensorState" };

    // `new SomethingService(` in the view model's project.
    private static readonly Regex NewService = new(@"\bnew\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*([A-Z][A-Za-z0-9_]*Service)\s*\(");

    // A field named like a service or a loop, started or stopped.
    private static readonly Regex ServiceStartStop = new(@"\b_[a-zA-Z0-9]+(?:Service|Loop|Pipeline)\??\.(?:Start|Stop)(?:Async)?\s*\(");

    // A service class: its name ends in Service, Step, Rules or Tick.
    private static readonly Regex ServiceClass = new(
        @"^\s*(?:public|internal)\s+(?:sealed\s+|partial\s+|abstract\s+)*class\s+([A-Za-z0-9_]*(?:Service|Step|Rules|Tick))\b",
        RegexOptions.Multiline);

    /// <summary>Everything the checks count, by key.</summary>
    private static SortedDictionary<string, int> Measure()
    {
        var m = new SortedDictionary<string, int>(StringComparer.Ordinal);

        var vm = SourceFiles("Shared/AgOpenWeb.ViewModels").Where(f => Path.GetFileName(f.File).StartsWith("MainViewModel")).ToList();
        m["MainViewModel lines"] = vm.Sum(f => f.Text.Split('\n').Length - (f.Text.EndsWith('\n') ? 1 : 0));
        m["MainViewModel fields"] = typeof(MainViewModel)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length;

        // The statics are defined in Models; their uses elsewhere are what counts.
        foreach (var (file, text) in SourceFiles("Shared", "Platforms").Where(f => !f.File.StartsWith("Shared/AgOpenWeb.Models/")))
            foreach (var name in Statics)
            {
                int n = Regex.Matches(text, $@"\b{name}\.Instance\b").Count;
                if (n > 0) m[$"static {name}.Instance in {file}"] = n;
            }

        foreach (var (file, text) in SourceFiles("Shared/AgOpenWeb.ViewModels"))
            foreach (var g in NewService.Matches(text).GroupBy(x => x.Groups[1].Value))
                m[$"built by the view model {g.Key} in {file}"] = g.Count();

        foreach (var (file, text) in SourceFiles("Shared/AgOpenWeb.Services").Where(f => !f.File.Contains("/Interfaces/")))
        {
            var lines = text.Split('\n');
            foreach (Match c in ServiceClass.Matches(text))
            {
                int at = text[..c.Index].Count(ch => ch == '\n');
                var doc = new List<string>();
                for (int j = at - 1; j >= 0; j--)
                {
                    var l = lines[j].Trim();
                    if (l.StartsWith("///")) doc.Add(l);
                    else if (!l.StartsWith('[')) break; // attributes sit between the comment and the class
                }
                if (!doc.Any(l => l.Contains("thread", StringComparison.OrdinalIgnoreCase)))
                    m[$"no thread stated {c.Groups[1].Value} in {file}"] = 1;
            }
        }
        return m;
    }

    // ---- The budget file --------------------------------------------------------------------

    private static readonly string[] Header =
    {
        "# What ArchitectureTests counts, and the most of each it allows (CLAUDE.md, the MainViewModel rules).",
        "# Made by ArchitectureTests (AGOPENWEB_UPDATE_ARCHITECTURE=1); do not edit by hand. Each line: <count> <what>.",
        "# A count may only go down. The lines under \"static\", \"built by the view model\" and \"no thread stated\"",
        "# are the places that were there when the checks came in; a new one fails.",
    };

    private static void Check(string prefix, string worse)
    {
        var now = Measure();
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllLines(BudgetFile(), Header.Concat(now.Select(kv => $"{kv.Value} {kv.Key}")));
            Assert.Pass($"wrote {now.Count} lines to {BudgetFile()}");
        }

        var budget = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(BudgetFile()).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            int space = line.IndexOf(' ');
            budget[line[(space + 1)..]] = int.Parse(line[..space], System.Globalization.CultureInfo.InvariantCulture);
        }

        var over = now.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)
                                   && kv.Value > budget.GetValueOrDefault(kv.Key))
            .Select(kv => $"  {kv.Key}: {kv.Value} (allowed {budget.GetValueOrDefault(kv.Key)})").ToList();
        var under = budget.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)
                                       && now.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"  {kv.Key}: {now.GetValueOrDefault(kv.Key)} (allowed {kv.Value})").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(over, Is.Empty, () => worse + "\nIf it is meant, run again with " + UpdateVariable +
                "=1 and say why in the review.\n" + string.Join("\n", over));
            Assert.That(under, Is.Empty, () => "Better than the budget: lower it so it stays there. Run again with " +
                UpdateVariable + "=1 and commit TestData/ArchitectureBudgets.txt.\n" + string.Join("\n", under));
        });
    }

    // ---- Files ------------------------------------------------------------------------------

    /// <summary>The .cs files under the folders (from the repository root), with their paths from
    /// the root in forward slashes; bin and obj left out.</summary>
    private static IEnumerable<(string File, string Text)> SourceFiles(params string[] folders)
    {
        string root = RepoRoot();
        foreach (var folder in folders)
        {
            string dir = Path.Combine(root, folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                if (rel.Contains("/bin/") || rel.Contains("/obj/")) continue;
                yield return (rel, File.ReadAllText(f).Replace("\r\n", "\n"));
            }
        }
    }

    private static string BudgetFile([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "TestData", "ArchitectureBudgets.txt");

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
