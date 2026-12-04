// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Field = AgOpenWeb.Services.YouTurn.Planner.TurnPlanning.Field;
using Piece = AgOpenWeb.Services.YouTurn.Planner.PassTables.Piece;
using Plan = AgOpenWeb.Services.YouTurn.Planner.TurnPlanning.Plan;

namespace AgOpenWeb.Services.YouTurn.Planner;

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
        public readonly ConcurrentDictionary<int, (int Nx, int Ny, int[] Label)> Rooms = new();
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

    public static Sdf SdfFor(string key, Field f) => Cache.GetOrAdd(key, _ => BuildSdf(f));

    public static Sdf BuildSdf(Field f)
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
    }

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
    private static readonly int Hopeless = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_HOPELESS"), out int hv) ? hv : 0;
    private static readonly int Stale = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_STALE"), out int sv) ? sv : 1000;
    private static int MaxPoses => int.TryParse(Environment.GetEnvironmentVariable("SPIKE_MAX_POSES"), out int v) ? v : 0;
    // The longest turn taken: the plain turn between the two passes (a half circle and the step across) plus 225 m. Tied
    // to how many passes over the turn goes: a fixed 250 m refused every turn of a 21 m implement skipping 10 passes
    // (231 m across), and less than about 200 m over the plain turn lost ground (a long turn is often the only way
    // into part of a field). SPIKE_MAX_TURN="a,b" for a times the plain turn plus b metres, "off" for no limit.
    private static (double A, double B)? MaxTurn => Environment.GetEnvironmentVariable("SPIKE_MAX_TURN") is not { } t ? (1, 225)
        : t == "off" ? null
        : (double.Parse(t.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(t.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Is the pass blocked here by an obstacle: the tractor or any point of the implement's bar, driven either
    /// way along the track, nearer one than the U-turn distance. The pass table ends a piece of pass there.
    /// </summary>
    public static bool ObstacleBlocks(Field f, Sdf s, double x, double y, double th = Math.PI / 2)
    {
        double need = f.FromBoundary - Margin;
        if (s.ToObstacle(x, y) < need) return true;
        int n = Math.Max(2, (int)Math.Ceiling(f.Width / 1.5));
        double ux = Math.Cos(th), uy = Math.Sin(th);
        for (int i = 0; i <= n; i++)
        {
            double o = -f.Width / 2 + f.Width * i / n, px = x - o * uy, py = y + o * ux;
            if (s.ToObstacle(px - Hitch * ux, py - Hitch * uy) < need || s.ToObstacle(px + Hitch * ux, py + Hitch * uy) < need) return true;
        }
        return false;
    }

    /// <summary>
    /// The pass table of a track of any shape: each pass walked every quarter metre. It is driven where it is
    /// inside the fence, where beside a hard fence the whole bar is too, and where no obstacle is in the rig's
    /// way; its runs are where it is the U-turn distance inside the fence.
    /// </summary>
    public static PassTables.PassTable TableFor(Field f, Sdf s, int kMin, int kMax, double reach)
    {
        var t = new PassTables.PassTable();
        const double step = 0.25;
        int nb = Math.Max(2, (int)Math.Ceiling(2 * reach / 1.5));
        for (int k = kMin; k <= kMax; k++)
        {
            var line = f.Lines.Get(k);
            if (line == null) continue;
            var drivable = new List<PassTables.Run>(); var inside = new List<PassTables.Run>();
            double dFrom = double.NaN, iFrom = double.NaN, prevTurn = -1, prevS = line.Lo;
            for (double at = line.Lo; ; at += step)
            {
                bool last = at > line.Hi;
                bool can = false; double turn = -1;
                if (!last)
                {
                    var p = f.Lines.Pose(k, at);
                    double fence = s.ToFence(p.X, p.Y);
                    // Half a metre inside, not on the fence: the distances are read from a grid of half-metre cells, and a
                    // pass that cut a corner of the fence by 8 cm over 20 cm was read as inside all the way.
                    can = fence > 0.5;
                    if (can && f.Hard)
                    {
                        double ux = Math.Cos(p.Th), uy = Math.Sin(p.Th);
                        for (int i = 0; i <= nb && can; i++)
                        {
                            double o = -reach + 2 * reach * i / nb;
                            can = s.ToFence(p.X - o * uy, p.Y + o * ux) > 0;
                        }
                    }
                    if (can && s.Holes != null) can = !ObstacleBlocks(f, s, p.X, p.Y, p.Th);
                    turn = fence - f.FromBoundary;
                }
                if (can && double.IsNaN(dFrom)) dFrom = at;
                if (!can && !double.IsNaN(dFrom)) { drivable.Add(new PassTables.Run(dFrom, prevS)); dFrom = double.NaN; }
                // The turn line's crossing, read between the two places either side of it.
                double cross = turn != prevTurn ? prevS + (at - prevS) * (0 - prevTurn) / (turn - prevTurn) : at;
                if (turn >= 0 && double.IsNaN(iFrom)) iFrom = at == line.Lo ? at : cross;
                if (turn < 0 && !double.IsNaN(iFrom)) { inside.Add(new PassTables.Run(iFrom, last ? prevS : cross)); iFrom = double.NaN; }
                if (last) break;
                prevTurn = turn; prevS = at;
            }
            PassTables.Assemble(t, k, drivable, inside);
        }
        return t;
    }

    // ── The flood ────────────────────────────────────────────────────────────────────────────────────────────
    // Before a search, can the place to land be reached at all? The field's ground the tractor may be on is sorted into
    // rooms once (cells of 2 m, joined to their eight neighbours); a landing in another room than the tractor's is not
    // searched for (the other side of a neck too narrow to drive, or of an obstacle against the fence). On the safe
    // side: a cell counts as free when any place in it could be (the distance at its middle, less the cell's half
    // diagonal). On 316 walks: 358 searches refused with no pose tried, 11 % of the search time, the same ground.
    // SPIKE_FLOOD=0: off. Tried and left out: the way over the cells to the nearest landing as the search's sense of
    // how far it still is; it saved no poses (the direct curve is nearly always the longer of the two).
    private static readonly int Flood = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_FLOOD"), out int fv) ? fv : 1;
    private const double Coarse = 2.0;
    public static int FloodRefused; public static long FloodTicks;

    private static (int Nx, int Ny, int[] Label) RoomsFor(Field f, Sdf s) => s.Rooms.GetOrAdd((int)Math.Round(f.FromBoundary * 100), _ =>
    {
        int nx = (int)Math.Ceiling(s.Nx * s.Cell / Coarse) + 1, ny = (int)Math.Ceiling(s.Ny * s.Cell / Coarse) + 1;
        var lab = new int[nx * ny];   // 0 a wall, -1 free and not yet in a room, else the room
        double need = f.FromBoundary - Margin - Coarse * 0.71;
        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                double x = s.X0 + (ix + 0.5) * Coarse, y = s.Y0 + (iy + 0.5) * Coarse;
                if (s.ToFence(x, y) >= need && s.ToObstacle(x, y) >= need) lab[iy * nx + ix] = -1;
            }
        int room = 0; var stack = new Stack<int>();
        for (int i = 0; i < lab.Length; i++)
        {
            if (lab[i] != -1) continue;
            lab[i] = ++room; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), cx = c % nx, cy = c / nx;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = cx + dx, qy = cy + dy;
                        if (qx < 0 || qy < 0 || qx >= nx || qy >= ny || lab[qy * nx + qx] != -1) continue;
                        lab[qy * nx + qx] = room; stack.Push(qy * nx + qx);
                    }
            }
        }
        return (nx, ny, lab);
    });

    // ── Can anything arrive? ─────────────────────────────────────────────────────────────────────────────────
    // A search with no turn after ArriveAt poses asks the question the other way round: from the places to land, driven
    // backwards (straight and the tightest bend either way, the rig fitting at every step), where could the tractor
    // have come from? Where the loop of a turn does not fit before the landing (a pass's last metres at the turn line,
    // a corner, a pocket beside a hard fence) those places run out after a few poses, and no turn exists: the search
    // stops there and not at its limit. When they do not run out within ArriveCap poses nothing is known and the search
    // goes on. SPIKE_ARRIVE="at,cap" (default "300,400"), "off".
    private static readonly (int At, int Cap) Arrive = Environment.GetEnvironmentVariable("SPIKE_ARRIVE") is not { } av ? (300, 400)
        : av == "off" ? (0, 0) : (int.Parse(av.Split(',')[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(av.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture));
    public static int ArriveRefused, ArriveAsked, FarRefused;
    private static readonly bool Far = Environment.GetEnvironmentVariable("SPIKE_FAR") != "off";
    /// <summary>SPIKE_WAY=n: the priced way to the landing is made for a search with no turn after n poses (0: never).</summary>
    private static readonly int WayAt = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_WAY"), out int wv) ? wv : 100;
    public static int WayMaps;

    private readonly record struct Node(double X, double Y, double Th, double G, bool OnPass, int Parent, double S, double Len = 0);

    public sealed class Stats { public int Searches, Found, Expansions, MaxExpansions; public double Ms, MaxMs; public int ByShotAtOnce, OutOfTime; }

    /// <summary>
    /// The turn from pass k (the tractor at <paramref name="sTractor"/> along it, travelling dir)
    /// onto pass k2, or why there is none. The path returned starts where it leaves the pass driven.
    /// </summary>
    public static Plan Search(Field f, Sdf sdf, int k, Piece from, int dir, int k2, double sTractor, Stats? stats = null, int cap = 20000, Func<Piece, bool>? taken = null, Func<double, bool>? timeUp = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plan = new Plan();
        int bestAt = 0; double direct = 0, nearEnd = -1, nearStart = -1; var steps = new System.Text.StringBuilder(); bool outOfTime = false;
        void Done(int expansions)
        {
            if (Environment.GetEnvironmentVariable("SPIKE_SEARCHLOG") is { } log)
                lock (Cache)
                    File.AppendAllText(log, FormattableString.Invariant(
                        $"{(plan.Found ? 1 : 0)},{expansions},{bestAt},{sw.Elapsed.TotalMilliseconds:F1},{plan.Length:F1},{direct:F1},{f.Width},{f.Radius},{(f.Hard ? 1 : 0)},{Math.Abs(k2 - k)},{steps},{nearEnd:F0},{nearStart:F0},{plan.Miss}\n"));
            if (stats == null) return;
            double ms = sw.Elapsed.TotalMilliseconds;
            stats.Searches++; stats.Ms += ms; stats.MaxMs = Math.Max(stats.MaxMs, ms); stats.Expansions += expansions;
            stats.MaxExpansions = Math.Max(stats.MaxExpansions, expansions); if (plan.Found) stats.Found++;
            plan.Tried = expansions; if (outOfTime) stats.OutOfTime++;
        }
        if (!f.Table.Pieces.TryGetValue(k2, out var targets)) { plan.Miss = "no pass there"; Done(0); return plan; }
        if (taken != null)
        {
            targets = targets.Where(t => !taken(t)).ToList();
            if (targets.Count == 0) { plan.Miss = "the next pass is worked already"; Done(0); return plan; }
        }
        var lines = f.Lines;
        double r = f.Radius, end1 = from.End(dir), across = Math.Abs(k2 - k) * f.Width;
        // The pass driven, the way it is driven; the next pass, driven back the other way. s is the distance along a pass.
        (double X, double Y, double Th) On1(double s) { var p = lines.Pose(k, s); return (p.X, p.Y, dir > 0 ? p.Th : p.Th - Math.PI); }
        (double X, double Y, double Th) On2(double s) { var p = lines.Pose(k2, s); return (p.X, p.Y, dir > 0 ? p.Th - Math.PI : p.Th); }
        double mine = from.EndRun(dir).Length;
        // Where the turn may come onto the next pass: any piece of it, set back from the piece's end, with room left to drive.
        var goals = new List<(double S, double Back, Piece To, double X, double Y, double Th)>();
        // SPIKE_LAND_ANYWHERE: every 10 m along the whole of the piece, not only its last 60 m (the next pass may run on far
        // past the end of the pass driven; the part of it behind the landing is left unworked, and costs its length).
        bool anywhere = Environment.GetEnvironmentVariable("SPIKE_LAND_ANYWHERE") != null;
        foreach (var to in targets)
            foreach (double b in anywhere ? LandBack.Concat(Enumerable.Range(7, Math.Max(0, (int)((to.To - to.From) / 10) - 6)).Select(i => i * 10.0)) : LandBack)
                if ((b <= 60 ? to.EndRun(dir).Length : to.To - to.From) - b >= Math.Min(PassTables.Landing, mine))
                {
                    var g = On2(to.End(dir) - dir * b);
                    // A place where the rig itself does not fit is no place to land: left in, such places were the cheapest
                    // landings of every pose and took all eight tries, so a turn that exists was not found (wide rig, hard fence).
                    if (!RigFits(f, sdf, g.X, g.Y, g.Th)) continue;
                    goals.Add((to.End(dir) - dir * b, b, to, g.X, g.Y, g.Th));
                }
        if (goals.Count == 0) { plan.Miss = "room on the next pass"; Done(0); return plan; }

        double band = f.FromBoundary + 2 * r + f.Width / 2;
        double Rate(double x, double y) => sdf.ToFence(x, y) > band ? 1 + CropWeight : 1;
        // The start: on the pass, ahead of the tractor, no more than StartBack before its end.
        double sStart = dir > 0 ? Math.Max(sTractor + 2, end1 - StartBack) : Math.Min(sTractor - 2, end1 + StartBack);
        if ((end1 - sStart) * dir < 0) { plan.Miss = "the tractor is past the end of the pass"; Done(0); return plan; }
        var start = On1(sStart);
        // Where the tractor is the rig may not fit as a turn needs it (just landed at the turn line, or on a stretch
        // driven through between the turn line and the fence): the turn starts at the first place further on where it does.
        while (!RigFits(f, sdf, start.X, start.Y, start.Th) && (end1 - sStart) * dir >= 1) { sStart += dir; start = On1(sStart); }
        if (!RigFits(f, sdf, start.X, start.Y, start.Th)) { plan.Miss = "the rig does not fit on the pass here"; Done(0); return plan; }

        // The flood: landings in another room than the tractor's are dropped; with none left there is no search.
        int cnx = 0, cny = 0; int[]? roomOf = null; int startCell = -1, startRoom = 0; float[]? way = null; double wayFar = 0;
        int CoarseCell(double x, double y)
        {
            int ix = (int)((x - sdf.X0) / Coarse), iy = (int)((y - sdf.Y0) / Coarse);
            return ix < 0 || iy < 0 || ix >= cnx || iy >= cny ? -1 : iy * cnx + ix;
        }
        if (Flood > 0)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var rooms = RoomsFor(f, sdf); cnx = rooms.Nx; cny = rooms.Ny;
            int sc = CoarseCell(start.X, start.Y), room = sc < 0 ? 0 : rooms.Label[sc];
            roomOf = rooms.Label; startCell = sc; startRoom = room;
            if (room > 0) goals.RemoveAll(g => { int c = CoarseCell(g.X, g.Y); return c < 0 || rooms.Label[c] != room; });
            if (room > 0 && goals.Count == 0)
            {
                Interlocked.Increment(ref FloodRefused); Interlocked.Add(ref FloodTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
                plan.Miss = "no way onto the next pass from here"; plan.MissBy = 0; Done(0); return plan;
            }
            Interlocked.Add(ref FloodTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        }
        double Heuristic(double x, double y, double th)
        {
            // The shortest curve to the nearest place to land, the field not in the way.
            double best = double.MaxValue; var g = goals[0];
            foreach (var c in goals) { double d = (c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y); if (d < best) { best = d; g = c; } }
            double len = double.MaxValue;
            foreach (var word in Words)
                if (TurnPlanning.DubinsWord(x, y, th, g.X, g.Y, g.Th, r, word) is { } w) len = Math.Min(len, (w.T + w.P + w.Q) * r);
            return len == double.MaxValue ? Math.Sqrt(best) : len;
        }

        const double ds = 1.5, cellXy = 0.75; const int bins = 72;
        // The price of the way from every cell to the nearest landing, over the ground the tractor may be on, with ground
        // in the body of the field at its three times: what is left of a turn that has far to go. The direct curve
        // knows neither the field nor that price, and over 100 m the search spread out instead of going there. Made
        // only for a search with no turn after WayAt poses; out from the landings to the tractor's cell and 150 more.
        void PriceTheWay()
        {
            way = new float[roomOf!.Length]; Array.Fill(way, float.MaxValue);
            var pq = new PriorityQueue<int, float>();
            float RateOf(int c) => sdf.ToFence(sdf.X0 + (c % cnx + 0.5) * Coarse, sdf.Y0 + (c / cnx + 0.5) * Coarse) - Coarse * 0.71 > band ? (float)(1 + CropWeight) : 1f;
            foreach (var g in goals) { int c = CoarseCell(g.X, g.Y); if (c >= 0 && way[c] > 0) { way[c] = 0; pq.Enqueue(c, 0); } }
            float stopAt = float.MaxValue;
            while (pq.TryDequeue(out int c, out float d))
            {
                if (d > way[c]) continue;
                wayFar = d;
                if (c == startCell && stopAt == float.MaxValue) stopAt = d + 150;
                if (d > stopAt) break;
                int cx = c % cnx, cy = c / cnx; float rc = RateOf(c);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = cx + dx, qy = cy + dy;
                        if ((dx == 0 && dy == 0) || qx < 0 || qy < 0 || qx >= cnx || qy >= cny) continue;
                        int q = qy * cnx + qx;
                        if (roomOf[q] != startRoom) continue;
                        float nd2 = d + (float)(dx != 0 && dy != 0 ? Coarse * 1.41421356 : Coarse) * Math.Min(rc, RateOf(q));
                        if (nd2 < way[q]) { way[q] = nd2; pq.Enqueue(q, nd2); }
                    }
            }
        }
        double Way(double x, double y)
        {
            if (way == null) return 0;
            int c = CoarseCell(x, y); if (c < 0) return 0;
            double d = way[c] == float.MaxValue ? wayFar : way[c];
            return Math.Max(0, 0.92 * d - 10);   // over the cells the way is up to 8 % long, and a cell out at each end
        }

        {
            var e1 = On1(end1); nearEnd = nearStart = double.MaxValue;
            foreach (var g in goals)
            {
                nearEnd = Math.Min(nearEnd, Math.Sqrt((g.X - e1.X) * (g.X - e1.X) + (g.Y - e1.Y) * (g.Y - e1.Y)));
                nearStart = Math.Min(nearStart, Math.Sqrt((g.X - start.X) * (g.X - start.X) + (g.Y - start.Y) * (g.Y - start.Y)));
            }
        }
        // A turn is no shorter than the straight line from where it leaves the pass to where it lands. With every landing
        // further from the stretch the turn may start on than the longest turn taken, there is none to find: said at
        // once. Exact, so the ground worked is the same (316 walks: 16 % of the search time). Refusing 75 m short of
        // that was tried and left out: 7 % more time for a second, hidden limit on a turn's length. SPIKE_FAR=off.
        if (Far && MaxTurn is { } longest)
        {
            double nearest = double.MaxValue;
            for (double at = sStart; (end1 - at) * dir >= 0; at += dir * 2)
            {
                var q = On1(at);
                foreach (var g in goals) nearest = Math.Min(nearest, (g.X - q.X) * (g.X - q.X) + (g.Y - q.Y) * (g.Y - q.Y));
            }
            nearest = Math.Sqrt(nearest);
            if (nearest > longest.A * (Math.PI * r + across) + longest.B)
            {
                Interlocked.Increment(ref FarRefused);
                plan.Miss = FormattableString.Invariant($"the next pass is {nearest:F0} m away at its nearest"); plan.MissBy = 0; Done(0); return plan;
            }
        }
        // The longest turn taken, held to inside the search (a pose carries the length driven since the pass was left).
        // Checked only on the turn found, the search's cheapest turn could be a long one round the edge, cheaper than a
        // short one across the body of the field at three times its length: refused for its length, with no turn left.
        double lengthCap = Math.Min(MaxTurn is { } mt0 ? mt0.A * (Math.PI * r + across) + mt0.B : double.MaxValue,
            double.TryParse(Environment.GetEnvironmentVariable("SPIKE_MAX_LEN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ml0) ? ml0 : double.MaxValue);
        if (Environment.GetEnvironmentVariable("SPIKE_CAP_AFTER") != null) lengthCap = double.MaxValue;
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
            double fc = nd.G + Math.Max(nd.OnPass ? across : Heuristic(nd.X, nd.Y, nd.Th), Way(nd.X, nd.Y));
            if (fc > limit) return;
            open.Enqueue(nodes.Count - 1, fc);
        }
        // A turn is not looked for at any price: three times the direct curve from the pass's end plus 250 m is the most.
        var near = On1(end1 - dir * Math.Min(10, (end1 - sStart) * dir));
        direct = Heuristic(near.X, near.Y, near.Th);
        limit = (MaxPoses > 0 ? 1e9 : 3 * direct + 250);
        Push(new Node(start.X, start.Y, start.Th, 0, true, -1, sStart));

        bool ArrivalPossible()
        {
            var bseen = new HashSet<(int, int, int, bool)>(); var bopen = new Stack<(double X, double Y, double Th)>();
            foreach (var g in goals) if (bseen.Add(Key(g.X, g.Y, g.Th, false))) bopen.Push((g.X, g.Y, g.Th));
            int n = 0;
            while (bopen.Count > 0)
            {
                if (++n > Arrive.Cap) return true;
                var q = bopen.Pop();
                foreach (double curv in new[] { 0.0, 1 / r, -1 / r })
                {
                    double x = q.X, yy = q.Y, th = q.Th; bool ok = true;
                    for (int sub = 0; sub < 3 && ok; sub++)
                    {
                        double step = ds / 3;
                        if (curv == 0) { x -= Math.Cos(th) * step; yy -= Math.Sin(th) * step; }
                        else
                        {
                            double sg = Math.Sign(curv), cx = x - sg * r * Math.Sin(th), cy = yy + sg * r * Math.Cos(th);
                            th -= sg * step / r; x = cx + sg * r * Math.Sin(th); yy = cy - sg * r * Math.Cos(th);
                        }
                        ok = RigFits(f, sdf, x, yy, th);
                    }
                    if (ok && bseen.Add(Key(x, yy, th, false))) bopen.Push((x, yy, th));
                }
            }
            return false;
        }

        double bestCost = double.MaxValue; int bestNode = -1; List<(double X, double Y)>? bestShot = null; Piece? bestTo = null; double bestEndS = 0;
        int expansions = 0; string blocked = ""; bool gaveUp = false, noArrival = false;
        while (open.TryDequeue(out int idx, out double fCost))
        {
            if (fCost >= bestCost) break;
            var nd = nodes[idx];
            if (seen.TryGetValue(Key(nd.X, nd.Y, nd.Th, nd.OnPass), out double sg) && sg < nd.G) continue;
            if (++expansions > (MaxPoses > 0 ? MaxPoses : cap)) break;
            // SPIKE_HOPELESS=n: with no turn found after this many poses the search is given up. Of 48,000 searches that
            // found a turn, 0.3 % found their first after pose 1,000.
            if (bestShot == null && Hopeless > 0 && expansions > Hopeless) { gaveUp = true; break; }
            // With a turn found and not bettered for 1,000 poses, that turn is taken (SPIKE_STALE=n for another count, 0 for
            // never). Two thirds of the search time went on looking further after the best turn was found; over 284 walks
            // the ground worked is the same and the turns cost under 1 % more.
            if (bestShot != null && Stale > 0 && expansions - bestAt > Stale) break;
            // The time there is for this search (the tractor's way to the end of its pass): when it is up the best turn so
            // far is taken, and with none the search is given up. Not before 200 poses: half the searches are done by then.
            if (timeUp != null && expansions >= 200 && expansions % 32 == 0 && timeUp(sw.Elapsed.TotalMilliseconds)) { outOfTime = true; if (bestShot == null) gaveUp = true; break; }
            if (bestShot == null && WayAt > 0 && expansions == WayAt && roomOf != null && startRoom > 0)
            {
                Interlocked.Increment(ref WayMaps);
                PriceTheWay();
                var waiting = open.UnorderedItems.Select(q => q.Element).ToList(); open.Clear();
                foreach (int i in waiting) { var w = nodes[i]; open.Enqueue(i, w.G + Math.Max(w.OnPass ? across : Heuristic(w.X, w.Y, w.Th), Way(w.X, w.Y))); }
            }
            if (bestShot == null && Arrive.At > 0 && expansions == Arrive.At)
            {
                Interlocked.Increment(ref ArriveAsked);
                if (!ArrivalPossible()) { Interlocked.Increment(ref ArriveRefused); noArrival = true; break; }
            }
            double leave = nd.OnPass ? (end1 - nd.S) * dir : 0;   // pass left unworked when the turn starts here

            // The direct curve from here onto the next pass, the cheapest that the rig can drive.
            var shots = new List<(double Cost, string Word, (double T, double P, double Q) W, (double S, double Back, Piece To, double X, double Y, double Th) Goal)>();
            bool shoot = nd.OnPass || expansions % 4 == 0;
            foreach (var g in shoot ? (nd.OnPass ? goals : goals.OrderBy(c => lines.IsStraight ? Math.Abs(c.Y - nd.Y) : (c.X - nd.X) * (c.X - nd.X) + (c.Y - nd.Y) * (c.Y - nd.Y)).Take(5)) : Enumerable.Empty<(double S, double Back, Piece To, double X, double Y, double Th)>())
                foreach (var word in Words)
                {
                    if (TurnPlanning.DubinsWord(nd.X, nd.Y, nd.Th, g.X, g.Y, g.Th, r, word) is not { } w) continue;
                    double turning = (word[0] != 'S' ? w.T : 0) + (word[1] != 'S' ? w.P : 0) + (word[2] != 'S' ? w.Q : 0);
                    if (turning > 2.5 * Math.PI) continue;
                    double c = nd.G + leave + (w.T + w.P + w.Q) * r + g.Back;
                    if ((nd.OnPass ? 0 : nd.Len) + (w.T + w.P + w.Q) * r > lengthCap) continue;
                    if (c < bestCost) shots.Add((c, word, w, g));
                }
            shots.Sort((p, q) => p.Cost.CompareTo(q.Cost));
            for (int si = 0; si < shots.Count && si < 8; si++)
            {
                var sh = shots[si];
                var path = TurnPlanning.Sample(nd.X, nd.Y, nd.Th, sh.Goal.X, sh.Goal.Y, sh.Goal.Th, r, sh.Word, sh.W);
                if (path == null) continue;
                double cost = nd.G + leave + sh.Goal.Back; bool ok = true;
                for (int i = 1; i < path.Count && ok; i++)
                {
                    double hx = path[i].X - path[i - 1].X, hy = path[i].Y - path[i - 1].Y, seg = Math.Sqrt(hx * hx + hy * hy);
                    ok = RigFits(f, sdf, path[i].X, path[i].Y, Math.Atan2(hy, hx));
                    cost += seg * Rate(path[i].X, path[i].Y);
                }
                if (!ok) { blocked = "the rig would not clear the boundary"; continue; }
                if (cost < bestCost) { bestCost = cost; bestNode = idx; bestShot = path; bestTo = sh.Goal.To; bestEndS = sh.Goal.S; bestAt = expansions; steps.Append(FormattableString.Invariant($"{expansions}:{cost:F0};")); }
                break;
            }

            // On from here: straight, or the tightest bend either way.
            foreach (double curv in new[] { 0.0, 1 / r, -1 / r })
            {
                if (nd.OnPass && curv == 0)
                {
                    double sOn = nd.S + dir * ds;
                    if ((end1 - sOn) * dir < 0) continue;
                    var on = On1(sOn);
                    if (!RigFits(f, sdf, on.X, on.Y, on.Th)) continue;
                    Push(new Node(on.X, on.Y, on.Th, nd.G, true, idx, sOn));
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
                if (ok && (nd.OnPass ? 0 : nd.Len) + ds <= lengthCap) Push(new Node(x, yy, th, g, false, idx, 0, (nd.OnPass ? 0 : nd.Len) + ds));
            }
        }

        if (bestShot == null)
        {
            plan.Miss = noArrival ? "the turn does not fit before the next pass" : outOfTime ? "no turn found in the time there was" : gaveUp || expansions > (MaxPoses > 0 ? MaxPoses : cap) ? "the search gave up" : blocked != "" ? blocked : "no way onto the next pass from here";
            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null)
            {
                var e1 = On1(end1);
                Console.Error.WriteLine(FormattableString.Invariant($"NONE {k}->{k2} dir {dir} piece {from.From:F0}..{from.To:F0} runs [{string.Join(" ", from.Runs.Select(q => $"{q.From:F0}..{q.To:F0}"))}] end ({e1.X:F1},{e1.Y:F1}) fence there {sdf.ToFence(e1.X, e1.Y):F1} tractor {sTractor:F0} start {sStart:F0} targets [{string.Join(" | ", targets.Select(q => string.Join(" ", q.Runs.Select(u => $"{u.From:F0}..{u.To:F0}"))))}] goals {goals.Count} [{string.Join(" ", goals.Take(16).Select(g => $"{g.S:F0}"))}] poses {expansions} seen {seen.Count} blocked '{blocked}'"));
            }
            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null)
                for (int gi = 0; gi + 1 < targets.Count; gi++)
                {
                    double gmt = 1e9, mb = 1e9, worstAt = 0;
                    for (double gs = targets[gi].To; gs <= targets[gi + 1].From; gs += 0.25)
                    {
                        var gp = lines.Pose(k2, gs); double ux = Math.Cos(gp.Th), uy = Math.Sin(gp.Th);
                        gmt = Math.Min(gmt, sdf.ToFence(gp.X, gp.Y));
                        foreach (int sd in new[] { -1, 1 }) { double v = sdf.ToFence(gp.X - sd * f.Width / 2 * uy, gp.Y + sd * f.Width / 2 * ux); if (v < mb) { mb = v; worstAt = gs; } }
                    }
                    Console.Error.WriteLine(FormattableString.Invariant($"   GAP on {k2} {targets[gi].To:F0}..{targets[gi + 1].From:F0}: tractor nearest the fence {gmt:F2}, implement end {mb:F2} at {worstAt:F0}"));
                }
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
            if (nd.OnPass) { pts.Clear(); pts.Add((nd.X, nd.Y)); plan.StartS = nd.S; continue; }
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
        plan.EndS = bestEndS; plan.K2 = k2;
        plan.Back1 = (end1 - plan.StartS) * dir; plan.Back2 = Math.Abs(bestTo!.End(dir) - bestEndS);
        for (int i = 1; i < pts.Count; i++) plan.Length += Math.Sqrt(Math.Pow(pts[i].X - pts[i - 1].X, 2) + Math.Pow(pts[i].Y - pts[i - 1].Y, 2));
        plan.Gap = Math.Abs(bestTo.End(dir) - end1);
        // Against the plain turn between two passes this far apart (a half circle and the step across), not against
        // the direct curve to wherever the next pass can be landed on: that curve is itself absurd when the place is 400 m away.
        double plain = Math.PI * r + across;
        double maxLen = double.TryParse(Environment.GetEnvironmentVariable("SPIKE_MAX_LEN"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ml) ? ml : double.MaxValue;
        if (plan.Length > maxLen || MaxTurn is { } mt && plan.Length > mt.A * plain + mt.B)
        {
            plan.Miss = FormattableString.Invariant($"the only turn found is {plan.Length:F0} m long");
            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null)
                Console.Error.WriteLine(FormattableString.Invariant($"LONG {k}->{k2} dir {dir} piece {from.From:F0}..{from.To:F0} tractor {sTractor:F0} start {plan.StartS:F0} end {plan.EndS:F0} back {plan.Back1:F0}/{plan.Back2:F0} to {bestTo.From:F0}..{bestTo.To:F0} poses {expansions} targets [{string.Join(" ", targets.Select(q => $"{q.From:F0}..{q.To:F0}"))}] PATH {string.Join(" ", pts.Where((_, i) => i % 5 == 0).Select(q => $"{q.X:F1},{q.Y:F1}"))}"));
            plan.Found = false; plan.Path = null; plan.To = null;
        }
        Done(expansions);
        return plan;
    }
}
