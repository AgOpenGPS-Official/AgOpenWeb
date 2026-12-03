// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Spike;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md, S2). Not for develop. The pass table: every pass of an AB
/// track cut once to the fence and to the turn line, as pieces with two ends each. Built for the
/// harness fields and compared with what today's code answers for the same questions: the end of
/// a pass (PassEnds.Find as the state machine calls it) and whether the next pass can be landed on
/// (YouTurnPathingService.IsPathLandable). One JSON line per difference goes to SPIKE_OUT.
/// </summary>
[TestFixture, Explicit, Category("Spike"), NonParallelizable]
public class PassTableSpikeS2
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
    private static List<Run> Cut(IReadOnlyList<(double X, double Y)> poly, double across)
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

    private static List<Run> Minus(List<Run> runs, List<Run> holes)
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

    public sealed class Diff
    {
        public string Case = "", Kind = "", What = "";
        public int Pass, ToPass, Dir;
        public double At, App, Table, Gap;
        public bool Connected;
    }

    [Test]
    public void Build_the_pass_table_and_compare_it_with_todays_answers()
    {
        string outPath = Environment.GetEnvironmentVariable("SPIKE_OUT") ?? Path.Combine(Path.GetTempPath(), "turn-spike-s2.jsonl");
        using var w = new StreamWriter(outPath, append: false);
        var json = new JsonSerializerOptions { IncludeFields = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var totals = new SortedDictionary<string, int>();
        void Count(string key, int n = 1) => totals[key] = totals.GetValueOrDefault(key) + n;
        double buildMs = 0; int builds = 0, passes = 0;

        foreach (var field in TurnSpikeS1.LoadFields())
            foreach (var (trackName, trackPts) in field.Tracks.Where(t => t.Points.Count == 2))
                foreach (var rig in TurnSpikeS1.Rigs)
                    foreach (bool hard in new[] { false, true })
                    {
                        string id = $"{field.Name}|{trackName}|{rig.Name}|{(hard ? "hard" : "soft")}";
                        var plane = new LocalPlane(field.Origin, new SharedFieldProperties());
                        Vec2 L(Wgs84 p) { var g = plane.ConvertWgs84ToGeoCoord(p); return new Vec2(g.Easting, g.Northing); }
                        var fence = field.Outer.Select(L).ToList();
                        var a = L(trackPts[0]); var b = L(trackPts[1]);
                        double h = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
                        (double X, double Y) T(double e, double n) =>
                            ((e - a.Easting) * Math.Cos(h) - (n - a.Northing) * Math.Sin(h), (e - a.Easting) * Math.Sin(h) + (n - a.Northing) * Math.Cos(h));
                        (double E, double N) At(double x, double y) =>
                            (a.Easting + x * Math.Cos(h) + y * Math.Sin(h), a.Northing - x * Math.Sin(h) + y * Math.Cos(h));

                        ConfigurationStore.SetInstance(new ConfigurationStore());
                        var c = ConfigurationStore.Instance;
                        c.Vehicle.Wheelbase = 2.9; c.Vehicle.TrackWidth = 1.9;
                        c.Vehicle.ThreePointHitchLength = c.Vehicle.FrontHitchLength = 1.0;
                        c.Tool.Width = rig.Width; c.NumSections = 1; c.Tool.SetSectionWidth(0, (int)(rig.Width * 100));
                        c.Tool.Overlap = 0; c.Tool.IsToolFrontFixed = false; c.Tool.IsToolRearFixed = true;
                        c.Tool.IsToolTrailing = false; c.Tool.IsToolTBT = false;
                        c.Guidance.UTurnRadius = rig.Radius; c.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;

                        var offset = new PolygonOffsetService();
                        var inward = offset.CreateInwardOffset(fence, rig.FromBoundary);
                        if (inward is not { Count: > 2 }) { Count("no turn line"); continue; }
                        var turnLine = offset.CalculatePointHeadings(inward);
                        var boundary = new Boundary
                        {
                            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = hard },
                        };
                        var outer = boundary.OuterBoundary;
                        var track = TrackModel.FromABLine("AB", new Vec3(a.Easting, a.Northing, h), new Vec3(b.Easting, b.Northing, h));
                        double edge = PassGeometry.EdgeOffset(track, rig.Width);
                        var reach = PassEnds.RigSides(c, onToolLine: true);

                        var fenceT = fence.Select(p => T(p.Easting, p.Northing)).ToList();
                        var turnT = turnLine.Select(p => T(p.Easting, p.Northing)).ToList();
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var table = Build(fenceT, turnT, rig.Width, edge, hard, Math.Max(reach.Left, reach.Right), Math.Max(reach.Left, reach.Right));
                        buildMs += sw.Elapsed.TotalMilliseconds; builds++; passes += table.Pieces.Count;
                        Count("pieces", table.Pieces.Values.Sum(p => p.Count));
                        Count("passes with 2+ pieces", table.Pieces.Values.Count(p => p.Count > 1));
                        Count("pieces with a stretch driven through", table.Pieces.Values.Sum(p => p.Count(q => q.Runs.Count > 1)));
                        Count("stubs", table.Stubs.Values.Sum(p => p.Count));

                        // ── the end of a pass ──────────────────────────────────────────────────────
                        Func<Vec3, bool> insideTurn = q => GeometryMath.IsPointInPolygon(turnLine, q.Easting, q.Northing);
                        Func<Vec3, bool> insideField = q => outer.IsPointInside(q.Easting, q.Northing);
                        var rigFits = hard ? PassEnds.RigFits(outer, reach) : null;
                        foreach (var (k, runs) in table.AllRuns)
                        {
                            double x = k * rig.Width + edge;
                            var pts = YouTurnCreationService.PassForTurn(track, outer.Points, PassGeometry.Offset(track, k, rig.Width)).Pass;
                            if (pts.Count < 2) { Count("end: app has no pass points"); continue; }
                            bool orderForward = T(pts[^1].Easting, pts[^1].Northing).Y > T(pts[0].Easting, pts[0].Northing).Y;
                            var pieces = table.Pieces.GetValueOrDefault(k) ?? new List<Piece>();
                            foreach (var (run, _) in runs)
                                foreach (int dir in new[] { 1, -1 })
                                {
                                    double mid = (run.From + run.To) / 2;
                                    var (me, mn) = At(x, mid);
                                    int near = PassEnds.NearestIndex(pts, me, mn);
                                    var end = PassEnds.Find(pts, near, orderForward == (dir > 0), insideTurn, turnLine, insideField, null, rigFits);
                                    double app = end is { } pe ? T(pe.Crossing.Easting, pe.Crossing.Northing).Y : double.NaN;
                                    // What the table says for a tractor in this run going this way.
                                    var piece = pieces.FirstOrDefault(p => p.Runs.Contains(run));
                                    double tab;
                                    if (piece != null) tab = piece.End(dir);
                                    else
                                    {
                                        // A stub: outward it ends at its own end; inward it drives on into the piece.
                                        var next = pieces.Where(p => dir > 0 ? p.From > run.To : p.To < run.From)
                                            .OrderBy(p => dir > 0 ? p.From : -p.To).FirstOrDefault();
                                        bool goesIn = next != null && table.AllRuns[k].First(r => r.Run == run).Stretch
                                            == table.AllRuns[k].First(r => r.Run == next.Runs[0]).Stretch;
                                        tab = goesIn ? next!.End(dir) : (dir > 0 ? run.To : run.From);
                                    }
                                    double d = Math.Abs(app - tab);
                                    string kind = double.IsNaN(app) ? "end: app finds none"
                                        : d <= 1.0 ? "end: same (within 1 m)"
                                        : d <= 3.0 ? "end: 1-3 m apart" : "end: differs";
                                    Count(kind); Count((hard ? "hard " : "soft ") + kind);
                                    if (kind != "end: same (within 1 m)")
                                        w.WriteLine(JsonSerializer.Serialize(new Diff { Case = id, Kind = kind, Pass = k, Dir = dir, At = mid, App = app, Table = tab,
                                            What = piece == null ? "stub" : piece.Runs.Count > 1 ? "piece with a stretch driven through" : "plain piece" }, json));
                                }
                        }

                        // ── can the next pass be landed on ─────────────────────────────────────────
                        var pathing = new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c);
                        bool InFence(double e, double n) => outer.IsPointInside(e, n);
                        foreach (var (k, pieces) in table.Pieces)
                            foreach (var piece in pieces)
                                foreach (int dir in new[] { 1, -1 })
                                    foreach (int step in new[] { -2, -1, 1, 2 })
                                    {
                                        if (piece.Runs.Sum(r => r.Length) < 30) continue;   // a tractor is on it 10 m before its end
                                        int k2 = k + step;
                                        double x = k * rig.Width + edge, x2 = k2 * rig.Width + edge, endY = piece.End(dir);
                                        var (pe, pn) = At(x, endY - dir * 10);
                                        var pos = new Position { Easting = pe, Northing = pn, Heading = (dir > 0 ? h : h + Math.PI) * 180 / Math.PI };
                                        bool app = pathing.IsPathLandable(track, h, k2, boundary, turnLine, pos, dir > 0, 10, k);
                                        // The table: the piece of the next pass whose end on this side is nearest.
                                        var to = table.Pieces.GetValueOrDefault(k2)?.OrderBy(p => Math.Abs(p.End(dir) - endY)).FirstOrDefault();
                                        double gap = to != null ? Math.Abs(to.End(dir) - endY) : double.NaN;
                                        double run = to?.EndRun(dir).Length ?? 0, mine = piece.EndRun(dir).Length;
                                        bool tab = to != null && (run >= Landing || run >= Math.Min(mine, Landing));
                                        // Do the two ends share a headland: the straight line between them stays in the field.
                                        bool connected = false;
                                        if (to != null)
                                        {
                                            connected = true;
                                            var (e1, n1) = At(x, endY); var (e2, n2) = At(x2, to.End(dir));
                                            double len = Math.Sqrt((e2 - e1) * (e2 - e1) + (n2 - n1) * (n2 - n1));
                                            for (double s = 0; s <= len && connected; s += 0.5)
                                                connected = InFence(e1 + (e2 - e1) * s / len, n1 + (n2 - n1) * s / len);
                                        }
                                        string kind = app && tab ? (connected ? "land: both yes" : "land: both yes, but the ends are not joined inside the field")
                                            : !app && !tab ? "land: both no"
                                            : app ? "land: app yes, table no" : (connected ? "land: app no, table yes" : "land: app no, table yes but not joined");
                                        Count(kind);
                                        if (kind is not ("land: both yes" or "land: both no"))
                                            w.WriteLine(JsonSerializer.Serialize(new Diff { Case = id, Kind = kind, Pass = k, ToPass = k2, Dir = dir, At = endY,
                                                App = app ? 1 : 0, Table = run, Gap = gap, Connected = connected,
                                                What = to == null ? "no piece on that pass" : $"lands on a run of {run:F0} m, this pass's {mine:F0} m" }, json));
                                    }
                    }

        TestContext.Progress.WriteLine($"tables built: {builds}, {passes} passes, {buildMs / builds:F2} ms each on average");
        foreach (var (k, v) in totals) TestContext.Progress.WriteLine($"{v,8}  {k}");
        w.WriteLine(JsonSerializer.Serialize(new { totals, builds, passes, buildMsEach = buildMs / builds }));
    }
}
