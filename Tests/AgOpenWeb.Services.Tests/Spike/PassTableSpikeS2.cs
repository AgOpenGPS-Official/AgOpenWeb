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

using AgOpenWeb.Services.YouTurn.Planner;
using static AgOpenWeb.Services.YouTurn.Planner.PassTables;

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
