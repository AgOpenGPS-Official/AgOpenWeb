// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). The pass table: every pass of a track cut once to the fence and
/// to the turn line, as pieces with two ends each.
/// </summary>
public static class PassTables
{
    public const double Landing = 20;

    /// <summary>A stretch of a pass, as distances along the track from A.</summary>
    public readonly record struct Run(double From, double To)
    {
        public double Length => To - From;
    }

    /// <summary>
    /// One piece of a pass: driven from one end to the other without a turn. Its runs are the
    /// stretches inside the turn line; between two runs the pass is outside the turn line but
    /// inside the fence (and, beside a hard fence, the rig fits), so it is driven through.
    /// </summary>
    public sealed record Piece(List<Run> Runs)
    {
        public double From => Runs[0].From;
        public double To => Runs[^1].To;
        /// <summary>The run a turn at this end lands on (dir +1: the end at To).</summary>
        public Run EndRun(int dir) => dir > 0 ? Runs[^1] : Runs[0];
        public double End(int dir) => dir > 0 ? To : From;
    }

    public sealed class PassTable
    {
        public readonly Dictionary<int, List<Piece>> Pieces = new();
        /// <summary>Runs under the landing length at the outer end of a drivable stretch: no piece.</summary>
        public readonly Dictionary<int, List<Run>> Stubs = new();
        /// <summary>Every run with the drivable stretch it is in, for the comparison.</summary>
        public readonly Dictionary<int, List<(Run Run, int Stretch)>> AllRuns = new();
    }

    /// <summary>Polygons in track coordinates: X across the track (+ right of A to B), Y along it.</summary>
    public static List<Run> Cut(IReadOnlyList<(double X, double Y)> poly, double across)
    {
        var ys = new List<double>();
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[j]; var b = poly[i];
            if ((a.X > across) == (b.X > across)) continue;
            ys.Add(a.Y + (across - a.X) / (b.X - a.X) * (b.Y - a.Y));
        }
        ys.Sort();
        var runs = new List<Run>();
        for (int i = 0; i + 1 < ys.Count; i += 2) runs.Add(new Run(ys[i], ys[i + 1]));
        return runs;
    }

    public static List<Run> Minus(List<Run> runs, List<Run> holes)
    {
        foreach (var h in holes)
        {
            var next = new List<Run>();
            foreach (var r in runs)
            {
                if (h.To <= r.From || h.From >= r.To) { next.Add(r); continue; }
                if (h.From > r.From) next.Add(new Run(r.From, h.From));
                if (h.To < r.To) next.Add(new Run(h.To, r.To));
            }
            runs = next;
        }
        return runs;
    }

    public static PassTable Build(IReadOnlyList<(double X, double Y)> fence, IReadOnlyList<(double X, double Y)> turnLine,
        double width, double edgeOffset, bool hard, double reachLeft, double reachRight, Func<double, double, bool>? blocked = null)
    {
        var t = new PassTable();
        double minX = fence.Min(p => p.X), maxX = fence.Max(p => p.X);
        for (int k = (int)Math.Floor(minX / width) - 1; k <= (int)Math.Ceiling(maxX / width) + 1; k++)
        {
            double x = k * width + edgeOffset;
            var drivable = Cut(fence, x);
            if (drivable.Count == 0) continue;
            if (hard)
            {
                // Beside a hard fence the pass is driven only where the whole bar fits: not where
                // any piece of the fence lies in the strip the bar sweeps.
                var holes = new List<Run>();
                double lo = x - reachLeft, hi = x + reachRight;
                for (int i = 0, j = fence.Count - 1; i < fence.Count; j = i++)
                {
                    var a = fence[j]; var b = fence[i];
                    if (Math.Max(a.X, b.X) < lo || Math.Min(a.X, b.X) > hi) continue;
                    double ta = 0, tb = 1, dx = b.X - a.X;
                    if (Math.Abs(dx) > 1e-12)
                    {
                        double t1 = (lo - a.X) / dx, t2 = (hi - a.X) / dx;
                        ta = Math.Max(0, Math.Min(t1, t2)); tb = Math.Min(1, Math.Max(t1, t2));
                        if (ta > tb) continue;
                    }
                    double y1 = a.Y + ta * (b.Y - a.Y), y2 = a.Y + tb * (b.Y - a.Y);
                    holes.Add(new Run(Math.Min(y1, y2) - 0.01, Math.Max(y1, y2) + 0.01));
                }
                drivable = Minus(drivable, holes);
            }
            if (blocked != null)
            {
                // Where an obstacle is in the rig's way the pass is not driven: looked at every quarter metre.
                var stops = new List<Run>();
                foreach (var d in drivable)
                {
                    double from = double.NaN;
                    for (double y = d.From; y <= d.To + 0.25; y += 0.25)
                    {
                        bool b = y <= d.To && blocked(x, y);
                        if (b && double.IsNaN(from)) from = y - 0.25;
                        if (!b && !double.IsNaN(from)) { stops.Add(new Run(from, y)); from = double.NaN; }
                    }
                }
                drivable = Minus(drivable, stops);
            }
            Assemble(t, k, drivable, Cut(turnLine, x));
        }
        return t;
    }

    /// <summary>The pieces of one pass from where it can be driven and where it is inside the turn line.</summary>
    public static void Assemble(PassTable t, int k, List<Run> drivable, List<Run> inside)
    {
        var pieces = new List<Piece>(); var stubs = new List<Run>(); var all = new List<(Run, int)>();
        for (int d = 0; d < drivable.Count; d++)
        {
            var runs = new List<Run>();
            foreach (var r in inside)
            {
                double from = Math.Max(r.From, drivable[d].From), to = Math.Min(r.To, drivable[d].To);
                if (to - from > 0.05) runs.Add(new Run(from, to));
            }
            foreach (var r in runs) all.Add((r, d));
            // A run under the landing length at the outer end of the stretch is not driven on to
            // (PassEnds.DriveOnLength, J14): the piece ends before it.
            while (runs.Count > 1 && runs[0].Length < Landing) { stubs.Add(runs[0]); runs.RemoveAt(0); }
            while (runs.Count > 1 && runs[^1].Length < Landing) { stubs.Add(runs[^1]); runs.RemoveAt(runs.Count - 1); }
            if (runs.Count > 0) pieces.Add(new Piece(runs));
        }
        if (pieces.Count > 0) t.Pieces[k] = pieces;
        if (stubs.Count > 0) t.Stubs[k] = stubs;
        if (all.Count > 0) t.AllRuns[k] = all;
    }
}
