// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.Spike;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md, S1). Not for develop. Drives the harness's real fields
/// offline through the real GPS pipeline with today's U-turn planner, records every turn it
/// plans, every refusal and every AutoSteer drop, and scores each turn with checks that do not
/// depend on how the turn was made. One JSON line per walk goes to SPIKE_OUT.
/// </summary>
[TestFixture, Explicit, Category("Spike"), NonParallelizable]
public class TurnSpikeS1
{
    public sealed record Rig(string Name, double Width, double Radius, double FromBoundary, int Style = 0);
    public sealed record Mode(string Name, int Skip, bool Snake, bool Alternate);

    internal static readonly Rig[] Rigs =
    {
        new("3m-r6", 3, 6, 2.8),          // passes nearer than twice the radius: a looping turn
        new("6m-r6", 6, 6, 2),
        new("12m-r8", 12, 8, 3),
        new("21m-r8", 21, 8, 10.5),       // wider than twice the radius: the wide turn
    };
    // SPIKE_SKIPS="3,5,10": plain skip modes with these skip counts, in place of the four usual modes.
    private static readonly Mode[] Modes = Environment.GetEnvironmentVariable("SPIKE_SKIPS") is { Length: > 0 } skips
        ? skips.Split(',').Select(q => new Mode("skip" + q, int.Parse(q), false, false)).ToArray() : new Mode[]
    {
        new("normal", 0, false, false),
        new("skip1", 1, false, false),
        new("alt1", 1, false, true),
        new("snake1", 1, true, false),
    };

    internal sealed class FieldData
    {
        public string Name = "";
        public Wgs84 Origin;
        public List<Wgs84> Outer = new();
        public List<List<Wgs84>> Inner = new();     // obstacles: inner boundaries, never driven through
        public List<(string Name, List<Wgs84> Points)> Tracks = new();
    }

    /// <summary>
    /// S4: fields nobody drew. SPIKE_FIELDS=gen:count:seed makes that many, of six kinds (slanted
    /// ends, an acute tip, a bay in an end, a neck, a bay in a side, a blob), each turned to a
    /// random heading, with one AB line at a random angle through its middle.
    /// </summary>
    private static List<FieldData> Generated(int count, int seed, bool islands = false)
    {
        var rnd = new Random(seed);
        double U(double a, double b) => a + rnd.NextDouble() * (b - a);
        var origin = new Wgs84(39.5, -8.0);
        var plane = new LocalPlane(origin, new SharedFieldProperties());
        string[] kinds = { "slant", "tip", "endbay", "neck", "sidebay", "blob" };
        var list = new List<FieldData>();
        for (int i = 0; i < count; i++)
        {
            int kind = islands ? new[] { 0, 5, 2 }[i % 3] : i % kinds.Length;
            double w = U(150, 320), l = U(220, 420);
            var pts = new List<(double X, double Y)>();
            switch (kind)
            {
                case 0:
                    pts.AddRange(new[] { (0.0, 0.0), (w, U(-80, 80)), (w + U(-40, 40), l + U(-80, 80)), (U(-40, 40), l) });
                    break;
                case 1:
                    pts.AddRange(new[] { (0.0, 0.0), (w, U(-30, 30)), (w * U(0.75, 1.0), l * U(0.5, 0.8)), (w * U(0.1, 0.9), l + U(0, 120)), (U(-20, 20), l * U(0.5, 0.8)) });
                    break;
                case 2:
                {
                    double c = w * U(0.3, 0.7), half = U(20, 60), depth = U(30, 110);
                    pts.AddRange(new[] { (0.0, 0.0), (w, 0.0), (w, l), (c + half, l), (c + half * U(0, 1), l - depth), (c - half * U(0, 1), l - depth), (c - half, l), (0.0, l) });
                    break;
                }
                case 3:
                {
                    double neck = U(30, 90), at = l * U(0.4, 0.6), c = w * U(0.3, 0.7), len = U(10, 60);
                    pts.AddRange(new[] { (0.0, 0.0), (w, 0.0), (w, at - len), (c + neck / 2, at), (w, at + len), (w, l), (0.0, l), (0.0, at + len), (c - neck / 2, at), (0.0, at - len) });
                    break;
                }
                case 4:
                {
                    double at = l * U(0.3, 0.7), half = U(20, 70), depth = w * U(0.2, 0.55);
                    pts.AddRange(new[] { (0.0, 0.0), (w, 0.0), (w, at - half), (w - depth, at - half * U(0, 1)), (w - depth, at + half * U(0, 1)), (w, at + half), (w, l), (0.0, l) });
                    break;
                }
                default:
                {
                    double r = U(110, 190), p1 = U(0, 6.28), p2 = U(0, 6.28), a2 = U(0.1, 0.3), a3 = U(0.05, 0.2);
                    for (int q = 0; q < 28; q++)
                    {
                        double th = q * 2 * Math.PI / 28, rr = r * (1 + a2 * Math.Sin(2 * th + p1) + a3 * Math.Sin(3 * th + p2) + U(-0.04, 0.04));
                        pts.Add((rr * Math.Cos(th), rr * Math.Sin(th)));
                    }
                    break;
                }
            }
            double rot = U(0, 2 * Math.PI), cx = pts.Average(q => q.X), cy = pts.Average(q => q.Y);
            Wgs84 W(double x, double y)
            {
                double dx = x - cx, dy = y - cy;
                return plane.ConvertGeoCoordToWgs84(new GeoCoord(dx * Math.Sin(rot) + dy * Math.Cos(rot), dx * Math.Cos(rot) - dy * Math.Sin(rot)));
            }
            double ab = U(0, Math.PI);
            var fd = new FieldData { Name = $"{(islands ? "I" : "G")}{i:00} {kinds[kind]}", Origin = origin, Outer = pts.Select(q => W(q.X, q.Y)).ToList() };
            if (islands)
            {
                // One or two obstacles (a pond, a pylon's base, a clump of trees) well inside the field.
                double spanX = pts.Max(q => q.X) - pts.Min(q => q.X), spanY = pts.Max(q => q.Y) - pts.Min(q => q.Y);
                int n = 1 + i % 2;
                for (int o = 0; o < n; o++)
                {
                    double ox = cx + U(-0.2, 0.2) * spanX + (n == 2 ? (o == 0 ? -0.12 : 0.12) * spanX : 0), oy = cy + U(-0.2, 0.2) * spanY, rad = U(4, 22), ph = U(0, 6.28);
                    var isl = new List<Wgs84>();
                    for (int q = 0; q < 12; q++)
                    {
                        double th = q * 2 * Math.PI / 12, rr = rad * (1 + 0.25 * Math.Sin(2 * th + ph));
                        isl.Add(W(ox + rr * Math.Cos(th), oy + rr * Math.Sin(th)));
                    }
                    fd.Inner.Add(isl);
                }
            }
            fd.Tracks.Add(($"AB {ab * 180 / Math.PI:F0} deg", new List<Wgs84>
            {
                plane.ConvertGeoCoordToWgs84(new GeoCoord(-50 * Math.Cos(ab), -50 * Math.Sin(ab))),
                plane.ConvertGeoCoordToWgs84(new GeoCoord(50 * Math.Cos(ab), 50 * Math.Sin(ab))),
            }));
            if ((Environment.GetEnvironmentVariable("SPIKE_TRACKS") ?? "").Contains("curve"))
            {
                // Two curves through the middle of the field, as an operator would have driven them: a wave
                // (no bend tighter than about 80 m) and a bow (one gentle bend the whole way), each kept to
                // its longest stretch inside the field, 6 m short of the fence at either end.
                var crnd = new Random(seed * 1000 + i);
                double CU(double a, double b) => a + crnd.NextDouble() * (b - a);
                var local = fd.Outer.Select(q => plane.ConvertWgs84ToGeoCoord(q)).Select(g => (E: g.Easting, N: g.Northing)).ToList();
                bool In(double e, double n)
                {
                    bool inside = false;
                    for (int a = 0, b = local.Count - 1; a < local.Count; b = a++)
                        if ((local[a].N > n) != (local[b].N > n) && e < (local[b].E - local[a].E) * (n - local[a].N) / (local[b].N - local[a].N) + local[a].E) inside = !inside;
                    return inside;
                }
                foreach (string kindName in new[] { "wave", "bow" })
                {
                    double amp = kindName == "wave" ? CU(5, 15) : CU(10, 35), lambda = CU(220, 420), ph = CU(0, 6.28), cab = CU(0, Math.PI), sgn = crnd.Next(2) == 0 ? 1 : -1;
                    var run = new List<(double E, double N)>(); var bestRun = new List<(double E, double N)>();
                    for (double t = -450; t <= 450; t += 2)
                    {
                        double disp = kindName == "wave" ? amp * Math.Sin(2 * Math.PI * t / lambda + ph) : sgn * amp * (1 - t / 300 * (t / 300));
                        double e = t * Math.Sin(cab) + disp * Math.Cos(cab), n = t * Math.Cos(cab) - disp * Math.Sin(cab);
                        if (In(e, n)) { run.Add((e, n)); if (run.Count > bestRun.Count) bestRun = new List<(double E, double N)>(run); }
                        else run.Clear();
                    }
                    if (bestRun.Count < 40) continue;
                    fd.Tracks.Add(($"Curve {kindName}", bestRun.Skip(3).Take(bestRun.Count - 6).Select(q => plane.ConvertGeoCoordToWgs84(new GeoCoord(q.N, q.E))).ToList()));
                }
            }
            list.Add(fd);
        }
        return list;
    }

    internal static List<FieldData> LoadFields()
    {
        if (Environment.GetEnvironmentVariable("SPIKE_FIELDS") is { } gen && gen.StartsWith("gen:"))
        {
            var a = gen.Split(':');
            return Generated(int.Parse(a[1]), int.Parse(a[2]));
        }
        if (Environment.GetEnvironmentVariable("SPIKE_FIELDS") is { } isl && isl.StartsWith("isl:"))
        {
            var a = isl.Split(':');
            return Generated(int.Parse(a[1]), int.Parse(a[2]), islands: true);
        }
        string dir = TestContext.CurrentContext.TestDirectory;
        while (!File.Exists(Path.Combine(dir, "AgOpenWeb.sln"))) dir = Path.GetDirectoryName(dir)!;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,
            "Tests/AgOpenWeb.FieldJobScenarios.Tests/TestData/fields.json")));
        static List<Wgs84> Ring(JsonElement e) =>
            e.EnumerateArray().Select(p => new Wgs84(p[0].GetDouble(), p[1].GetDouble())).ToList();
        var list = new List<FieldData>();
        foreach (var f in doc.RootElement.GetProperty("fields").EnumerateArray())
        {
            var o = f.GetProperty("origin");
            list.Add(new FieldData
            {
                Name = f.GetProperty("name").GetString() ?? "",
                Origin = new Wgs84(o[0].GetDouble(), o[1].GetDouble()),
                Outer = Ring(f.GetProperty("outer")),
                Tracks = f.GetProperty("tracks").EnumerateArray()
                    .Select(t => (t.GetProperty("name").GetString() ?? "", Ring(t.GetProperty("points")))).ToList(),
            });
        }
        return list;
    }

    [Test]
    public void Walk_the_harness_fields_with_todays_planner()
    {
        string outPath = Environment.GetEnvironmentVariable("SPIKE_OUT")
            ?? Path.Combine(Path.GetTempPath(), "turn-spike-s1.jsonl");
        // SPIKE_SHARD=i/n runs every n-th walk starting at i; SPIKE_ONLY filters by substring.
        var shard = (Environment.GetEnvironmentVariable("SPIKE_SHARD") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        string? only = Environment.GetEnvironmentVariable("SPIKE_ONLY");
        // SPIKE_IDS=file: only the walks whose ids are its lines.
        var ids = Environment.GetEnvironmentVariable("SPIKE_IDS") is { } idFile ? new HashSet<string>(File.ReadAllLines(idFile)) : null;
        int k = -1;
        using var w = new StreamWriter(outPath, append: false);
        foreach (var field in LoadFields())
            foreach (var (trackName, trackPts) in field.Tracks.Where(t => (Environment.GetEnvironmentVariable("SPIKE_TRACKS") ?? "").Contains("curve") ? t.Points.Count > 2 : t.Points.Count == 2))
                foreach (var rig in Rigs)
                    foreach (bool hard in new[] { false, true })
                        foreach (var mode in Modes)
                            foreach (bool left in new[] { true, false })
                            {
                                string id = $"{field.Name}|{trackName}|{rig.Name}|{(hard ? "hard" : "soft")}|{mode.Name}|{(left ? "L" : "R")}";
                                k++;
                                if (k % shard[1] != shard[0]) continue;
                                if (only != null && !id.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
                                if (ids != null && !ids.Contains(id)) continue;
                                var sw = System.Diagnostics.Stopwatch.StartNew();
                                WalkResult res;
                                try { res = new Walk(field, trackPts, rig, hard, mode, left).Run(); }
                                catch (Exception ex) { res = new WalkResult { Threw = ex.GetType().Name + ": " + ex.Message }; }
                                res.Id = id; res.Seconds = sw.Elapsed.TotalSeconds;
                                w.WriteLine(JsonSerializer.Serialize(res, new JsonSerializerOptions { IncludeFields = true }));
                                w.Flush();
                                TestContext.Progress.WriteLine($"{id}: {res.Turns.Count} turns, {res.Notices.Count} notices, end '{res.End}', {res.Seconds:F1} s");
                            }
        TestContext.Out.WriteLine("written " + outPath);
    }

    public sealed class TurnScore
    {
        public int FromPass, ToPass;
        public double PlanE, PlanN;
        public int Points;
        public double Length;
        public bool Left;
        // the checks
        public double MinFence;        // nearest the tractor's path comes to the fence, m (negative: outside)
        public double MinImplFence;    // nearest an implement end comes to the fence, m (negative: outside)
        public double MinRadius;       // tightest bend, m
        public double StartAhead;      // the path's first point ahead of the tractor at planning, m
        public double LandOff;         // the last point's distance from the nearest pass line, m
        public double LandHeadingDeg;  // the last point's heading off the pass's, degrees
        public double LandRoom;        // the next pass inside the turn area from the landing point on, m
        public double MaxGap;          // largest step between two points, m
        public int PassesOver;         // passes moved
        public double FirstGap;       // the first step: 4 m marks the fallback semicircle
        public int Plans;              // how many times this end's turn was planned before it was driven
        // what happened when it was driven
        public bool Completed;
        public double DrivenMinFence;  // the tractor's own track during the turn
        public double DrivenMaxOff;    // furthest the tractor got from the turn path, m
        public double DrivenImplMinFence = double.MaxValue;   // nearest an implement end came to the fence while the turn was driven
        public List<string> Fails = new();
        public string? Path;           // SPIKE_PATHS: the path's points, "e,n e,n ..."
    }

    public sealed class WalkResult
    {
        public string Id = "";
        public double Seconds;
        public string? Threw;
        public string End = "";
        public int Cycles;
        public List<TurnScore> Turns = new();
        public List<string> Notices = new();
        public int SnakePlays, SnakeRanOut, SnakeAheadTaken, AheadTaken, AheadDeadEnd, NotWorth, LateJobs, Retries, NoRoomLeft, OutOfTime, ArcBehind, MissedOffPath; public string? DropTurnIsPlanned; public double WorstLateS, MinAvailS;
        public List<string> Drops = new();
        public int PassesWithRoom;     // passes with 20 m inside the turn area, on the side walked
        public int PassesWorked;
        public int PiecesWorked, PiecesInField;   // pieces of pass (a pass cut by a neck, a bay or an obstacle is several) driven on, and all there are
        public double WalkMinFence;    // nearest the tractor came to the fence in the whole walk
        public double WalkMinObstacle = 1e3, WalkImplMinObstacle = 1e3, UntoldMinObstacle = 1e3, UntoldImplMinObstacle = 1e3;   // Untold: before the operator was told there is no turn at this end   // nearest the tractor and the implement came to an obstacle while AutoSteer was on
        public int Searches, SearchPoses, SearchMaxPoses; public double SearchMs, SearchMaxMs;   // the search planner's work
        public List<string> Detours = new();   // the snake: the order's pass refused, another taken
        // From the app's "no turn" message to the implement, and to the tractor, reaching an obstacle on that pass: metres driven. -1: it did not.
        public double LeadImplM = -1, LeadTractorM = -1; public string? LeadNotice;
        // What the planner said of the end ahead when the app spoke: its cause, metres to it, the stretch's length.
        public string? LeadCause; public double LeadEndM = -1, LeadPieceM = -1;
        // The GPS cycle's own time in the app (a walk on the state machine): every cycle timed.
        public double CycleMeanMs, CycleP99Ms, CycleMaxMs, TableMs; public int CyclesOver10Ms, CyclesOver50Ms, CyclesOver100Ms;
        public string? SlowCycles;   // the ten slowest: "ms@cycle"
        // The planner's worker: jobs, their time; searches still made in the cycle; cycles a turn waited for the worker.
        public string? SyncAsked, AskedOffsets; public int WorkerJobs, SyncSearches, WaitedCycles; public double WorkerMs, WorkerMaxMs, SyncSearchMs;
        public string? Fence, Obstacles, Track;   // SPIKE_PATHS=2: the field and the tractor's track every second, to draw the walk
    }

    private sealed class Walk
    {
        private const double Wheelbase = 2.9, SpeedKmh = 9, Dt = 0.1, Hitch = 1.0, Landing = 20;
        private readonly Rig _rig; private readonly Mode _mode; private readonly bool _hard, _left;
        private readonly LocalPlane _plane;
        private readonly List<Vec2> _fence;
        private readonly List<List<Vec2>> _holes;
        private readonly Vec2 _a; private readonly double _h;   // the AB line's A and heading (radians, 0 north)
        private readonly GpsService _gps; private readonly GpsPipelineService _pipeline;
        private readonly ToolPositionService _tool;
        private readonly CoverageMapService _coverage;
        private bool _painting;
        private readonly TrackModel _track;
        private GpsCycleResult? _last;

        private readonly string _caseKey;
        private readonly bool _curve;
        private readonly PassLines _lines;    // the passes in the spike's frame (X across A to B, Y along)
        public Walk(FieldData f, List<Wgs84> track, Rig rig, bool hard, Mode mode, bool left)
        {
            _curve = track.Count > 2;
            _caseKey = f.Name + "|" + track.Count + "|" + track[0].Latitude + "," + track[0].Longitude + "," + track[^1].Latitude + "," + track[^1].Longitude;
            _rig = rig; _mode = mode; _hard = hard; _left = left;
            _plane = new LocalPlane(f.Origin, new SharedFieldProperties());
            Vec2 L(Wgs84 p) { var g = _plane.ConvertWgs84ToGeoCoord(p); return new Vec2(g.Easting, g.Northing); }
            _fence = f.Outer.Select(L).ToList();
            _holes = f.Inner.Select(h => h.Select(L).ToList()).ToList();
            _a = L(track[0]); var b = L(track[^1]);
            _h = Math.Atan2(b.Easting - _a.Easting, b.Northing - _a.Northing);

            ConfigurationStore.SetInstance(new ConfigurationStore());
            var c = ConfigurationStore.Instance;
            c.Vehicle.Wheelbase = Wheelbase; c.Vehicle.MaxSteerAngle = 40; c.Vehicle.TrackWidth = 1.9;
            c.Vehicle.AntennaPivot = 0; c.Vehicle.AntennaOffset = 0; c.Vehicle.AntennaHeight = 0;
            c.Vehicle.ThreePointHitchLength = c.Vehicle.FrontHitchLength = Hitch;
            c.Tool.Width = rig.Width; c.NumSections = 1; c.Tool.SetSectionWidth(0, (int)(rig.Width * 100));
            c.Tool.Overlap = 0; c.Tool.IsToolFrontFixed = false; c.Tool.IsToolRearFixed = true;
            c.Tool.IsToolTrailing = false; c.Tool.IsToolTBT = false; c.Tool.WorkingPointFromHitch = 0;
            c.Guidance.UTurnRadius = rig.Radius; c.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;
            c.Guidance.UTurnStyle = rig.Style;
            c.Connections.IsDualGps = true; c.Connections.AutoDualFix = false;

            _gps = new GpsService(); _gps.Start();
            _tool = new ToolPositionService(c);
            var coverage = _coverage = new CoverageMapService(c);
            coverage.SetFieldBounds(_fence.Min(p => p.Easting) - 20, _fence.Max(p => p.Easting) + 20, _fence.Min(p => p.Northing) - 20, _fence.Max(p => p.Northing) + 20);
            var sections = new SectionControlService(_tool, coverage, c);
            var autoSteer = new AutoSteerService(new TrackGuidanceService(), Substitute.For<IUdpCommunicationService>(), _gps, c);
            var offset = new PolygonOffsetService();
            _pipeline = new GpsPipelineService(_gps, _tool, new TrackGuidanceService(), sections, coverage, autoSteer,
                new YouTurnGuidanceService(),
                new YouTurnStateMachine(new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, c),
                    new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c),
                    NullLogger<YouTurnStateMachine>.Instance, c),
                Substitute.For<IAudioService>(), new PipelineIntents(), new GpsHeadingFusionService(c),
                NullLogger<GpsPipelineService>.Instance, c, new PositionEstimator());
            _pipeline.SetLocalPlane(_plane);
            _pipeline.SynchronousMode = true;
            _pipeline.CycleCompleted += r => _last = r;
            _pipeline.Start();
            _pipeline.SetHasActiveField(true);
            _pipeline.SetSimulatorEnabled(true);
            _pipeline.SetBoundary(new Boundary
            {
                OuterBoundary = new BoundaryPolygon
                {
                    Points = _fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = hard,
                },
                InnerBoundaries = _holes.Select(h => new BoundaryPolygon { Points = h.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() }).ToList(),
            });
            // The harness's headland: 16 m from the whole boundary.
            var head = offset.CreateInwardOffset(_fence, 16);
            _pipeline.SetHeadlandLine(head is { Count: > 2 } ? offset.CalculatePointHeadings(head) : null);
            _pipeline.SetHeadlandOn(true);
            _pipeline.SetYouTurnConfig(mode.Skip, mode.Snake, 16, 16, mode.Alternate);
            _track = _curve
                ? TrackModel.FromCurve("Curve", CurveProcessing.CalculateHeadings(track.Select(L).Select(q => new Vec3(q.Easting, q.Northing, 0)).ToList()))
                : TrackModel.FromABLine("AB", new Vec3(_a.Easting, _a.Northing, _h), new Vec3(b.Easting, b.Northing, _h));
            // A curve's passes are the lines the guidance steers on: the app's own offset, bend limit and run-on.
            _lines = !_curve ? PassLines.Straight(rig.Width, rig.Width / 2) : new PassLines(k =>
            {
                var pass = CurveProcessing.CurvePass(_track.Points, Models.Track.PassGeometry.Offset(_track, k, rig.Width), false, rig.Radius);
                return pass.Points.Count < 2 ? null
                    : CurveProcessing.ExtendPass(pass).Select(q => (Across(q.Easting, q.Northing), Along(q.Easting, q.Northing))).ToList();
            });
            _pipeline.SetActiveTrack(_track, 0, 0);
            _pipeline.SetYouTurnEnabled(true);
            _pipeline.SetNextUTurnDirectionLeftOverride(left);
        }

        // ── geometry, on purpose not the app's ─────────────────────────────────────────────
        /// <summary>Distance to a polygon's edge, positive inside it.</summary>
        private static double Signed(List<Vec2> poly, double e, double n)
        {
            double best = double.MaxValue; bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var a = poly[j]; var b = poly[i];
                double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing;
                double t = Math.Clamp(((e - a.Easting) * dx + (n - a.Northing) * dy) / (dx * dx + dy * dy), 0, 1);
                best = Math.Min(best, Math.Sqrt(Math.Pow(a.Easting + t * dx - e, 2) + Math.Pow(a.Northing + t * dy - n, 2)));
                if ((b.Northing > n) != (a.Northing > n) && e < (a.Easting - b.Easting) * (n - b.Northing) / (a.Northing - b.Northing) + b.Easting) inside = !inside;
            }
            return inside ? best : -best;
        }
        /// <summary>Distance to the nearest obstacle's edge, negative inside one; large when there is none.</summary>
        private double Obstacle(double e, double n) => _holes.Count == 0 ? 1e3 : _holes.Min(h => -Signed(h, e, n));
        /// <summary>Distance to the fence or the nearest obstacle, negative outside the field or inside an obstacle.</summary>
        private double Fence(double e, double n) => Math.Min(Signed(_fence, e, n), Obstacle(e, n));
        /// <summary>Nearest any point of the implement's bar (every 1.5 m or less) is to an obstacle, the tractor at this pose.</summary>
        private double ImplObstacle(double e, double n, double h)
        {
            if (_holes.Count == 0) return 1e3;
            double be = e - Math.Sin(h) * Hitch, bn = n - Math.Cos(h) * Hitch, best = double.MaxValue;
            int m = Math.Max(2, (int)Math.Ceiling(_rig.Width / 1.5));
            for (int i = 0; i <= m; i++)
            {
                double o = -_rig.Width / 2 + _rig.Width * i / m;
                best = Math.Min(best, Obstacle(be + Math.Cos(h) * o, bn - Math.Sin(h) * o));
            }
            return best;
        }
        private bool InTurnArea(double e, double n) => Fence(e, n) >= _rig.FromBoundary - 0.05;
        // Across the AB line (to its right, m) and along it from A.
        private double Across(double e, double n) => (e - _a.Easting) * Math.Cos(_h) - (n - _a.Northing) * Math.Sin(_h);
        private double Along(double e, double n) => (e - _a.Easting) * Math.Sin(_h) + (n - _a.Northing) * Math.Cos(_h);
        private (double E, double N) At(double across, double along) =>
            (_a.Easting + across * Math.Cos(_h) + along * Math.Sin(_h), _a.Northing - across * Math.Sin(_h) + along * Math.Cos(_h));
        private double PassAcross(int pass) => pass * _rig.Width + _rig.Width / 2;
        private int PassOf(double across) => (int)Math.Floor(across / _rig.Width);
        /// <summary>The point s along a pass (a straight track: s is the distance along it from A).</summary>
        private (double E, double N) PassPt(int pass, double s)
        {
            if (!_curve) return At(PassAcross(pass), s);
            var p = _lines.Pose(pass, s);
            return At(p.X, p.Y);
        }
        /// <summary>The stretch of s a pass has; none when the track has no such pass.</summary>
        private (double Lo, double Hi) Range(int pass) =>
            !_curve ? (-3000, 3000) : _lines.Get(pass) is { } l ? (l.Lo, l.Hi) : (0, -1);
        /// <summary>The way a pass runs at s, as a heading (0 north).</summary>
        private double PassHeading(int pass, double s) => _curve ? _h + Math.PI / 2 - _lines.Pose(pass, s).Th : _h;
        private int PassAt(double e, double n) => _curve ? _lines.NearestPass(Across(e, n), Along(e, n), _rig.Width) : PassOf(Across(e, n));
        /// <summary>The first and last pass that can lie in the field.</summary>
        private (int Lo, int Hi) PassSpan()
        {
            int lo = int.MaxValue, hi = int.MinValue;
            foreach (var p in _fence) { int k = PassAt(p.Easting, p.Northing); lo = Math.Min(lo, k); hi = Math.Max(hi, k); }
            return (lo, hi);
        }

        /// <summary>Metres of a pass inside the turn area, from <paramref name="along"/> on in direction dir.</summary>
        private double Room(int pass, double along, int dir)
        {
            double room = 0; var range = Range(pass);
            for (double s = 0; s < 2000; s += 0.5)
            {
                if (along + dir * s < range.Lo || along + dir * s > range.Hi) break;
                var (e, n) = PassPt(pass, along + dir * s);
                // A stretch outside the turn line that stays inside the fence is still the pass
                // (Docs/UTURN.md, J19): the pass ends where it leaves the field.
                if (Fence(e, n) <= 0) break;
                if (InTurnArea(e, n)) room = s;
            }
            return room;
        }
        /// <summary>Longest stretch of a pass inside the turn area.</summary>
        private double LongestInside(int pass)
        {
            double best = 0, run = 0; var range = Range(pass);
            for (double s = range.Lo; s < range.Hi; s += 1)
            {
                var (e, n) = PassPt(pass, s);
                if (InTurnArea(e, n)) { run += 1; best = Math.Max(best, run); } else run = 0;
            }
            return best;
        }

        private GpsCycleResult Cycle(double e, double n, double h)
        {
            _tool.Update(new Vec3(e, n, h), h);
            var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
            double deg = h * 180 / Math.PI; if (deg < 0) deg += 360;
            _gps.UpdateGpsData(new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Easting = e, Northing = n, Heading = deg, Speed = SpeedKmh / 3.6 },
                FixQuality = 4, HasDualHeading = true, ImuHeading = deg, ImuValid = true,
                SentenceType = GpsSentenceType.Simulator, IsValid = true,
            });
            return _last!;
        }

        /// <summary>
        /// The same walk with the spike's planner in place of the state machine's turns
        /// (SPIKE_PLANNER=spike, or spike2 to look two turns ahead when the mode's own next pass
        /// is refused). On a pass the real pipeline steers, its U-turn off. At the end of the piece
        /// of pass the tractor is on (the pass table), the turn is planned (candidates and the one
        /// check), scored by the same scorer as today's, and driven with the app's turn follower.
        /// The order is the mode's, as read from today's walks: normal the next pass, skip one the
        /// next but one, alternate +2, -1, +2, the snake out by twos and back on the passes between.
        /// </summary>
        private WalkResult RunSpike(bool lookAhead)
        {
            var res = new WalkResult { WalkMinFence = double.MaxValue };
            try
            {
                var (se, sn, startPass) = StartPoint();
                double e = se, n = sn, h = _startHeading, step = SpeedKmh / 3.6 * Dt, steer = 0, xte = 0;
                _pipeline.SetYouTurnEnabled(false);
                for (int i = 0; i < 3; i++) Cycle(e, n, h);
                _pipeline.SetAutoSteerEngaged(true);
                var c = ConfigurationStore.Instance;
                bool search = (Environment.GetEnvironmentVariable("SPIKE_PLANNER") ?? "").StartsWith("search");
                if (_curve && !search) throw new InvalidOperationException("a curve is walked by the search planner or today's");
                var (f, sdf) = MakeField(search);
                int curPass = startPass;
                var follower = new YouTurnGuidanceService();
                var memo = new Dictionary<(int, PassTables.Piece, int, int), TurnPlanning.Plan>();
                var stats = new TurnSearchSpike.Stats();
                TurnPlanning.Plan PlanTo(int k, PassTables.Piece p, int dir, int k2) =>
                    memo.TryGetValue((k, p, dir, k2), out var known) ? known : memo[(k, p, dir, k2)] = search
                        ? TurnSearchSpike.Search(f, sdf!, k, p, dir, k2, dir > 0 ? p.From : p.To, stats)
                        : TurnPlannerSpikeS3.PlanTurn(f, k, p, dir, k2);
                int side = _left ? -1 : 1, turnNo = 0;
                var done = new HashSet<(int, PassTables.Piece)>();
                var drivenPieces = new HashSet<(int, PassTables.Piece)>();   // done also holds a piece a turn is going to
                var worked = new HashSet<int>();
                (int K, PassTables.Piece P, int Dir)? planned = null;
                TurnPlanning.Plan? plan = null; int sideAfter = side;
                List<Vec3>? turnPath = null; TurnScore? cur = null; bool turning = false;
                bool toldNoTurn = false; bool traced = false;
                int offTicks = 0, engages = 0, lastTurnCycle = 0, turnSteps = 0; var driven = new List<(double, double)>();
                List<int>? snakeSeq = null; int snakeAt = 0;
                // SPIKE_BOOK=pass: a pass counts as worked by its number, as the app does; otherwise by its pieces.
                bool byPiece = search && Environment.GetEnvironmentVariable("SPIKE_BOOK") != "pass";
                bool Worked(int q) => byPiece ? f.Table.Pieces.GetValueOrDefault(q)?.All(pc => done.Contains((q, pc))) ?? true : worked.Contains(q);
                const int MaxCycles = 400_000;

                // The mode's next pass from pass k, or why there is none.
                (TurnPlanning.Plan? Plan, int SideAfter, string Why) Choose(int k, PassTables.Piece p, int dir, double maxBack)
                {
                    // The turn from here starts ahead of the tractor; turns further on are asked without that.
                    // A pass in pieces (a neck, a bay, an obstacle) is worked piece by piece: a piece already worked is no place to land.
                    TurnPlanning.Plan PlanFromHere(int k2) => search
                        ? TurnSearchSpike.Search(f, sdf!, k, p, dir, k2, p.End(dir) - dir * (maxBack + 5), stats, taken: byPiece ? to => done.Contains((k2, to)) : null)
                        : TurnPlannerSpikeS3.PlanTurn(f, k, p, dir, k2, maxBack);
                    if (_mode.Snake && search)
                    {
                        // The app's own snake: its order for the whole field from the pass started on (SwathOrderingService),
                        // and when the order's pass is refused, the nearest pass still to do within four, the order's side first
                        // (YouTurnStateMachine.TurnOntoNearestOpenPass). The order is the mode's; only the turn is the planner's.
                        if (snakeSeq == null)
                        {
                            int lo = startPass, hi = startPass;
                            while (f.Table.Pieces.ContainsKey(lo - 1)) lo--;
                            while (f.Table.Pieces.ContainsKey(hi + 1)) hi++;
                            snakeSeq = AgOpenWeb.Services.Track.SwathOrderingService.SkipAndFillFrom(lo, hi, startPass, 2);
                            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null) Console.Error.WriteLine($"SNAKE {lo}..{hi} from {startPass}; table passes {f.Table.Pieces.Keys.Min()}..{f.Table.Pieces.Keys.Max()} ({f.Table.Pieces.Count}); order {string.Join(",", snakeSeq)}");
                        }
                        int at = snakeSeq.IndexOf(k);
                        if (at >= 0) snakeAt = at;
                        int? order = null;
                        for (int q = snakeAt + 1; q < snakeSeq.Count && order == null; q++) if (!Worked(snakeSeq[q])) order = snakeSeq[q];
                        // By piece: the order is gone through again for the pieces left behind on the other side of a neck or bay.
                        for (int q = 0; byPiece && q < snakeSeq.Count && order == null; q++) if (snakeSeq[q] != k && !Worked(snakeSeq[q])) order = snakeSeq[q];
                        if (order is not { } op) return (null, side, "Field complete: all passes worked");
                        var first = PlanFromHere(op);
                        if (lookAhead)
                        {
                            // Looking turns ahead (search2): the order's pass and the nearest passes still to do are each played
                            // on for SPIKE_DEPTH more turns (default 3) by the snake's own rule, on a copy of what is worked, and
                            // the one whose turns cost the least for the pass they reach is taken: metres of turn for a metre
                            // of pass, a play that runs out of turns with passes left counting 300 m more.
                            int depth = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_DEPTH"), out int dv) ? dv : 3;
                            IEnumerable<int> Near(int from, int towards, Func<int, bool> isDone)
                            {
                                foreach (int sd in new[] { Math.Sign(towards - from), -Math.Sign(towards - from) })
                                {
                                    if (sd == 0) continue;
                                    int looked = 0;
                                    foreach (int q in snakeSeq.Distinct().Where(q => q != towards && Math.Sign(q - from) == sd && Math.Abs(q - from) <= 4)
                                                 .OrderBy(q => Math.Abs(q - from) < 2 ? 1 : 0).ThenBy(q => Math.Abs(q - from)))
                                    {
                                        if (isDone(q)) continue;
                                        if (++looked > 2) break;
                                        yield return q;
                                    }
                                }
                            }
                            double Play((int K2, TurnPlanning.Plan Pl) c0)
                            {
                                var sim = new HashSet<(int, PassTables.Piece)>(done) { (k, p), (c0.K2, c0.Pl.To!) };
                                bool SimWorked(int q) => f.Table.Pieces.GetValueOrDefault(q)?.All(pc => sim.Contains((q, pc))) ?? true;
                                double turns = c0.Pl.Length, ground = c0.Pl.To!.To - c0.Pl.To.From; bool ranOut = false;
                                int ck = c0.K2, cd = -dir; var cp = c0.Pl.To!;
                                for (int d = 0; d < depth; d++)
                                {
                                    int ia = snakeSeq.IndexOf(ck); int? o = null;
                                    for (int q = ia + 1; q < snakeSeq.Count && o == null; q++) if (!SimWorked(snakeSeq[q])) o = snakeSeq[q];
                                    for (int q = 0; q < snakeSeq.Count && o == null; q++) if (snakeSeq[q] != ck && !SimWorked(snakeSeq[q])) o = snakeSeq[q];
                                    if (o is not { } on) break;   // the field is done: nothing more to pay
                                    TurnPlanning.Plan? next = null; int nk = on;
                                    var t = PlanTo(ck, cp, cd, on);
                                    if (t.Found && !sim.Contains((on, t.To!))) next = t;
                                    else
                                        foreach (int q in Near(ck, on, SimWorked).ToList())
                                        {
                                            var alt = PlanTo(ck, cp, cd, q);
                                            if (alt.Found && !sim.Contains((q, alt.To!))) { next = alt; nk = q; break; }
                                        }
                                    if (next == null) { turns += 300; ranOut = true; break; }
                                    turns += next.Length; ground += next.To!.To - next.To.From;
                                    ck = nk; cp = next.To; cd = -cd; sim.Add((ck, cp));
                                }
                                // SPIKE_DEPTH_RULE=deadend: only running out of turns counts; otherwise the order's pass (first) is kept.
                                if (Environment.GetEnvironmentVariable("SPIKE_DEPTH_RULE") is "deadend" or "lazy") return ranOut ? 1 : 0;
                                return turns / Math.Max(1, ground);
                            }
                            bool lazy = Environment.GetEnvironmentVariable("SPIKE_DEPTH_RULE") == "lazy";
                            // SPIKE_DEPTH_RULE=lazy: the order's pass is played on first and taken when it does not run out of
                            // turns; only then are the passes beside it looked at, and the first that does not run out is taken.
                            if (lazy && first.Found && !done.Contains((op, first.To!)) && Play((op, first)) < 1) return (first, side, "");
                            var cands = new List<(int K2, TurnPlanning.Plan Pl)>();
                            if (first.Found && !done.Contains((op, first.To!))) cands.Add((op, first));
                            foreach (int q in Near(k, op, Worked).ToList())
                            {
                                var alt = PlanFromHere(q);
                                if (alt.Found && !done.Contains((q, alt.To!))) cands.Add((q, alt));
                            }
                            if (cands.Count == 0) return (null, side, first.Found ? "the next pass is worked already" : $"No U-turn onto the next pass ({op}): " + first.Miss);
                            if (lazy)
                            {
                                foreach (var c in cands.Skip(first.Found && !done.Contains((op, first.To!)) ? 1 : 0))
                                    if (Play(c) < 1) { res.Detours.Add($"pass {k}: the order's pass {op} runs out of turns, turned onto {c.K2}"); return (c.Pl, side, ""); }
                                return (cands[0].Pl, side, "");
                            }
                            var best = cands.Count == 1 ? cands[0] : cands.OrderBy(Play).First();
                            if (best.K2 != op) res.Detours.Add($"pass {k}: looking ahead, turned onto {best.K2} and not the order's {op}");
                            return (best.Pl, side, "");
                        }
                        if (first.Found && !done.Contains((op, first.To!))) return (first, side, "");
                        foreach (int sd in new[] { Math.Sign(op - k), -Math.Sign(op - k) })
                        {
                            int looked = 0;
                            foreach (int q in snakeSeq.Distinct().Where(q => q != op && Math.Sign(q - k) == sd && Math.Abs(q - k) <= 4)
                                         .OrderBy(q => Math.Abs(q - k) < 2 ? 1 : 0).ThenBy(q => Math.Abs(q - k)))
                            {
                                if (Worked(q)) continue;
                                if (++looked > 2) break;
                                var alt = PlanFromHere(q);
                                if (alt.Found && !done.Contains((q, alt.To!)))
                                {
                                    res.Detours.Add($"pass {k}: the order's pass {op} refused ({(first.Found ? "taken" : first.Miss)}), turned onto {q}");
                                    return (alt, side, "");
                                }
                            }
                        }
                        return (null, side, first.Found ? "the next pass is worked already" : $"No U-turn onto the next pass ({op}): " + first.Miss);
                    }
                    var tries = new List<(int K2, int SideAfter)>();
                    if (_mode.Snake) { tries.Add((k + 2 * side, side)); tries.Add((k + side, -side)); tries.Add((k - side, -side)); }
                    else if (_mode.Alternate) tries.Add((k + (turnNo % 3 == 1 ? -1 : 2) * side, side));
                    else tries.Add((k + (_mode.Skip + 1) * side, side));
                    string why = "";
                    foreach (var (k2, after) in tries)
                    {
                        if (!f.Table.Pieces.ContainsKey(k2)) { if (why == "") why = "End of field reached"; continue; }
                        var pl = PlanFromHere(k2);
                        if (pl.Found && !done.Contains((k2, pl.To!))) return (pl, after, "");
                        // The reason told is the first pass refused; "complete" only when every pass tried is worked.
                        string w1 = pl.Found ? (_mode.Snake ? "Field complete: all passes worked" : "the next pass is worked already") : $"No U-turn onto the next pass ({k2}): " + pl.Miss;
                        if (why == "" || why.StartsWith("Field complete") || why.StartsWith("End of field")) why = w1;
                    }
                    if (lookAhead)
                    {
                        // Any pass not yet worked within three, either side; first one from which a further turn can be made.
                        (TurnPlanning.Plan Plan, int After)? fallback = null;
                        foreach (int sgn in new[] { side, -side })
                            for (int j = 1; j <= 3; j++)
                            {
                                int k2 = k + sgn * j;
                                var pl = PlanFromHere(k2);
                                if (!pl.Found || done.Contains((k2, pl.To!))) continue;
                                bool onward = false;
                                foreach (int s2 in new[] { 1, -1 })
                                    for (int j2 = 1; j2 <= 3 && !onward; j2++)
                                    {
                                        var next = PlanTo(k2, pl.To!, -dir, k2 + s2 * j2);
                                        onward = next.Found && !done.Contains((k2 + s2 * j2, next.To!)) && !(k2 + s2 * j2 == k && ReferenceEquals(next.To, p));
                                    }
                                if (onward) return (pl, side, "");
                                fallback ??= (pl, side);
                            }
                        if (fallback is { } fb) return (fb.Plan, fb.After, "");
                    }
                    return (null, side, why);
                }

                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < MaxCycles; i++)
                {
                    if (clock.Elapsed.TotalMinutes > 6) { res.End = "the walk took over 6 minutes"; break; }
                    res.Cycles = i + 1;
                    if (_drawn != null && i % 10 == 0) _drawn.Append(FormattableString.Invariant($"{e:F1},{n:F1} "));
                    double fd = Fence(e, n);
                    res.WalkMinFence = Math.Min(res.WalkMinFence, fd);
                    if (_holes.Count > 0)
                    {
                        double to = Obstacle(e, n), io = ImplObstacle(e, n, h);
                        res.WalkMinObstacle = Math.Min(res.WalkMinObstacle, to);
                        res.WalkImplMinObstacle = Math.Min(res.WalkImplMinObstacle, io);
                        if (!toldNoTurn) { res.UntoldMinObstacle = Math.Min(res.UntoldMinObstacle, to); res.UntoldImplMinObstacle = Math.Min(res.UntoldImplMinObstacle, io); }
                        if (!toldNoTurn && io < 0 && !traced && Environment.GetEnvironmentVariable("SPIKE_TRACE") != null)
                        {
                            traced = true;
                            Console.Error.WriteLine($"TOUCH cycle {i} turning {turning} turns {res.Turns.Count} across {Across(e, n):F2} (pass {PassOf(Across(e, n))}, centre {PassAcross(PassOf(Across(e, n))):F1}) y {Along(e, n):F1} h-off {Math.IEEERemainder(h - _h, 2 * Math.PI) * 180 / Math.PI:F1} impl {io:F2} tractor {to:F2} planned {planned} plan {(plan == null ? "none" : "found")} pieces [{string.Join(" ", (f.Table.Pieces.GetValueOrDefault(PassOf(Across(e, n))) ?? new()).Select(q => $"{q.From:F0}..{q.To:F0}"))}]");
                        }
                    }
                    if (!turning)
                    {
                        var r = Cycle(e, n, h);
                        int k = PassOf(Across(e, n));
                        int dir = Math.Cos(h - _h) >= 0 ? 1 : -1;
                        double y = Along(e, n);
                        if (_curve)
                        {
                            // On a curve: the pass the guidance is on, the distance along it, and the way driven against the way it runs there.
                            k = curPass; y = _lines.Nearest(k, Across(e, n), Along(e, n)).S;
                            dir = Math.Cos(h - PassHeading(k, y)) >= 0 ? 1 : -1;
                        }
                        var piece = f.Table.Pieces.GetValueOrDefault(k)?.FirstOrDefault(q => y >= q.From - 5 && y <= q.To + 5);
                        if (piece != null && fd > 0 && _pipeline.IsAutoSteerEngaged) { done.Add((k, piece)); worked.Add(k); drivenPieces.Add((k, piece)); }
                        if (piece != null && planned != (k, piece, dir))
                        {
                            planned = (k, piece, dir);
                            string why;
                            (plan, sideAfter, why) = Choose(k, piece, dir, (piece.End(dir) - y) * dir - 5);
                            if (plan == null) res.Notices.Add($"pass {k}: {why}");
                            if (plan == null) toldNoTurn = true;   // told until a turn is driven: carrying on along the line is the operator's doing
                        }
                        if (plan != null && ((search ? plan.StartS : plan.Path![0].Y) - 4 * dir - y) * dir <= 0)
                        {
                            var pts = new List<(double X, double Y)>();
                            var first = plan.Path![0]; var last = plan.Path[^1];
                            int toPass = search ? plan.K2 : PassOf(last.X);
                            // The legs in and out lie on the two passes, whatever their shape.
                            for (double s = 4; s > 0.2; s -= 0.4) { if (_curve) { var q = _lines.Pose(k, plan.StartS - dir * s); pts.Add((q.X, q.Y)); } else pts.Add((first.X, first.Y - dir * s)); }
                            pts.AddRange(plan.Path);
                            for (double s = 0.4; s <= 12; s += 0.4) { if (_curve) { var q = _lines.Pose(toPass, plan.EndS - dir * s); pts.Add((q.X, q.Y)); } else pts.Add((last.X, last.Y - dir * s)); }
                            turnPath = new List<Vec3>();
                            for (int q = 0; q < pts.Count; q++)
                            {
                                int j = q + 1 < pts.Count ? q + 1 : q, q0 = j == q ? q - 1 : q;
                                var (pe, pn) = At(pts[q].X, pts[q].Y); var (e0, n0) = At(pts[q0].X, pts[q0].Y); var (e1, n1) = At(pts[j].X, pts[j].Y);
                                turnPath.Add(new Vec3(pe, pn, Math.Atan2(e1 - e0, n1 - n0)));
                            }
                            // Scored without the legs along the two passes: there the rig is where the pass puts it.
                            var core = turnPath.GetRange(10, plan.Path.Count);
                            cur = Score(core, e, n, h, k, toPass < k == dir > 0, _curve ? toPass : null);
                            cur.StartAhead = 0; cur.Plans = 1; cur.DrivenMinFence = double.MaxValue;
                            if (Environment.GetEnvironmentVariable("SPIKE_PATHS") != null)
                                cur.Path = string.Join(" ", turnPath.Select(q => FormattableString.Invariant($"{q.Easting:F1},{q.Northing:F1}")));
                            res.Turns.Add(cur);
                            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null && res.Turns.Count < 40)
                                Console.Error.WriteLine($"{i} TURN from pass {k} dir {dir} y {y:F1} piece {piece!.From:F0}..{piece.To:F0} -> pass {toPass} {plan.Word} back {plan.Back1}/{plan.Back2} start y {first.Y:F1} end y {last.Y:F1} len {plan.Length:F0}");
                            done.Add((cur.ToPass, plan.To!));   // taken: never the next pass of a later plan
                            toldNoTurn = false;
                            turning = true; turnSteps = 0; driven.Clear(); side = sideAfter; turnNo++; plan = null;
                            continue;
                        }
                        if (r.AutoSteerDisengagedThisCycle)
                            res.Drops.Add($"pass {k} at ({e:F0},{n:F0}) fence {fd:F1}: {r.DisengageReason}");
                        if (!_pipeline.IsAutoSteerEngaged)
                        {
                            if (++offTicks > 20 && engages < 1) { _pipeline.SetAutoSteerEngaged(true); engages++; offTicks = 0; }
                            else if (offTicks > 20) { res.End = "autosteer off"; break; }
                            steer = 0;
                        }
                        else steer = _pipeline.SimulatorSteerAngle;
                        if (fd < 0)
                        {
                            res.End = "drove out of the field" + (_pipeline.IsAutoSteerEngaged ? ", AutoSteer on" : "")
                                + "; last notice: " + (res.Notices.Count > 0 ? res.Notices[^1] : "none");
                            break;
                        }
                        if (i - lastTurnCycle > 60_000) { res.End = "no turn for 60000 cycles"; break; }
                    }
                    else
                    {
                        var o = follower.CalculateGuidance(new Models.YouTurn.YouTurnGuidanceInput
                        {
                            TurnPath = turnPath!, PivotPosition = new Vec3(e, n, h),
                            SteerPosition = new Vec3(e + Math.Sin(h) * Wheelbase, n + Math.Cos(h) * Wheelbase, h),
                            Wheelbase = Wheelbase, MaxSteerAngle = c.Vehicle.MaxSteerAngle, UseStanley = c.Guidance.IsStanley,
                            StanleyHeadingErrorGain = c.Guidance.StanleyHeadingErrorGain, StanleyDistanceErrorGain = c.Guidance.StanleyDistanceErrorGain,
                            GoalPointDistance = AgOpenWeb.Services.Pipeline.GoalLookAheadDistance.For(c, SpeedKmh, xte),
                            UTurnCompensation = c.Guidance.UTurnCompensation, FixHeading = h, AvgSpeed = SpeedKmh, IsReverse = false, UTurnStyle = c.Guidance.UTurnStyle,
                        });
                        // The state machine hands a turn back with 4 m of it left; the follower alone says "complete"
                        // only some metres past the path's last point, where another part of a tight turn can be nearer.
                        var endPt = turnPath![^1];
                        bool handBack = turnSteps * step > 0.7 * cur!.Length
                            && Math.Sqrt(Math.Pow(endPt.Easting - e, 2) + Math.Pow(endPt.Northing - n, 2)) < 4;
                        if (o.IsTurnComplete || handBack)
                        {
                            turning = false; cur!.Completed = true; lastTurnCycle = i; planned = null;
                            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") != null && res.Turns.Count < 40)
                                Console.Error.WriteLine($"{i} DONE at across {Across(e, n):F1} (pass {PassOf(Across(e, n))}) y {Along(e, n):F1} h-off {(h - _h) * 180 / Math.PI:F0}");
                            // The pipeline is put on the pass landed on (the state machine does it for its own turns).
                            _pipeline.SetActiveTrack(_track, cur.ToPass, 0);
                            curPass = cur.ToPass;
                            continue;
                        }
                        steer = o.SteerAngle; xte = o.DistanceFromCurrentLine;
                        cur!.DrivenMinFence = Math.Min(cur.DrivenMinFence, fd);
                        cur.DrivenImplMinFence = Math.Min(cur.DrivenImplMinFence, ImplFence(e, n, h));
                        // Not past the path's last point: the follower says "complete" a few metres beyond it.
                        var tail = turnPath![^1];
                        double toEnd = Math.Sqrt(Math.Pow(tail.Easting - e, 2) + Math.Pow(tail.Northing - n, 2));
                        double offNow = OffPath(turnPath, e, n);
                        if (offNow < toEnd - 0.01) cur.DrivenMaxOff = Math.Max(cur.DrivenMaxOff, offNow);
                        if (fd < -30) { res.End = "left the field by 30 m in a turn"; break; }
                        // Twice the path's length driven and the follower has not said "complete": it lost the path.
                        if (++turnSteps * step > 2 * cur.Length + 40)
                        {
                            res.End = "the follower did not complete the turn";
                            if (Environment.GetEnvironmentVariable("SPIKE_TRACE") is { } tf)
                                File.WriteAllText(tf, "PATH " + string.Join(" ", turnPath.Select(q => FormattableString.Invariant($"{q.Easting:F2},{q.Northing:F2}"))) + "\nDRIVEN " + string.Join(" ", driven.Select(q => FormattableString.Invariant($"{q.Item1:F2},{q.Item2:F2}"))) + "\n");
                            break;
                        }
                        driven.Add((e, n));
                    }
                    h += step / Wheelbase * Math.Tan(steer * Math.PI / 180.0);
                    e += Math.Sin(h) * step; n += Math.Cos(h) * step;
                    if (i == MaxCycles - 1) res.End = "cycle cap";
                }
                res.PassesWorked = worked.Count;
                res.PiecesWorked = done.Count(d => drivenPieces.Contains(d)); res.PiecesInField = f.Table.Pieces.Values.Sum(v => v.Count);
                res.Searches = stats.Searches; res.SearchMs = stats.Ms; res.SearchMaxMs = stats.MaxMs; res.SearchPoses = stats.Expansions; res.SearchMaxPoses = stats.MaxExpansions;
                int dirPass = res.Turns.Count > 0 ? Math.Sign(res.Turns[0].ToPass - res.Turns[0].FromPass) : 0;
                if (dirPass != 0)
                    for (int ps = startPass; Math.Abs(ps - startPass) < 400; ps += dirPass)
                    {
                        double longest = LongestInside(ps);
                        if (longest >= Landing) res.PassesWithRoom++;
                        else if (longest == 0 && Math.Abs(ps - startPass) > 2) break;
                    }
            }
            finally { _pipeline.Stop(); _gps.Stop(); }
            Draw(res);
            return res;
        }

        /// <summary>The field in the spike's frame with its pass table: the planner's, and the measure of the pieces of pass worked for either planner.</summary>
        private (TurnPlanning.Field F, TurnSearchSpike.Sdf? Sdf) MakeField(bool needSdf)
        {
        var c = ConfigurationStore.Instance;
        var f = new TurnPlanning.Field
        {
            Fence = _fence.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList(),
            FromBoundary = _rig.FromBoundary, Width = _rig.Width, Radius = _rig.Radius, Hard = _hard, Edge = _rig.Width / 2,
            Holes = _holes.Select(hl => hl.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList()).ToList(),
        };
        f.Lines = _lines;
        var sdf = needSdf ? TurnSearchSpike.SdfFor(_caseKey, f) : null;
        var offset = new PolygonOffsetService();
        var turnLine = offset.CreateInwardOffset(_fence, _rig.FromBoundary) ?? new List<Vec2>();
        var reach = PassEnds.RigSides(c, onToolLine: true);
        bool lineTable = _curve || Environment.GetEnvironmentVariable("SPIKE_LINETABLE") != null;   // SPIKE_LINETABLE: a straight track through the curve's table, to compare
        if (lineTable) { var span = PassSpan(); f.Table = TurnSearchSpike.TableFor(f, sdf!, span.Lo - 2, span.Hi + 2, Math.Max(reach.Left, reach.Right)); }
        else
        f.Table = PassTables.Build(f.Fence, turnLine.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList(),
            _rig.Width, f.Edge, _hard, Math.Max(reach.Left, reach.Right), Math.Max(reach.Left, reach.Right),
            sdf != null && f.Holes.Count > 0 ? (x, y) => TurnSearchSpike.ObstacleBlocks(f, sdf, x, y) : null);
            return (f, sdf);
        }

        public WalkResult Run()
        {
            if (Environment.GetEnvironmentVariable("SPIKE_PLANNER") is { } planner && (planner.StartsWith("spike") || planner.StartsWith("search")))
                return RunSpike(planner.EndsWith("2"));
            var res = new WalkResult { WalkMinFence = double.MaxValue };
            try
            {
                // Start on the pass through the middle of the field's longest chord along the track.
                var (se, sn, startPass) = StartPoint();
                double e = se, n = sn, h = _startHeading, step = SpeedKmh / 3.6 * Dt, steer = 0;
                // With AutoSteer off the guidance takes the pass nearest the tractor; engaged from the
                // first cycle it stays on the track's own pass, wherever the tractor is.
                // SPIKE_LATE_WARM: the tractor has been working this field. It drives the same pass the other way first, a
                // third of the way along, until the planner has its table of the field; then AutoSteer goes off, and comes
                // on again at the late start. The turns at the end ahead were never asked for: a line joined late.
                if (Late != null && Environment.GetEnvironmentVariable("SPIKE_LATE_WARM") != null && AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Enabled)
                {
                    double we = _warmE, wn = _warmN;
                    for (int i = 0; i < 3; i++) Cycle(we, wn, _warmH);
                    _pipeline.SetAutoSteerEngaged(true);
                    for (int i = 0, ready = 0; i < 2000 && ready < 40; i++)
                    {
                        var wr = Cycle(we, wn, _warmH); AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.SpikeTick();
                        if (wr.YouTurnNotice is { Length: > 0 } wnote) res.Notices.Add($"warm-up, pass {wr.Guidance?.HowManyPathsAway} at ({we:F0},{wn:F0}) cycle {i} fence {Fence(we, wn):F1} obstacle {(_holes.Count > 0 ? Obstacle(we, wn) : 999):F1} impl obstacle {(_holes.Count > 0 ? ImplObstacle(we, wn, _warmH) : 999):F1} zone {wr.YouTurn?.CurrentZone} dist {wr.YouTurn?.DistanceToHeadland:F0}: {wnote}");
                        we += Math.Sin(_warmH) * step / 4; wn += Math.Cos(_warmH) * step / 4;
                        if (AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.TableMs > 0) ready++;
                    }
                    _pipeline.SetAutoSteerEngaged(false);
                }
                for (int i = 0; i < 3; i++) Cycle(e, n, h);
                _pipeline.SetAutoSteerEngaged(true);
                var worked = new HashSet<int>();
                var (mf, _) = MakeField(true);
                var piecesDriven = new HashSet<(int, PassTables.Piece)>();
                IReadOnlyList<Vec3>? seenPath = null; TurnScore? cur = null; bool wasExecuting = false;
                int plans = 0, fromPass = startPass; double firstStartAhead = double.NaN;
                string? tracePath = Environment.GetEnvironmentVariable("SPIKE_TRACE");
                using var trace = tracePath != null ? new StreamWriter(tracePath) : null;
                trace?.WriteLine("FENCE " + string.Join(" ", _fence.Select(q => FormattableString.Invariant($"{q.Easting:F2},{q.Northing:F2}"))));
                trace?.WriteLine(FormattableString.Invariant($"AB {_a.Easting:F2},{_a.Northing:F2} h {_h:F5} w {_rig.Width} d {_rig.FromBoundary} start {startPass}"));
                bool dropped = false; IReadOnlyList<Vec3>? droppedPath = null;
                int arcBehind0 = AgOpenWeb.Services.YouTurn.YouTurnStateMachine.SpikeArcBehind, missed0 = AgOpenWeb.Services.YouTurn.YouTurnStateMachine.SpikeMissedOffPath;
                int engages = 0, offTicks = 0, lastTurnCycle = 0; bool told = false; int toldCycle = 0; string? toldText = null; AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.PassEnd? toldEnd = null;
                const int MaxCycles = 400_000;
                var cycleMs = new List<float>(100_000);
                for (int i = 0; i < MaxCycles; i++)
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    var r = Cycle(e, n, h);
                    cycleMs.Add((float)System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                    // The planner's worker: its jobs are waited for outside the cycle's time and handed over cycles later.
                    if (AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Enabled) AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.SpikeTick();
                    res.Cycles = i + 1;
                    if (_drawn != null && i % 10 == 0) _drawn.Append(FormattableString.Invariant($"{e:F1},{n:F1} "));
                    double fd = Fence(e, n);
                    res.WalkMinFence = Math.Min(res.WalkMinFence, fd);
                    if (r.YouTurnNotice is { Length: > 0 } && !told) { told = true; toldCycle = i; toldText = r.YouTurnNotice; toldEnd = AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Enabled ? AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.Ahead : null; }
                    if (r.YouTurn?.IsExecuting == true) told = false;
                    if (_holes.Count > 0 && _pipeline.IsAutoSteerEngaged)
                    {
                        double to = Obstacle(e, n), io = ImplObstacle(e, n, h);
                        res.WalkMinObstacle = Math.Min(res.WalkMinObstacle, to);
                        res.WalkImplMinObstacle = Math.Min(res.WalkImplMinObstacle, io);
                        if (!told) { res.UntoldMinObstacle = Math.Min(res.UntoldMinObstacle, to); res.UntoldImplMinObstacle = Math.Min(res.UntoldImplMinObstacle, io); }
                        if (told && (io < 0 || to < 0) && res.LeadNotice == null) { res.LeadNotice = toldText ?? ""; if (toldEnd is { } te) { res.LeadCause = te.Cause.ToString(); res.LeadEndM = te.Distance; res.LeadPieceM = te.Length; } }
                        if (told && io < 0 && res.LeadImplM < 0) res.LeadImplM = (i - toldCycle) * step;
                        if (told && to < 0 && res.LeadTractorM < 0) res.LeadTractorM = (i - toldCycle) * step;
                    }
                    if (r.YouTurnNotice is { Length: > 0 } note) res.Notices.Add($"pass {r.Guidance?.HowManyPathsAway}: {note}");
                    var yt = r.YouTurn;
                    bool executing = yt?.IsExecuting == true;
                    // A plan: a path seen before it is driven. Planned again (the snake order does it
                    // every cycle), it is the same end's plan; the first one's start is what counts
                    // for "ahead of the tractor".
                    if (!executing && yt?.TurnPath is { Count: > 2 } pl && !ReferenceEquals(pl, seenPath))
                    {
                        seenPath = pl; plans++;
                        if (double.IsNaN(firstStartAhead))
                            firstStartAhead = (pl[0].Easting - e) * Math.Sin(h) + (pl[0].Northing - n) * Math.Cos(h);
                    }
                    // A turn: the path being driven when the turn starts.
                    if (executing && !wasExecuting && yt!.TurnPath is { Count: > 2 } p)
                    {
                        seenPath = p;
                        cur = Score(p, e, n, h, fromPass, yt.IsTurnLeft);
                        cur.StartAhead = double.IsNaN(firstStartAhead) ? 0 : firstStartAhead;
                        if (cur.StartAhead < -1) cur.Fails.Add($"STARTS-BEHIND {-cur.StartAhead:F1} m");
                        cur.Plans = plans; plans = 0; firstStartAhead = double.NaN;
                        cur.DrivenMinFence = double.MaxValue;
                        if (Environment.GetEnvironmentVariable("SPIKE_PATHS") != null)
                            cur.Path = string.Join(" ", p.Select(q => FormattableString.Invariant($"{q.Easting:F1},{q.Northing:F1}")));
                        res.Turns.Add(cur);
                        if (trace != null) trace.WriteLine($"{i} TURN {cur.FromPass}->{cur.ToPass} at ({e:F1},{n:F1}) len {cur.Length:F0} fails [{string.Join("; ", cur.Fails)}]");
                        if (trace != null) trace.WriteLine("PATH " + string.Join(" ", p.Select(q => FormattableString.Invariant($"{q.Easting:F2},{q.Northing:F2}"))));
                    }
                    if (!executing) fromPass = r.Guidance?.HowManyPathsAway ?? fromPass;
                    // The implement works wherever the tractor is on a pass inside the field: the worked
                    // passes the snake order reads come from the coverage map, which the 100 Hz control
                    // tick paints in the app.
                    {
                        bool work = !executing && fd > 0;
                        // The app marks the pass worked while a section is on, on the pass
                        // (MainViewModel.ApplyResults); the snake order reads that first.
                        if (work && _pipeline.IsAutoSteerEngaged && r.Guidance is { } gd) _track.MarkPathWorked(gd.HowManyPathsAway);
                        double be = e - Math.Sin(h) * Hitch, bn = n - Math.Cos(h) * Hitch, hw = _rig.Width / 2;
                        var lft = new Vec2(be - Math.Cos(h) * hw, bn + Math.Sin(h) * hw);
                        var rgt = new Vec2(be + Math.Cos(h) * hw, bn - Math.Sin(h) * hw);
                        if (work && !_painting) { _coverage.StartMapping(0, lft, rgt); _painting = true; }
                        else if (work) _coverage.AddCoveragePoint(0, lft, rgt);
                        else if (_painting) { _coverage.StopMapping(0); _painting = false; }
                    }
                    if (executing && cur != null && seenPath != null)
                    {
                        cur.DrivenImplMinFence = Math.Min(cur.DrivenImplMinFence, ImplFence(e, n, h));
                        cur.DrivenMinFence = Math.Min(cur.DrivenMinFence, fd);
                        cur.DrivenMaxOff = Math.Max(cur.DrivenMaxOff, OffPath(seenPath, e, n));
                    }
                    if (wasExecuting && !executing && cur != null) { cur.Completed = true; lastTurnCycle = i; }
                    if ((Late != null || Drop != null) && wasExecuting && !executing) { res.End = "first turn done"; break; }
                    if (Drop != null && !dropped && !executing && _pipeline.IsAutoSteerEngaged && yt?.TurnPath is { Count: > 12 } dp
                        && (dp[10].Easting - e) * Math.Sin(h) + (dp[10].Northing - n) * Math.Cos(h) <= 8)
                    { _pipeline.SetAutoSteerEngaged(false); dropped = true; droppedPath = dp; }
                    if (dropped && executing && !wasExecuting) res.DropTurnIsPlanned = ReferenceEquals(yt!.TurnPath, droppedPath) ? "the planned path" : "another path";
                    wasExecuting = executing;
                    if (trace != null && i % 4 == 0)
                        trace.WriteLine(FormattableString.Invariant($"POS {i} {e:F2} {n:F2} {(executing ? 1 : 0)}"));
                    if (trace != null && (i % TraceEvery == 0 || r.YouTurnNotice is { Length: > 0 }))
                        trace.WriteLine($"{i} ({e:F1},{n:F1}) h {h * 180 / Math.PI:F0} pass {r.Guidance?.HowManyPathsAway} fence {fd:F1} exec {executing} as {_pipeline.IsAutoSteerEngaged} steer {steer:F1} dist {(yt?.DistanceToHeadland > 1e9 ? -1 : yt?.DistanceToHeadland):F1} zone {yt?.CurrentZone} path {yt?.TurnPath?.Count} ahead {AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.Ahead} jobs {AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.WorkerJobs} waited {AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last?.WaitedCycles} {r.YouTurnNotice}");
                    if (_pipeline.IsAutoSteerEngaged && !executing && Fence(e, n) > 0)
                        worked.Add(r.Guidance?.HowManyPathsAway ?? int.MinValue);
                    if (_pipeline.IsAutoSteerEngaged && !executing && fd > 0 && r.Guidance is { } gw)
                    {
                        int pk = gw.HowManyPathsAway;
                        double ps = _curve ? _lines.Nearest(pk, Across(e, n), Along(e, n)).S : Along(e, n);
                        if (mf.Table.Pieces.GetValueOrDefault(pk)?.FirstOrDefault(q => ps >= q.From - 5 && ps <= q.To + 5) is { } pc) piecesDriven.Add((pk, pc));
                    }

                    if (r.AutoSteerDisengagedThisCycle)
                        res.Drops.Add($"pass {r.Guidance?.HowManyPathsAway} at ({e:F0},{n:F0}) fence {fd:F1}: {r.DisengageReason}");
                    if (!_pipeline.IsAutoSteerEngaged)
                    {
                        // The operator's job from here; the walk on this side ends (the harness's operator
                        // would turn by hand). Once, AutoSteer is tried again after 2 s, as an operator would.
                        if (++offTicks > (dropped && engages == 0 ? Drop!.Value : 20) && engages < 1) { _pipeline.SetAutoSteerEngaged(true); engages++; offTicks = 0; }
                        else if (offTicks > 20 && engages >= 1) { res.End = "autosteer off"; break; }
                        steer = 0;
                    }
                    else steer = _pipeline.SimulatorSteerAngle;
                    // Out of the field with no turn being driven: the operator's from here. What the app
                    // last said is the outcome.
                    if (fd < 0 && !executing)
                    {
                        res.End = "drove out of the field" + (_pipeline.IsAutoSteerEngaged ? ", AutoSteer on" : "")
                            + "; last notice: " + (res.Notices.Count > 0 ? res.Notices[^1] : "none");
                        break;
                    }
                    if (fd < -30) { res.End = "left the field by 30 m in a turn"; break; }
                    if (i - lastTurnCycle > 60_000) { res.End = "no turn for 60000 cycles"; break; }
                    h += step / Wheelbase * Math.Tan(steer * Math.PI / 180.0);
                    e += Math.Sin(h) * step; n += Math.Cos(h) * step;
                    if (i == MaxCycles - 1) res.End = "cycle cap";
                }
                {
                    var order = Enumerable.Range(0, cycleMs.Count).OrderByDescending(q => cycleMs[q]).ToList();
                    res.CycleMeanMs = cycleMs.Average(); res.CycleMaxMs = cycleMs[order[0]]; res.CycleP99Ms = cycleMs[order[cycleMs.Count / 100]];
                    res.CyclesOver10Ms = cycleMs.Count(q => q > 10); res.CyclesOver50Ms = cycleMs.Count(q => q > 50); res.CyclesOver100Ms = cycleMs.Count(q => q > 100);
                    res.SlowCycles = string.Join(" ", order.Take(10).Select(q => FormattableString.Invariant($"{cycleMs[q]:F1}@{q}")));
                    if (AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Enabled && AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Last is { } sb)
                    {
                        res.TableMs = sb.TableMs; res.Searches = sb.Stats.Searches; res.SearchMs = sb.Stats.Ms; res.SearchMaxMs = sb.Stats.MaxMs;
                        res.SearchPoses = sb.Stats.Expansions; res.SearchMaxPoses = sb.Stats.MaxExpansions;
                        res.ArcBehind = AgOpenWeb.Services.YouTurn.YouTurnStateMachine.SpikeArcBehind - arcBehind0; res.MissedOffPath = AgOpenWeb.Services.YouTurn.YouTurnStateMachine.SpikeMissedOffPath - missed0; res.OutOfTime = sb.Stats.OutOfTime; res.LateJobs = sb.LateJobs; res.Retries = sb.Retries; res.NoRoomLeft = sb.NoRoomLeft; res.NotWorth = sb.NotWorthCount; res.SnakePlays = sb.SnakePlays; res.SnakeRanOut = sb.SnakeRanOut; res.SnakeAheadTaken = sb.SnakeAheadTaken; res.AheadTaken = sb.AheadTaken; res.AheadDeadEnd = sb.AheadDeadEnd; res.WorstLateS = sb.WorstLateS; res.MinAvailS = sb.MinAvailS > 1e9 ? -1 : sb.MinAvailS; res.WorkerJobs = sb.WorkerJobs; res.WorkerMs = sb.WorkerMs; res.WorkerMaxMs = sb.WorkerMaxMs; res.WaitedCycles = sb.WaitedCycles;
                        res.SyncSearches = sb.SyncStats.Searches; res.SyncSearchMs = sb.SyncStats.Ms; res.SyncAsked = string.Join(" ", sb.SyncAsked); res.AskedOffsets = string.Join(" ", sb.AskedOffsets.OrderBy(q => q.Key).Select(q => q.Key + ":" + q.Value));
                    }
                }
                res.PassesWorked = worked.Count(pz => pz != int.MinValue);
                res.PiecesWorked = piecesDriven.Count; res.PiecesInField = mf.Table.Pieces.Values.Sum(v => v.Count);
                // Passes with room on the side walked: from the start pass outward the way the first turn went.
                int dirPass = res.Turns.Count > 0 ? Math.Sign(res.Turns[0].ToPass - res.Turns[0].FromPass) : 0;
                if (dirPass != 0)
                    for (int ps = startPass; Math.Abs(ps - startPass) < 400; ps += dirPass)
                    {
                        double longest = LongestInside(ps);
                        if (longest >= Landing) res.PassesWithRoom++;
                        else if (longest == 0 && Math.Abs(ps - startPass) > 2) break;
                    }
            }
            finally { _pipeline.Stop(); _gps.Stop(); }
            Draw(res);
            return res;
        }

        private readonly System.Text.StringBuilder? _drawn = Environment.GetEnvironmentVariable("SPIKE_PATHS") == "2" ? new() : null;
        private void Draw(WalkResult res)
        {
            if (_drawn == null) return;
            res.Track = _drawn.ToString();
            res.Fence ??= string.Join(" ", _fence.Select(q => FormattableString.Invariant($"{q.Easting:F1},{q.Northing:F1}")));
            res.Obstacles ??= string.Join(";", _holes.Select(hl => string.Join(" ", hl.Select(q => FormattableString.Invariant($"{q.Easting:F1},{q.Northing:F1}")))));
        }
        private double _startHeading, _warmE, _warmN, _warmH;
        // SPIKE_DROP=n: AutoSteer drops 8 m before the first planned turn leaves its pass (a turn is taken from 5.5 m
        // before) and comes on again n cycles (n x 0.25 m) later: 24 is on the path's leg 2 m before the turn, 40 is
        // 2 m past the turn's start, 60 is 7 m past, 100 is 17 m past.
        private static readonly int? Drop = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_DROP"), out int dv) ? dv : null;
        private static readonly int TraceEvery = int.TryParse(Environment.GetEnvironmentVariable("SPIKE_TRACE_EVERY"), out int te) ? te : 50;
        private static double? Late => double.TryParse(Environment.GetEnvironmentVariable("SPIKE_LATE"), System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : null;
        private (double E, double N, int Pass) StartPoint()
        {
            // The pass with the longest stretch inside the turn area, among passes across the field.
            double minA = _fence.Min(p => Across(p.Easting, p.Northing)), maxA = _fence.Max(p => Across(p.Easting, p.Northing));
            int mid = PassOf((minA + maxA) / 2);
            if (_curve) { var span = PassSpan(); mid = (span.Lo + span.Hi) / 2; }
            var range = Range(mid);
            // Its longest stretch inside the turn area: start a third of the way along it.
            double bestFrom = double.NaN, bestLen = 0, from = double.NaN;
            for (double s = range.Lo; s < range.Hi; s += 1)
            {
                var (e, n) = PassPt(mid, s);
                if (InTurnArea(e, n)) { if (double.IsNaN(from)) from = s; if (s - from > bestLen) { bestLen = s - from; bestFrom = from; } }
                else from = double.NaN;
            }
            if (double.IsNaN(bestFrom) || bestLen < 60) throw new InvalidOperationException("no 60 m pass through the middle of the field");
            // SPIKE_LATE=m: AutoSteer comes on this many metres before the end of the stretch (the turn line), as after a
            // dropped turn or a line joined late; the walk ends with its first turn.
            double at = Late is { } late ? bestFrom + bestLen - late : bestFrom + bestLen / 3;
            (_warmE, _warmN) = PassPt(mid, bestFrom + bestLen / 3); _warmH = PassHeading(mid, bestFrom + bestLen / 3) + Math.PI;
            var (se, sn) = PassPt(mid, at);
            _startHeading = PassHeading(mid, at);
            return (se, sn, mid);
        }

        /// <summary>Nearest either end of the implement's bar is to the fence, the tractor at this pose.</summary>
        private double ImplFence(double e, double n, double h)
        {
            double be = e - Math.Sin(h) * Hitch, bn = n - Math.Cos(h) * Hitch, hw = _rig.Width / 2;
            return Math.Min(Fence(be - Math.Cos(h) * hw, bn + Math.Sin(h) * hw), Fence(be + Math.Cos(h) * hw, bn - Math.Sin(h) * hw));
        }

        private static double OffPath(IReadOnlyList<Vec3> path, double e, double n)
        {
            double best = double.MaxValue;
            for (int i = 0; i < path.Count; i++)
                best = Math.Min(best, Math.Sqrt(Math.Pow(path[i].Easting - e, 2) + Math.Pow(path[i].Northing - n, 2)));
            return best;
        }

        private TurnScore Score(IReadOnlyList<Vec3> p, double e, double n, double h, int fromPass, bool left, int? toPass = null)
        {
            var s = new TurnScore { FromPass = fromPass, PlanE = e, PlanN = n, Points = p.Count, Left = left,
                MinFence = double.MaxValue, MinImplFence = double.MaxValue, MinRadius = double.MaxValue };
            // With the search planner in the app, a path begins with 4 m of the pass driven and ends with 12 m of
            // the next pass (SearchTurnBuilder.Build). There the implement is on a pass, working up to the fence
            // as on any pass: its distance to a hard fence is measured on the turn between the two legs only.
            bool legs = AgOpenWeb.Services.YouTurn.Planner.SearchTurnBuilder.Enabled;
            double total = 0, run = 0;
            for (int i = 1; i < p.Count; i++) total += Dist(p[i - 1], p[i]);
            for (int i = 0; i < p.Count; i++)
            {
                s.MinFence = Math.Min(s.MinFence, Fence(p[i].Easting, p[i].Northing));
                if (i > 0)
                {
                    double gap = Math.Sqrt(Math.Pow(p[i].Easting - p[i - 1].Easting, 2) + Math.Pow(p[i].Northing - p[i - 1].Northing, 2));
                    s.Length += gap; s.MaxGap = Math.Max(s.MaxGap, gap);
                }
                // The implement: a bar Hitch behind the pivot, square to the path there.
                double hd = i + 1 < p.Count
                    ? Math.Atan2(p[i + 1].Easting - p[i].Easting, p[i + 1].Northing - p[i].Northing)
                    : Math.Atan2(p[i].Easting - p[i - 1].Easting, p[i].Northing - p[i - 1].Northing);
                double be = p[i].Easting - Math.Sin(hd) * Hitch, bn = p[i].Northing - Math.Cos(hd) * Hitch;
                if (i > 0) run += Dist(p[i - 1], p[i]);
                if (legs && (run < 4.2 || total - run < 12.2)) continue;
                foreach (int side in new[] { -1, 1 })
                    s.MinImplFence = Math.Min(s.MinImplFence,
                        Fence(be + side * Math.Cos(hd) * _rig.Width / 2, bn - side * Math.Sin(hd) * _rig.Width / 2));
            }
            // Tightest bend: the heading's change over 4 m of path (a heading is a chord of 1 m or
            // more, so the points' own scatter and a small kink where two arcs join do not count).
            {
                var cum = new double[p.Count];
                for (int i = 1; i < p.Count; i++) cum[i] = cum[i - 1] + Dist(p[i - 1], p[i]);
                double HeadAt(int i)
                {
                    int j = i; while (j + 1 < p.Count && cum[j] - cum[i] < 1) j++;
                    return j == i ? double.NaN : Math.Atan2(p[j].Easting - p[i].Easting, p[j].Northing - p[i].Northing);
                }
                for (int i = 1, j = 1; i < p.Count; i++)   // from 1: the first point of some paths is a lead point
                {
                    while (j < p.Count && cum[j] - cum[i] < 4) j++;
                    if (j >= p.Count) break;
                    double h1 = HeadAt(i), h2 = HeadAt(j);
                    if (double.IsNaN(h1) || double.IsNaN(h2)) break;
                    double dh = Math.Abs(Math.IEEERemainder(h2 - h1, 2 * Math.PI));
                    if (dh > 1e-6) s.MinRadius = Math.Min(s.MinRadius, (cum[j] - cum[i]) / dh);
                }
            }
            var end = p[^1];
            double across = Across(end.Easting, end.Northing);
            s.ToPass = PassOf(across);
            s.PassesOver = Math.Abs(s.ToPass - fromPass);
            s.LandOff = Math.Abs(across - PassAcross(s.ToPass));
            int back = p.Count - 2;   // the heading at the end over a metre: some paths end on a stub of a few cm
            while (back > 0 && Dist(p[back], end) < 1) back--;
            double endH = Math.Atan2(end.Easting - p[back].Easting, end.Northing - p[back].Northing);
            s.FirstGap = Dist(p[0], p[1]);
            double off = Math.Abs(Math.IEEERemainder(endH - _h, Math.PI)) * 180 / Math.PI; // either way along the line
            s.LandHeadingDeg = off;
            int dir = Math.Cos(endH - _h) >= 0 ? 1 : -1;
            // Where the path joins the pass: the first point from which it stays within 0.3 m of the line.
            int join = p.Count - 1;
            if (!_curve)
            {
                while (join > 0 && Math.Abs(Across(p[join - 1].Easting, p[join - 1].Northing) - PassAcross(s.ToPass)) < 0.3) join--;
                s.LandRoom = Room(s.ToPass, Along(p[join].Easting, p[join].Northing), dir);
            }
            else
            {
                // The same measures against a pass of any shape: the nearest pass's line, and the way it runs where the turn ends.
                (double S, double Off) On(Vec3 q) => _lines.Nearest(s.ToPass, Across(q.Easting, q.Northing), Along(q.Easting, q.Northing));
                s.ToPass = toPass ?? PassAt(end.Easting, end.Northing);
                s.PassesOver = Math.Abs(s.ToPass - fromPass);
                var at = On(end);
                s.LandOff = Math.Abs(at.Off);
                double passH = at.Off == double.MaxValue ? _h : PassHeading(s.ToPass, at.S);
                s.LandHeadingDeg = Math.Abs(Math.IEEERemainder(endH - passH, Math.PI)) * 180 / Math.PI;
                dir = Math.Cos(endH - passH) >= 0 ? 1 : -1;
                while (join > 0 && Math.Abs(On(p[join - 1]).Off) < 0.3) join--;
                s.LandRoom = at.Off == double.MaxValue ? 0 : Room(s.ToPass, On(p[join]).S, dir);
            }

            double d0 = _rig.FromBoundary;
            if (s.MinFence < 0) s.Fails.Add($"LEAVES-FIELD by {-s.MinFence:F1} m");
            else if (s.MinFence < d0 - 0.3) s.Fails.Add($"INSIDE-TURN-LINE {s.MinFence:F1} m from the fence, {d0} wanted");
            if (_hard && s.MinImplFence < 0) s.Fails.Add($"IMPLEMENT-OVER-HARD-FENCE by {-s.MinImplFence:F1} m");
            else if (_hard && s.MinImplFence < d0 - 0.3) s.Fails.Add($"IMPLEMENT-NEAR-HARD-FENCE {s.MinImplFence:F1} m, {d0} wanted");
            if (s.MinRadius < _rig.Radius * 0.85) s.Fails.Add($"TIGHTER-THAN-RADIUS {s.MinRadius:F1} m, {_rig.Radius} set");
            if (s.LandOff > 0.3) s.Fails.Add($"LANDS-OFF-PASS {s.LandOff:F2} m");
            if (s.LandHeadingDeg > 10) s.Fails.Add($"LANDS-ACROSS {s.LandHeadingDeg:F0} deg");
            if (s.LandRoom < Landing) s.Fails.Add($"LANDS-WITHOUT-ROOM {s.LandRoom:F0} m");
            if (s.MaxGap > 5) s.Fails.Add($"GAP {s.MaxGap:F1} m");
            return s;
        }

        private static double Dist(Vec3 a, Vec3 b) => Math.Sqrt(Math.Pow(a.Easting - b.Easting, 2) + Math.Pow(a.Northing - b.Northing, 2));
        private static double Circumradius(Vec3 a, Vec3 b, Vec3 c)
        {
            double ab = Dist(a, b), bc = Dist(b, c), ca = Dist(c, a);
            double area2 = Math.Abs((b.Easting - a.Easting) * (c.Northing - a.Northing) - (c.Easting - a.Easting) * (b.Northing - a.Northing));
            return area2 < 1e-9 ? double.MaxValue : ab * bc * ca / (2 * area2);
        }
    }
}
