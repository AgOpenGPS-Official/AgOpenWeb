// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Every turn of the corpus, one line each, for comparing two builds of the planner
/// (Plans/UTURN_WIDE_TURN_PLAN.md): from every stretch end, both sides, onto the pass one, two and three over.
/// A line holds a print of the turn's path (two builds give the same line when the turn is the same, point for
/// point) and how a wide turn lies to the line it should run along (the turn line with its corners rounded at the
/// radius, <see cref="EdgeLine"/>; beside a hard fence the line the rig can drive): how far the turn line bends
/// between the two passes, and how much of the turn is not on the line, on the two passes or a bend at the radius
/// (<see cref="OffTheLine"/>).
/// <para>Explicit, for a spot instance. <c>TURNS_OUT</c> names the folder (one file per field, track, rig and
/// fence, written when it is done: a run that is stopped goes on from the files it finds);
/// <c>TURNS_EVERY</c> takes one of that many, <c>TURNS_ONLY</c> the ones whose name holds it;
/// <c>TURNS_EDGE=0</c> asks with the wide turn along the edge off (<see cref="SearchOptions.AlongTheEdge"/>):
/// the search's own turns, the base the turns along the edge are compared with.</para>
/// </summary>
[TestFixture]
public class EveryTurnOfTheCorpusTests
{
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public const string Header = "setup\tpass\tstretch\tway\tto\ttoStretch\tover\twide\tcause\tlandCause\tresult\tunworked\tlandBack\tlength\tplain\tlineOut\tlineIn\tfarthest\toff\tposes\tfound\tprint";

    /// <summary>A point of a turn is further from the line and the passes than this: not on them, metres.</summary>
    private const double Off = 0.5;

    // Further from the line than this is not measured, metres.
    private const double Far = 30;

    [Test, Explicit("every turn of the corpus: hours of processor time, for a spot instance; TURNS_OUT names the folder")]
    public void Every_turn_of_the_corpus()
    {
        string dir = Environment.GetEnvironmentVariable("TURNS_OUT") is { Length: > 0 } d ? d : Path.Combine(Path.GetTempPath(), "turns-of-the-corpus");
        Directory.CreateDirectory(dir);
        int every = int.TryParse(Environment.GetEnvironmentVariable("TURNS_EVERY"), out int e) && e > 0 ? e : 1;
        string? only = Environment.GetEnvironmentVariable("TURNS_ONLY");

        var setups = (from field in PlannerCorpus.Fields
                      from track in Enumerable.Range(0, field.Tracks.Count)
                      from rig in PlannerCorpus.Rigs.Concat(PlannerCorpus.BigRigs)
                      from hard in new[] { false, true }
                      select (field, track, rig, hard))
            .Where((_, i) => i % every == 0)
            .Select(s => (Id: $"{s.field.Name}|{s.field.Tracks[s.track].Name}|{s.rig.Name}|{(s.hard ? "hard" : "soft")}", s.field, s.track, s.rig, s.hard))
            .Where(s => string.IsNullOrEmpty(only) || s.Id.Contains(only, StringComparison.Ordinal))
            .ToList();

        int done = 0;
        Parallel.ForEach(setups, s =>
        {
            string file = Path.Combine(dir, string.Concat(s.Id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_')) + ".tsv");
            if (!File.Exists(file))
            {
                var inputs = PlannerCorpus.Inputs(s.field, s.track, s.rig, s.hard);
                if (Environment.GetEnvironmentVariable("TURNS_EDGE") == "0") inputs = inputs with { Search = inputs.Search with { AlongTheEdge = false } };
                var lines = Lines(s.Id, inputs);
                File.WriteAllLines(file + ".part", lines.Prepend(Header));
                File.Move(file + ".part", file);
            }
            Console.WriteLine(F($"{Interlocked.Increment(ref done)}/{setups.Count} {s.Id}"));
        });
        Assert.That(done, Is.EqualTo(setups.Count));
    }

    [Test]
    public void A_wide_turn_on_a_square_end_is_on_the_turn_line_and_a_narrow_one_is_not_measured()
    {
        // 200 x 300 m, the passes up it: every end is square to them, and the turn line straight.
        var fence = new List<Vec2> { new(0, 0), new(200, 0), new(200, 300), new(0, 300) };
        var track = new List<Vec3> { new(100, 50, 0), new(100, 250, 0) };
        var rig = PlannerCorpus.Rigs.First(r => r.Name == "21m-r8");
        var field = new CorpusField("square", fence, Array.Empty<IReadOnlyList<Vec2>>(), new[] { ("AB", (IReadOnlyList<Vec3>)track) });
        var lines = Lines("square", PlannerCorpus.Inputs(field, 0, rig, false)).Select(l => l.Split('\t')).ToList();

        var wide = lines.Where(l => l[7] == "1" && l[10] == "turn").ToList();
        Assert.That(wide, Is.Not.Empty);
        foreach (var l in wide)
        {
            Assert.That(double.Parse(l[15], CultureInfo.InvariantCulture), Is.LessThan(0.5), "the turn line is straight: " + string.Join(' ', l));
            Assert.That(double.Parse(l[18], CultureInfo.InvariantCulture), Is.Zero, "it is on the line: " + string.Join(' ', l));
            Assert.That(double.Parse(l[18], CultureInfo.InvariantCulture), Is.Zero);
            Assert.That(l[20], Is.EqualTo("0"), "along the edge, not searched: " + string.Join(' ', l));
        }
        Assert.That(Lines("square", PlannerCorpus.Inputs(field, 0, PlannerCorpus.Rigs.First(r => r.Name == "3m-r6"), false))
            .Select(l => l.Split('\t')).Where(l => l[10] == "turn"), Has.All.Matches<string[]>(l => l[7] == "0" && l[17] == ""));
    }

    /// <summary>The turns of one planner, a line each.</summary>
    internal static List<string> Lines(string id, PlannerInputs inputs)
    {
        var lines = new List<string>();
        var planner = TurnPlanner.Make(inputs);
        if (planner.PassRange is not { } range) return lines;
        double r = inputs.Settings.Radius, fromBoundary = inputs.Settings.DistanceFromBoundary;
        var area = planner.Area;
        for (int pass = range.Lowest; pass <= range.Highest; pass++)
            foreach (var from in planner.Stretches(pass))
                foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                {
                    if (!from.Allows(way) || from.EndAhead(way).Cause == EndCause.NoEnd) continue;
                    var land = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
                    var exit = planner.PointOn(pass, from.Exit(way), way);
                    foreach (int side in new[] { -1, 1 })
                        for (int over = 1; over <= 3; over++)
                        {
                            // The stretch of the other pass whose end to land at is nearest this end.
                            Stretch? to = null;
                            double nearest = double.MaxValue;
                            foreach (var t in planner.Stretches(pass + side * over))
                            {
                                if (!t.Allows(land)) continue;
                                double dist = GeometryMath.Distance(exit, planner.PointOn(t.Id.Pass, t.Entry(land), land));
                                if (dist < nearest) (nearest, to) = (dist, t);
                            }
                            if (to == null) continue;
                            bool wide = over * inputs.Rig.PassSpacing > 2 * r;
                            var answer = planner.Turn(new TurnRequest(from.Id, way, to.Id, land));
                            string head = F($"{id}\t{pass}\t{from.Id.Index}\t{(way == Along.WithTrack ? "with" : "against")}\t{to.Id.Pass}\t{to.Id.Index}\t{over}\t{(wide ? 1 : 0)}\t{from.EndAhead(way).Cause}\t{(land == Along.WithTrack ? to.Low : to.High).Cause}");
                            if (answer.Path is not { } path)
                            {
                                lines.Add(F($"{head}\t{answer.Refusal!.Reason}\t\t\t\t\t\t\t\t\t{answer.Report.Poses}\t\t"));
                                continue;
                            }
                            double unworked = Math.Abs(from.Exit(way) - answer.LeavesAt), landBack = Math.Abs(to.Entry(land) - answer.LandsAt);
                            string lie = "\t\t\t";
                            if (wide)
                            {
                                var entry = planner.PointOn(to.Id.Pass, to.Entry(land), land);
                                var (lineOut, lineIn) = LineBends(area, fromBoundary, exit, entry);
                                var lies = OffTheLine(planner, from, way, to, land, path);
                                lie = F($"{lineOut:F2}\t{lineIn:F2}\t{lies.Farthest:F2}\t{lies.OffMetres:F1}");
                            }
                            lines.Add(F($"{head}\tturn\t{unworked:F1}\t{landBack:F1}\t{answer.Length:F1}\t{answer.PlainLength:F1}\t{lie}\t{answer.Report.Poses}\t{answer.Report.FoundAt}\t{Print(path):x16}"));
                        }
                }
        return lines;
    }

    /// <summary>How far the turn line bends away from the straight between the two passes' ends on it, metres: out
    /// towards the fence (the straight runs in the field, deeper than the line: a corner, an end that bows out) and
    /// in towards the field (the straight runs nearer the fence than the line: a bay).</summary>
    private static (double Out, double In) LineBends(AllowedArea area, double fromBoundary, Vec3 a, Vec3 b)
    {
        double len = GeometryMath.Distance(a, b), bowsOut = 0, bowsIn = 0;
        int n = Math.Max(1, (int)Math.Ceiling(len));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            double deep = area.ToFence(a.Easting + t * (b.Easting - a.Easting), a.Northing + t * (b.Northing - a.Northing)) - fromBoundary;
            bowsOut = Math.Max(bowsOut, deep);
            bowsIn = Math.Max(bowsIn, -deep);
        }
        return (bowsOut, bowsIn);
    }

    /// <summary>
    /// A wide turn against the line it should run along: every metre of it is on the pass it leaves, on the pass
    /// it lands on, on the line, or in a bend at the U-turn radius between them (what a tractor needs to get from
    /// one to the other, however they meet). The metres that are none of these (more than <see cref="Off"/> from
    /// the line and both passes, and more than the turning done there needs at the radius), and the furthest any
    /// point is from the line and the passes. Beside a hard fence a turn runs along one of several lines: it is
    /// judged against the one it follows best.
    /// </summary>
    internal static (double Farthest, double OffMetres) OffTheLine(TurnPlanner planner, Stretch from, Along way, Stretch to, Along land, IReadOnlyList<Vec3> path)
    {
        double r = planner.Inputs.Settings.Radius;
        var leaving = new List<Vec2>(); var landing = new List<Vec2>();
        for (double m = 0; m <= Math.Min(TurnSearch.StartBack + 5, from.Length); m += EdgeLine.Spacing) leaving.Add(At(planner.PointOn(from.Id.Pass, from.Exit(way) - (int)way * m, way)));
        for (double m = 0; m <= Math.Min(65, to.Length); m += EdgeLine.Spacing) landing.Add(At(planner.PointOn(to.Id.Pass, to.Entry(land) + (int)land * m, land)));
        var passes = new double[path.Count];
        for (int i = 0; i < path.Count; i++) passes[i] = Math.Min(ToPass(path[i], leaving), ToPass(path[i], landing));

        (double Farthest, double OffMetres)? best = null;
        foreach (var line in planner.EdgeLines)
        {
            double farthest = 0, off = 0, turning = 0;
            for (int i = 0; i < path.Count; i++)
            {
                double away = Math.Min(passes[i], line.DistanceTo(At(path[i]), Far));
                farthest = Math.Max(farthest, away);
                if (away <= Off || i == 0) continue;
                off += GeometryMath.Distance(path[i - 1], path[i]);
                turning += Math.Abs(Math.IEEERemainder(path[i].Heading - path[i - 1].Heading, 2 * Math.PI));
            }
            // A metre for the points half a metre apart at each end of each bend.
            var lies = (farthest, Math.Max(0, off - r * turning - 1));
            if (best == null || lies.Item2 < best.Value.OffMetres) best = lies;
        }
        return best!.Value;

        static Vec2 At(Vec3 q) => new(q.Easting, q.Northing);
        // How far a point is from a pass (its points half a metre apart; a curved pass is not a straight).
        static double ToPass(Vec3 q, List<Vec2> pass)
        {
            double least = pass.Count == 1 ? GeometryMath.Distance(q.Easting, q.Northing, pass[0].Easting, pass[0].Northing) : double.MaxValue;
            for (int i = 1; i < pass.Count; i++)
            {
                double ae = pass[i - 1].Easting, an = pass[i - 1].Northing, de = pass[i].Easting - ae, dn = pass[i].Northing - an;
                double t = Math.Clamp(((q.Easting - ae) * de + (q.Northing - an) * dn) / Math.Max(1e-9, de * de + dn * dn), 0, 1);
                least = Math.Min(least, GeometryMath.Distance(q.Easting, q.Northing, ae + t * de, an + t * dn));
            }
            return least;
        }
    }

    /// <summary>A print of a path: the same for two paths with the same points to the millimetre.</summary>
    private static ulong Print(IReadOnlyList<Vec3> path)
    {
        ulong h = 14695981039346656037;
        void Mix(double v)
        {
            long mm = (long)Math.Round(v * 1000);
            for (int i = 0; i < 8; i++) { h ^= (byte)(mm >> (8 * i)); h *= 1099511628211; }
        }
        foreach (var p in path) { Mix(p.Easting); Mix(p.Northing); }
        return h;
    }
}
