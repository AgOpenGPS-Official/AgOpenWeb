// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// What the planner costs (step 1.9 of Plans/UTURN_PLANNER_BUILD_PLAN.md): time and allocation for making a
/// planner and for each question, on one sample that is the same on every machine, with a digest of every answer
/// so two machines can be shown to answer alike.
/// </summary>
[TestFixture]
public class PlannerCostTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>One question of the sample: a turn from the end of a stretch onto the nearest stretch of the pass beside.</summary>
    public sealed record Asked(string Table, StretchId From, Along Way, StretchId To, Along LandWay, double At);

    public sealed record Cost(string What, string Kind, double Ms, long Bytes, int Poses, string Answer);

    /// <summary>The sample: one table in <paramref name="everyTable"/> of the corpus (field, track, rig, fence), and
    /// of each some <paramref name="perTable"/> turns spread over its passes.</summary>
    public static List<Cost> Measure(int everyTable, int perTable, Action<string>? say = null)
    {
        var costs = new List<Cost>();
        var tables = PlannerCorpus.Cases().Where(c => c.ModeName == PlannerCorpus.Modes[0].Name).Where((_, i) => i % everyTable == everyTable / 2).ToList();
        // Once before anything is timed: the first call pays for the code being made ready.
        TurnPlanner.Make(Rounded(tables[0].Inputs));
        foreach (var c in tables)
        {
            string kind = (c.Field.Obstacles.Count > 0 ? "obstacles" : "open") + (c.Field.Tracks[c.Track].Points.Count > 2 ? ", curve" : ", AB");
            string id = c.Id[..c.Id.LastIndexOf('|')];
            var inputs = Rounded(c.Inputs);
            long b0 = GC.GetTotalAllocatedBytes(true); var sw = Stopwatch.StartNew();
            var planner = TurnPlanner.Make(inputs);
            double ms = sw.Elapsed.TotalMilliseconds; long bytes = GC.GetTotalAllocatedBytes(true) - b0;
            if (planner.PassRange is not { } range) continue;
            var table = new StringBuilder();
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var st in planner.Stretches(k)) table.Append(F($"{k}.{st.Id.Index}:{st.From:F2}..{st.To:F2}:{st.Low.Cause}{st.Low.CanLand}:{st.High.Cause}{st.High.CanLand};"));
            costs.Add(new Cost(id, "make, " + kind, ms, bytes, range.Highest - range.Lowest + 1, table.ToString()));
            // The pass lines to the last bit: they come from the app's curve code, which uses the system's sine and
            // cosine. Kept out of the digest; a difference here is a difference in what the planner was given.
            long bits = 0;
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var st in planner.Stretches(k))
                    for (double at = st.From; at <= st.To; at += 7)
                    {
                        var on = planner.PointOn(k, at, Along.WithTrack);
                        bits = unchecked(bits * 31 + BitConverter.DoubleToInt64Bits(on.Easting) * 7 + BitConverter.DoubleToInt64Bits(on.Northing));
                    }
            costs.Add(new Cost(id, "lines, " + kind, 0, 0, 0, F($"{bits}")));

            var all = new List<Asked>();
            for (int k = range.Lowest; k <= range.Highest; k++)
                foreach (var from in planner.Stretches(k))
                    foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                        foreach (int step in new[] { -1, 1 })
                        {
                            if (from.Low.Cause == EndCause.NoEnd) continue;
                            var landWay = (Along)(-(int)way);
                            var end = planner.PointOn(k, from.Exit(way), way);
                            Stretch? to = null; double gap = double.MaxValue;
                            foreach (var s in planner.Stretches(k + step))
                            {
                                double d = GeometryMath.Distance(planner.PointOn(k + step, s.Entry(landWay), landWay), end);
                                if (d < gap) { gap = d; to = s; }
                            }
                            if (to != null) all.Add(new Asked(id, from.Id, way, to.Id, landWay, from.Exit(way) - (int)way * Math.Min(60, from.Length)));
                        }
            int every = Math.Max(1, all.Count / perTable);
            for (int i = every / 2; i < all.Count; i += every)
            {
                var q = all[i];
                var drive = new DriveState(new HashSet<StretchId> { q.From }, q.To.Pass > q.From.Pass ? 1 : -1);
                long a0 = GC.GetAllocatedBytesForCurrentThread(); sw.Restart();
                var next = planner.Next(q.From, q.Way, PlannerCorpus.Modes[0].Mode, drive);
                ms = sw.Elapsed.TotalMilliseconds; bytes = GC.GetAllocatedBytesForCurrentThread() - a0;
                costs.Add(new Cost(F($"{id} {q.From}"), "next", ms, bytes, 0, string.Join(",", next.Candidates.Select(n => F($"{n.Stretch}{(int)n.Way}"))) + next.End));

                var pose = planner.PointOn(q.From.Pass, q.At, q.Way);
                a0 = GC.GetAllocatedBytesForCurrentThread(); sw.Restart();
                var turn = planner.Turn(TurnAsk.From(planner, pose, q.From, q.Way, q.To, q.LandWay));
                ms = sw.Elapsed.TotalMilliseconds; bytes = GC.GetAllocatedBytesForCurrentThread() - a0;
                string answer = turn.Path is { } path
                    ? F($"{path.Count} points, {turn.Length:F2} m, leaves {turn.LeavesAt:F2}, lands {turn.LandsAt:F2}, ends {path[^1].Easting:F2} {path[^1].Northing:F2}, {turn.Report.Poses} poses")
                    : F($"{turn.Refusal!.Reason} {turn.Refusal.Have:F2} {turn.Refusal.Needed:F2}, {turn.Report.Poses} poses");
                costs.Add(new Cost(F($"{id} {q.From} {q.Way} -> {q.To}"), (turn.Path != null ? "turn" : turn.Report.Poses > 0 ? "no turn, searched" : "no turn, not searched") + ", " + kind, ms, bytes, turn.Report.Poses, answer));
            }
            say?.Invoke(F($"{id}: made in {costs.Last(x => x.What == id).Ms:F0} ms"));
        }
        return costs;
    }

    /// <summary>The same inputs to the micrometre. The corpus makes its fields with the system's sine and cosine
    /// (and the farm's from latitude and longitude), which differ in the last place from one machine to another;
    /// rounded, two machines are asked the same question.</summary>
    private static PlannerInputs Rounded(PlannerInputs inputs)
    {
        static double R(double v) => Math.Round(v * 1e6) / 1e6;
        static List<Vec2> Ring(IReadOnlyList<Vec2> ring) => ring.Select(p => new Vec2(R(p.Easting), R(p.Northing))).ToList();
        return inputs with
        {
            Field = inputs.Field with { Fence = Ring(inputs.Field.Fence), Obstacles = inputs.Field.Obstacles.Select(o => (IReadOnlyList<Vec2>)Ring(o)).ToList(), WorkArea = inputs.Field.WorkArea is { } w ? Ring(w) : null },
            Track = inputs.Track with { Points = inputs.Track.Points.Select(p => new Vec3(R(p.Easting), R(p.Northing), R(p.Heading))).ToList() },
        };
    }

    private static string Digest(IEnumerable<Cost> costs)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", costs.Where(c => !c.Kind.StartsWith("lines")).Select(c => c.What + "=" + c.Answer)))))[..16];
    }

    private static void Report(List<Cost> costs)
    {
        Console.WriteLine(F($"{Environment.ProcessorCount} processors, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}; {costs.Count} measurements; answers {Digest(costs)}"));
        Console.WriteLine(F($"{"",-34}{"count",6}{"half",9}{"90 %",9}{"99 %",9}{"most",9}  ms |{"half",8}{"most",9}  kB |{"half",7}{"most",7}  poses"));
        foreach (var g in costs.Where(c => !c.Kind.StartsWith("lines")).GroupBy(c => c.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Concat(costs.Where(c => c.Kind.StartsWith("turn") || c.Kind.StartsWith("no turn, searched")).GroupBy(_ => "every search")))
        {
            var ms = g.Select(c => c.Ms).OrderBy(x => x).ToList(); var kb = g.Select(c => c.Bytes / 1024.0).OrderBy(x => x).ToList(); var poses = g.Select(c => c.Poses).OrderBy(x => x).ToList();
            double At(List<double> v, double share) => v[Math.Min(v.Count - 1, (int)(v.Count * share))];
            Console.WriteLine(F($"{g.Key,-34}{g.Count(),6}{At(ms, 0.5),9:F2}{At(ms, 0.9),9:F2}{At(ms, 0.99),9:F2}{ms[^1],9:F2}     |{At(kb, 0.5),8:F0}{kb[^1],9:F0}     |{poses[poses.Count / 2],7}{poses[^1],7}"));
        }
        foreach (var c in costs.Where(c => c.Kind.Contains("turn")).OrderByDescending(c => c.Ms).Take(5))
            Console.WriteLine(F($"  slowest: {c.Ms:F0} ms, {c.Bytes / 1024:F0} kB: {c.What}: {c.Answer}"));
        if (Environment.GetEnvironmentVariable("PLANNER_COST_OUT") is { Length: > 0 } file)
            File.WriteAllLines(file, costs.Select(c => F($"{c.What}\t{c.Kind}\t{c.Ms:F3}\t{c.Bytes}\t{c.Poses}\t{(c.Kind.StartsWith("make") ? Digest(new[] { c }) : c.Answer)}")));
    }

    // The budgets, from the figures of step 1.9 (Plans/UTURN_PLANNER_BUILD_PLAN.md): about twice the most measured.
    // In what does not depend on the machine: bytes and poses. Time is measured, and is not a gate.
    private const long MakeBytes = 32L << 20, SearchBytes = 5L << 20, NextBytes = 16L << 10;

    [Test]
    public void The_planner_keeps_its_budgets()
    {
        var costs = Measure(everyTable: 60, perTable: 6);
        Assert.That(costs.Count(c => c.Kind.StartsWith("turn")), Is.GreaterThan(80));
        Cost Most(string kind) => costs.Where(c => c.Kind.StartsWith(kind)).MaxBy(c => c.Bytes)!;
        Console.WriteLine(F($"most: make {Most("make").Bytes >> 10} kB, a search {costs.Where(c => c.Poses > 0 && !c.Kind.StartsWith("make")).Max(c => c.Bytes) >> 10} kB, next {Most("next").Bytes} bytes"));
        Assert.That(Most("make").Bytes, Is.LessThan(MakeBytes), Most("make").What);
        foreach (var c in costs.Where(c => c.Kind.Contains("turn")))
        {
            Assert.That(c.Bytes, Is.LessThan(SearchBytes), c.What);
            Assert.That(c.Poses, Is.LessThanOrEqualTo(new SearchOptions().MaxPoses), c.What);
        }
        Assert.That(Most("next").Bytes, Is.LessThan(NextBytes), Most("next").What);
    }

    [Test, Explicit("the figures of step 1.9: some minutes here, half an hour on a Raspberry Pi 4B")]
    public void What_the_planner_costs() => Report(Measure(everyTable: 12, perTable: 8, s => TestContext.Progress.WriteLine(s)));
}
