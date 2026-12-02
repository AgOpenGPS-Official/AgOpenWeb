// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Field = AgOpenWeb.Services.Tests.Spike.TurnPlannerSpikeS3.Field;
using Piece = AgOpenWeb.Services.Tests.Spike.PassTableSpikeS2.Piece;
using Plan = AgOpenWeb.Services.Tests.Spike.TurnPlannerSpikeS3.Plan;

namespace AgOpenWeb.Services.Tests.Spike;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. A turn found by search, with no turn
/// shapes and no rule for any kind of field: only what is true of every turn, and a cost.
/// <para>
/// What is true: the tractor drives forward, bends no tighter than the U-turn radius, and its path
/// keeps the U-turn distance from the fence; beside a hard fence, and beside any obstacle, the
/// whole implement keeps that distance too (the rig is tested as a shape at every step, not as a
/// line); the turn starts on the pass driven, ahead of the tractor, and ends on the next pass
/// heading back along it with the landing length to drive.
/// </para>
/// <para>
/// The cost: the path's length; ground in the body of the field counts three times (a turn is made
/// at the edge when it can be, across the crop when nothing else will do); pass left unworked at
/// either end counts once.
/// </para>
/// <para>
/// The search is Hybrid A* (Dolgov, Thrun, Montemerlo, Diebel, 2008): poses (x, y, heading) are
/// expanded by short arcs and straights, one kept per cell, and from each pose the direct Dubins
/// curve to the next pass is tried, so the ordinary turn is found at once and the search only
/// works where the field makes it. Track coordinates: X across the track, Y along it.
/// </para>
/// </summary>
public static class TurnSearchSpike
{
    private const double Hitch = 1.0, Margin = 0.1, CropWeight = 2.0, StartBack = 80;
    private static readonly double[] LandBack = { 0, 2, 4, 6, 8, 10, 12, 16, 20, 25, 30, 40, 50, 60 };
    private static readonly string[] Words = { "LSL", "RSR", "LSR", "RSL", "RLR", "LRL" };

    /// <summary>Distance to the fence (negative outside) and to the nearest obstacle, on a grid, read between its points.</summary>
    public sealed class Sdf
    {
        public double X0, Y0, Cell; public int Nx, Ny; public float[] Outer = Array.Empty<float>(); public float[]? Holes;
        public double BuildMs;
        private static double Read(float[] d, int nx, int ny, double gx, double gy)
        {
            if (gx < 0 || gy < 0 || gx >= nx - 1 || gy >= ny - 1) return -1e3;
            int ix = (int)gx, iy = (int)gy; double fx = gx - ix, fy = gy - iy;
            int i = iy * nx + ix;
            return (d[i] * (1 - fx) + d[i + 1] * fx) * (1 - fy) + (d[i + nx] * (1 - fx) + d[i + nx + 1] * fx) * fy;
        }
        public double ToFence(double x, double y) => Read(Outer, Nx, Ny, (x - X0) / Cell, (y - Y0) / Cell);
        public double ToObstacle(double x, double y) => Holes == null ? 1e3 : Read(Holes, Nx, Ny, (x - X0) / Cell, (y - Y0) / Cell);
    }

    private static readonly ConcurrentDictionary<string, Sdf> Cache = new();

    public static Sdf SdfFor(string key, Field f) => Cache.GetOrAdd(key, _ =>
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s = new Sdf { Cell = 0.5, X0 = f.Fence.Min(p => p.X) - 3, Y0 = f.Fence.Min(p => p.Y) - 3 };
        s.Nx = (int)Math.Ceiling((f.Fence.Max(p => p.X) + 3 - s.X0) / s.Cell) + 1;
        s.Ny = (int)Math.Ceiling((f.Fence.Max(p => p.Y) + 3 - s.Y0) / s.Cell) + 1;
        s.Outer = new float[s.Nx * s.Ny];
        if (f.Holes.Count > 0) s.Holes = new float[s.Nx * s.Ny];
        Parallel.For(0, s.Ny, iy =>
        {
            for (int ix = 0; ix < s.Nx; ix++)
            {
                double x = s.X0 + ix * s.Cell, y = s.Y0 + iy * s.Cell;
                s.Outer[iy * s.Nx + ix] = (float)Signed(f.Fence, x, y);
                if (s.Holes != null) s.Holes[iy * s.Nx + ix] = (float)f.Holes.Min(h => -Signed(h, x, y));
            }
        });
        s.BuildMs = sw.Elapsed.TotalMilliseconds;
        return s;
    });

    /// <summary>Distance to a polygon's edge, negative outside it.</summary>
    private static double Signed(List<(double X, double Y)> poly, double x, double y)
    {
        double best = double.MaxValue; bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[j]; var b = poly[i];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
            double ex = a.X + t * dx - x, ey = a.Y + t * dy - y;
            best = Math.Min(best, ex * ex + ey * ey);
            if ((b.Y > y) != (a.Y > y) && x < (a.X - b.X) * (y - b.Y) / (a.Y - b.Y) + b.X) inside = !inside;
        }
        best = Math.Sqrt(best);
        return inside ? best : -best;
    }

    /// <summary>
    /// Can the rig be at this pose: the tractor the U-turn distance from the fence and from any
    /// obstacle; the implement's whole bar (a point every 1.5 m or less) the same distance from a
    /// hard fence and from any obstacle. Beside a soft fence the implement may reach over it.
    /// </summary>
    public static bool RigFits(Field f, Sdf s, double x, double y, double th)
    {
        double need = f.FromBoundary - Margin;
        if (s.ToFence(x, y) < need || s.ToObstacle(x, y) < need) return false;
        if (!f.Hard && s.Holes == null) return true;
        double ux = Math.Cos(th), uy = Math.Sin(th), bx = x - Hitch * ux, by = y - Hitch * uy;
        int n = Math.Max(2, (int)Math.Ceiling(f.Width / 1.5));
        double hard = f.HardMargin - Margin;
        for (int i = 0; i <= n; i++)
        {
            double o = -f.Width / 2 + f.Width * i / n, px = bx - o * uy, py = by + o * ux;
            if (f.Hard && s.ToFence(px, py) < hard) return false;
            if (s.ToObstacle(px, py) < need) return false;
        }
        return true;
    }

    /// <summary>SPIKE_MAX_POSES: the search stops after this many poses. SPIKE_MAX_TURN="a,b": a turn longer than
    /// a times the direct curve plus b metres is refused, with a message.</summary>
    private static int MaxPoses => int.TryParse(Environment.GetEnvironmentVariable("SPIKE_MAX_POSES"), out int v) ? v : 0;
    private static (double A, double B)? MaxTurn => Environment.GetEnvironmentVariable("SPIKE_MAX_TURN") is { } t
        ? (double.Parse(t.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(t.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture)) : null;

    /// <summary>
    /// Is the pass blocked here by an obstacle: the tractor or any point of the implement's bar, driven either
    /// way along the track, nearer one than the U-turn distance. The pass table ends a piece of pass there.
    /// </summary>
    public static bool ObstacleBlocks(Field f, Sdf s, double x, double y)
    {
        double need = f.FromBoundary - Margin;
        if (s.ToObstacle(x, y) < need) return true;
        int n = Math.Max(2, (int)Math.Ceiling(f.Width / 1.5));
        for (int i = 0; i <= n; i++)
        {
            double px = x - f.Width / 2 + f.Width * i / n;
            if (s.ToObstacle(px, y - Hitch) < need || s.ToObstacle(px, y + Hitch) < need) return true;
        }
        return false;
    }

    private readonly record struct Node(double X, double Y, double Th, double G, bool OnPass, int Parent);

    public sealed class Stats { public int Searches, Found, Expansions, MaxExpansions; public double Ms, MaxMs; public int ByShotAtOnce; }

    /// <summary>
    /// The turn from pass k (the tractor at <paramref name="yTractor"/> along it, travelling dir)
    /// onto pass k2, or why there is none. The path returned starts where it leaves the pass driven.
    /// </summary>
    public static Plan Search(Field f, Sdf sdf, int k, Piece from, int dir, int k2, double yTractor, Stats? stats = null, int cap = 20000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plan = new Plan();
        int bestAt = 0; double direct = 0; var steps = new System.Text.StringBuilder();
        void Done(int expansions)
        {
            if (Environment.GetEnvironmentVariable("SPIKE_SEARCHLOG") is { } log)
                lock (Cache)
                    File.AppendAllText(log, FormattableString.Invariant(
                        $"{(plan.Found ? 1 : 0)},{expansions},{bestAt},{sw.Elapsed.TotalMilliseconds:F1},{plan.Length:F1},{direct:F1},{f.Width},{f.Radius},{(f.Hard ? 1 : 0)},{Math.Abs(k2 - k)},{steps},{plan.Miss}\n"));
            if (stats == null) return;
            double ms = sw.Elapsed.TotalMilliseconds;
            stats.Searches++; stats.Ms += ms; stats.MaxMs = Math.Max(stats.MaxMs, ms); stats.Expansions += expansions;
            stats.MaxExpansions = Math.Max(stats.MaxExpansions, expansions); if (plan.Found) stats.Found++;
            plan.Tried = expansions;
        }
        if (!f.Table.Pieces.TryGetValue(k2, out var targets)) { plan.Miss = "no pass there"; Done(0); return plan; }
        double r = f.Radius, x1 = f.PassX(k), x2 = f.PassX(k2), end1 = from.End(dir), th0 = dir * Math.PI / 2, thGoal = -th0;
        double mine = from.EndRun(dir).Length;
        // Where the turn may come onto the next pass: any piece of it, set back from the piece's end, with room left to drive.
        var goals = new List<(double Y, double Back, Piece To)>();
        foreach (var to in targets)
            foreach (double b in LandBack)
                if (to.EndRun(dir).Length - b >= Math.Min(PassTableSpikeS2.Landing, mine)) goals.Add((to.End(dir) - dir * b, b, to));
        if (goals.Count == 0) { plan.Miss = "room on the next pass"; Done(0); return plan; }

        double band = f.FromBoundary + 2 * r + f.Width / 2;
        double Rate(double x, double y) => sdf.ToFence(x, y) > band ? 1 + CropWeight : 1;
        // The start: on the pass, ahead of the tractor, no more than StartBack before its end.
        double yStart = dir > 0 ? Math.Max(yTractor + 2, end1 - StartBack) : Math.Min(yTractor - 2, end1 + StartBack);
        if ((end1 - yStart) * dir < 0) { plan.Miss = "the tractor is past the end of the pass"; Done(0); return plan; }
        if (!RigFits(f, sdf, x1, yStart, th0)) { plan.Miss = "the rig does not fit on the pass here"; Done(0); return plan; }

        double Heuristic(double x, double y, double th)
        {
            // The shortest curve to the nearest place to land, the field not in the way.
            double best = double.MaxValue; (double Y, double Back, Piece To) g = goals[0];
            foreach (var c in goals) { double d = (c.Y - y) * (c.Y - y); if (d < best) { best = d; g = c; } }
            double len = double.MaxValue;
            foreach (var word in Words)
                if (TurnPlannerSpikeS3.DubinsWord(x, y, th, x2, g.Y, thGoal, r, word) is { } w) len = Math.Min(len, (w.T + w.P + w.Q) * r);
            return len == double.MaxValue ? Math.Sqrt((x - x2) * (x - x2) + best) : len;
        }

        const double ds = 1.5, cellXy = 0.75; const int bins = 72;
        double limit = double.MaxValue;
        var nodes = new List<Node>();
        var open = new PriorityQueue<int, double>();
        var seen = new Dictionary<(int, int, int, bool), double>();
        (int, int, int, bool) Key(double x, double y, double th, bool on) =>
            ((int)Math.Floor((x - sdf.X0) / cellXy), (int)Math.Floor((y - sdf.Y0) / cellXy),
             (int)(((th % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI) / (2 * Math.PI) * bins) % bins, on);
        void Push(Node nd)
        {
            var key = Key(nd.X, nd.Y, nd.Th, nd.OnPass);
            if (seen.TryGetValue(key, out double g) && g <= nd.G) return;
            seen[key] = nd.G; nodes.Add(nd);
            double fc = nd.G + (nd.OnPass ? Math.Abs(x2 - x1) : Heuristic(nd.X, nd.Y, nd.Th));
            if (fc > limit) return;
            open.Enqueue(nodes.Count - 1, fc);
        }
        // A turn is not looked for at any price: three times the direct curve from the pass's end plus 250 m is the most.
        direct = Heuristic(x1, end1 - dir * Math.Min(10, (end1 - yStart) * dir), th0);
        limit = (MaxPoses > 0 ? 1e9 : 3 * direct + 250);
        Push(new Node(x1, yStart, th0, 0, true, -1));

        double bestCost = double.MaxValue; int bestNode = -1; List<(double X, double Y)>? bestShot = null; Piece? bestTo = null;
        int expansions = 0; string blocked = "";
        while (open.TryDequeue(out int idx, out double fCost))
        {
            if (fCost >= bestCost) break;
            var nd = nodes[idx];
            if (seen.TryGetValue(Key(nd.X, nd.Y, nd.Th, nd.OnPass), out double sg) && sg < nd.G) continue;
            if (++expansions > (MaxPoses > 0 ? MaxPoses : cap)) break;
            double leave = nd.OnPass ? (end1 - nd.Y) * dir : 0;   // pass left unworked when the turn starts here

            // The direct curve from here onto the next pass, the cheapest that the rig can drive.
            var shots = new List<(double Cost, string Word, (double T, double P, double Q) W, (double Y, double Back, Piece To) Goal)>();
            bool shoot = nd.OnPass || expansions % 4 == 0;
            foreach (var g in shoot ? (nd.OnPass ? goals : goals.OrderBy(c => Math.Abs(c.Y - nd.Y)).Take(5)) : Enumerable.Empty<(double Y, double Back, Piece To)>())
                foreach (var word in Words)
                {
                    if (TurnPlannerSpikeS3.DubinsWord(nd.X, nd.Y, nd.Th, x2, g.Y, thGoal, r, word) is not { } w) continue;
                    double turning = (word[0] != 'S' ? w.T : 0) + (word[1] != 'S' ? w.P : 0) + (word[2] != 'S' ? w.Q : 0);
                    if (turning > 2.5 * Math.PI) continue;
                    double c = nd.G + leave + (w.T + w.P + w.Q) * r + g.Back;
                    if (c < bestCost) shots.Add((c, word, w, g));
                }
            shots.Sort((p, q) => p.Cost.CompareTo(q.Cost));
            for (int si = 0; si < shots.Count && si < 8; si++)
            {
                var sh = shots[si];
                var path = TurnPlannerSpikeS3.Sample(nd.X, nd.Y, nd.Th, x2, sh.Goal.Y, thGoal, r, sh.Word, sh.W);
                if (path == null) continue;
                double cost = nd.G + leave + sh.Goal.Back; bool ok = true;
                for (int i = 1; i < path.Count && ok; i++)
                {
                    double hx = path[i].X - path[i - 1].X, hy = path[i].Y - path[i - 1].Y, seg = Math.Sqrt(hx * hx + hy * hy);
                    ok = RigFits(f, sdf, path[i].X, path[i].Y, Math.Atan2(hy, hx));
                    cost += seg * Rate(path[i].X, path[i].Y);
                }
                if (!ok) { blocked = "the rig would not clear the boundary"; continue; }
                if (cost < bestCost) { bestCost = cost; bestNode = idx; bestShot = path; bestTo = sh.Goal.To; bestAt = expansions; steps.Append(FormattableString.Invariant($"{expansions}:{cost:F0};")); }
                break;
            }

            // On from here: straight, or the tightest bend either way.
            foreach (double curv in new[] { 0.0, 1 / r, -1 / r })
            {
                if (nd.OnPass && curv == 0)
                {
                    double y = nd.Y + dir * ds;
                    if ((end1 - y) * dir < 0 || !RigFits(f, sdf, x1, y, th0)) continue;
                    Push(new Node(x1, y, th0, nd.G, true, idx));
                    continue;
                }
                double x = nd.X, yy = nd.Y, th = nd.Th, g = nd.G + leave; bool ok = true;
                for (int sub = 0; sub < 3 && ok; sub++)
                {
                    double step = ds / 3;
                    if (curv == 0) { x += Math.Cos(th) * step; yy += Math.Sin(th) * step; }
                    else
                    {
                        double s = Math.Sign(curv), cx = x - s * r * Math.Sin(th), cy = yy + s * r * Math.Cos(th);
                        th += s * step / r; x = cx + s * r * Math.Sin(th); yy = cy - s * r * Math.Cos(th);
                    }
                    ok = RigFits(f, sdf, x, yy, th);
                    g += step * Rate(x, yy);
                }
                if (ok) Push(new Node(x, yy, th, g, false, idx));
            }
        }

        if (bestShot == null)
        {
            plan.Miss = expansions > (MaxPoses > 0 ? MaxPoses : cap) ? "the search gave up" : blocked != "" ? blocked : "no way onto the next pass from here";
            plan.MissBy = 0; Done(expansions); return plan;
        }
        // The path: back through the poses to where it left the pass, each step redrawn at 0.5 m, then the curve onto the next pass.
        var chain = new List<int>();
        for (int i = bestNode; i >= 0; i = nodes[i].Parent) chain.Add(i);
        chain.Reverse();
        var pts = new List<(double X, double Y)>();
        for (int c = 0; c < chain.Count; c++)
        {
            var nd = nodes[chain[c]];
            if (nd.OnPass) { pts.Clear(); pts.Add((nd.X, nd.Y)); continue; }
            var pr = nodes[nd.Parent];
            double dth = Math.IEEERemainder(nd.Th - pr.Th, 2 * Math.PI);
            double x = pr.X, y = pr.Y, th = pr.Th;
            for (int sub = 0; sub < 3; sub++)
            {
                double step = ds / 3;
                if (Math.Abs(dth) < 1e-9) { x += Math.Cos(th) * step; y += Math.Sin(th) * step; }
                else
                {
                    double s = Math.Sign(dth), cx = x - s * r * Math.Sin(th), cy = y + s * r * Math.Cos(th);
                    th += s * step / r; x = cx + s * r * Math.Sin(th); y = cy - s * r * Math.Cos(th);
                }
                pts.Add((x, y));
            }
        }
        if (pts.Count > 0 && Math.Abs(pts[^1].X - bestShot[0].X) < 1e-6 && Math.Abs(pts[^1].Y - bestShot[0].Y) < 1e-6) pts.RemoveAt(pts.Count - 1);
        pts.AddRange(bestShot);
        plan.Found = true; plan.Path = pts; plan.To = bestTo; plan.Word = chain.Count(c => !nodes[c].OnPass) == 0 ? "direct" : "searched";
        plan.Back1 = (end1 - pts[0].Y) * dir; plan.Back2 = Math.Abs(bestTo!.End(dir) - pts[^1].Y);
        for (int i = 1; i < pts.Count; i++) plan.Length += Math.Sqrt(Math.Pow(pts[i].X - pts[i - 1].X, 2) + Math.Pow(pts[i].Y - pts[i - 1].Y, 2));
        plan.Gap = Math.Abs(bestTo.End(dir) - end1);
        // Against the plain turn between two passes this far apart (a half circle and the step across), not against
        // the direct curve to wherever the next pass can be landed on: that curve is itself absurd when the place is 400 m away.
        double plain = Math.PI * r + Math.Abs(x2 - x1);
        double maxLen = double.TryParse(Environment.GetEnvironmentVariable("SPIKE_MAX_LEN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ml) ? ml : double.MaxValue;
        if (plan.Length > maxLen || MaxTurn is { } mt && plan.Length > mt.A * plain + mt.B)
        {
            plan.Miss = FormattableString.Invariant($"the only turn found is {plan.Length:F0} m long");
            plan.Found = false; plan.Path = null; plan.To = null;
        }
        Done(expansions);
        return plan;
    }
}
