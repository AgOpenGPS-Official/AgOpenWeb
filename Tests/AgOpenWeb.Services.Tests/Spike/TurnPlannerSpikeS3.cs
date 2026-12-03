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
using Piece = AgOpenWeb.Services.Tests.Spike.PassTableSpikeS2.Piece;

namespace AgOpenWeb.Services.Tests.Spike;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md, S3). Not for develop. Candidates and the one check: between
/// the end of a piece of one pass and the end of a piece of another, turns are built without
/// regard to the field (Dubins curves at the operator's radius, started at a few places back from
/// each end) and each goes through the same check; the first that passes is the turn. Compared
/// with what today's planner did at the same ends (S1's walks, SPIKE_S1) and with what it says
/// can be landed on (IsPathLandable). All geometry is in track coordinates: X across the track
/// (+ right of A to B), Y along it.
/// </summary>
[TestFixture, Explicit, Category("Spike"), NonParallelizable]
public class TurnPlannerSpikeS3
{
    private const double Landing = PassTableSpikeS2.Landing, Hitch = 1.0, Tol = 0.3;
    private static readonly double[] Setbacks = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 16, 20, 24, 30, 40 };
    private static readonly string[] Words = { "LSL", "RSR", "LSR", "RSL", "RLR", "LRL" };

    private static double Mod(double a) => a - 2 * Math.PI * Math.Floor(a / (2 * Math.PI));

    /// <summary>The three amounts of a Dubins word (two arcs in radians and the middle part in radii, or radians for a
    /// middle arc); null when the word does not exist for these poses.</summary>
    public static (double T, double P, double Q)? DubinsWord(double x0, double y0, double th0, double x1, double y1, double th1, double r, string word)
    {
        double dx = x1 - x0, dy = y1 - y0, d = Math.Sqrt(dx * dx + dy * dy) / r, phi = Math.Atan2(dy, dx);
        double a = Mod(th0 - phi), b = Mod(th1 - phi), sa = Math.Sin(a), sb = Math.Sin(b), ca = Math.Cos(a), cb = Math.Cos(b), cab = Math.Cos(a - b);
        double t, p, q, tmp;
        switch (word)
        {
            case "LSL":
                p = 2 + d * d - 2 * cab + 2 * d * (sa - sb); if (p < 0) return null;
                tmp = Math.Atan2(cb - ca, d + sa - sb); t = Mod(-a + tmp); p = Math.Sqrt(p); q = Mod(b - tmp); break;
            case "RSR":
                p = 2 + d * d - 2 * cab + 2 * d * (sb - sa); if (p < 0) return null;
                tmp = Math.Atan2(ca - cb, d - sa + sb); t = Mod(a - tmp); p = Math.Sqrt(p); q = Mod(-b + tmp); break;
            case "LSR":
                p = -2 + d * d + 2 * cab + 2 * d * (sa + sb); if (p < 0) return null;
                p = Math.Sqrt(p); tmp = Math.Atan2(-ca - cb, d + sa + sb) - Math.Atan2(-2, p); t = Mod(-a + tmp); q = Mod(-Mod(b) + tmp); break;
            case "RSL":
                p = d * d - 2 + 2 * cab - 2 * d * (sa + sb); if (p < 0) return null;
                p = Math.Sqrt(p); tmp = Math.Atan2(ca + cb, d - sa - sb) - Math.Atan2(2, p); t = Mod(a - tmp); q = Mod(b - tmp); break;
            case "RLR":
                tmp = (6 - d * d + 2 * cab + 2 * d * (sa - sb)) / 8; if (Math.Abs(tmp) > 1) return null;
                p = Mod(2 * Math.PI - Math.Acos(tmp)); t = Mod(a - Math.Atan2(ca - cb, d - sa + sb) + p / 2); q = Mod(a - b - t + p); break;
            case "LRL":
                tmp = (6 - d * d + 2 * cab + 2 * d * (-sa + sb)) / 8; if (Math.Abs(tmp) > 1) return null;
                p = Mod(2 * Math.PI - Math.Acos(tmp)); t = Mod(-a - Math.Atan2(ca - cb, d + sa - sb) + p / 2); q = Mod(Mod(b) - a - t + p); break;
            default: return null;
        }
        return (t, p, q);
    }

    /// <summary>
    /// A Dubins word between two poses (angles counter-clockwise from +X), sampled every
    /// <paramref name="step"/> m. Dubins 1957, in the usual normalised form; the end reached is
    /// compared with the end asked for, so a slip in a formula shows as no path, not a wrong one.
    /// </summary>
    public static List<(double X, double Y)>? Sample(double x0, double y0, double th0, double x1, double y1, double th1,
        double r, string word, (double T, double P, double Q) w, double step = 0.4)
    {
        var pts = new List<(double X, double Y)> { (x0, y0) };
        double x = x0, y = y0, th = th0;
        var segs = new[] { (word[0], w.T), (word[1], w.P), (word[2], w.Q) };
        foreach (var (kind, amount) in segs)
        {
            double len = amount * r;
            if (len < 1e-6) continue;   // a part of no length adds no point (two points in one place read as a kink)
            int n = Math.Max(1, (int)Math.Ceiling(len / step));
            double ds = len / n;
            for (int i = 0; i < n; i++)
            {
                if (kind == 'S') { x += Math.Cos(th) * ds; y += Math.Sin(th) * ds; }
                else
                {
                    double s = kind == 'L' ? 1 : -1, cx = x - s * r * Math.Sin(th), cy = y + s * r * Math.Cos(th);
                    th += s * ds / r;
                    x = cx + s * r * Math.Sin(th); y = cy - s * r * Math.Cos(th);
                }
                pts.Add((x, y));
            }
        }
        if (Math.Abs(x - x1) > 0.05 || Math.Abs(y - y1) > 0.05 || Math.Abs(Math.IEEERemainder(th - th1, 2 * Math.PI)) > 0.01) return null;
        return pts;
    }

    public sealed class Field
    {
        public List<(double X, double Y)> Fence = new();
        public double FromBoundary, Width, Radius, Edge;
        public bool Hard;
        public PassTableSpikeS2.PassTable Table = new();
        public long DistanceCalls;
        /// <summary>Obstacles inside the field: the rig keeps the U-turn distance from each, whatever the fence.</summary>
        public List<List<(double X, double Y)>> Holes = new();
        public double HardMargin => Environment.GetEnvironmentVariable("SPIKE_HARD_MARGIN") == "0" ? 0 : FromBoundary;

        public bool Inside(double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = Fence.Count - 1; i < Fence.Count; j = i++)
                if ((Fence[i].Y > y) != (Fence[j].Y > y)
                    && x < (Fence[j].X - Fence[i].X) * (y - Fence[i].Y) / (Fence[j].Y - Fence[i].Y) + Fence[i].X)
                    inside = !inside;
            return inside;
        }
        /// <summary>Distance to the fence, negative outside the field.</summary>
        public double FenceDistance(double x, double y)
        {
            DistanceCalls++;
            double best = double.MaxValue;
            for (int i = 0; i < Fence.Count; i++)
            {
                var a = Fence[i]; var b = Fence[(i + 1) % Fence.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                double ex = a.X + t * dx - x, ey = a.Y + t * dy - y;
                best = Math.Min(best, ex * ex + ey * ey);
            }
            best = Math.Sqrt(best);
            return Inside(x, y) ? best : -best;
        }
        public double PassX(int k) => k * Width + Edge;
        private PassLines? _lines;
        /// <summary>The passes as lines; a straight track's unless the walker gives a curve's.</summary>
        public PassLines Lines { get => _lines ??= PassLines.Straight(Width, Edge); set => _lines = value; }

        /// <summary>
        /// The one check of a turn's path. Null when it passes; otherwise which rule it breaks and
        /// by how much. The tractor's path keeps the U-turn distance from the fence; beside a hard
        /// fence the implement's ends stay inside it.
        /// </summary>
        public (string Rule, double By)? Check(List<(double X, double Y)> path, double band)
        {
            for (int i = 0; i < path.Count; i++)
            {
                double f = FenceDistance(path[i].X, path[i].Y);
                if (f < 0) return ("leaves the field", -f);
                if (f < FromBoundary - Tol) return ("nearer the boundary than the U-turn distance", FromBoundary - f);
                // A turn is made at the edge of the field. Nothing else in the check says so, and
                // without it two ends 150 m apart are joined by a diagonal across the crop.
                if (f > FromBoundary + band) return ("runs through the field, not along its edge", f - (FromBoundary + band));
                if (!Hard) continue;
                int j = i + 1 < path.Count ? i + 1 : i - 1;
                double hx = path[j].X - path[i].X, hy = path[j].Y - path[i].Y, hl = Math.Sqrt(hx * hx + hy * hy);
                if (hl < 1e-9) continue;
                if (j < i) { hx = -hx; hy = -hy; }
                hx /= hl; hy /= hl;
                double bx = path[i].X - hx * Hitch, by = path[i].Y - hy * Hitch;
                foreach (int side in new[] { -1, 1 })
                {
                    double g = FenceDistance(bx + side * hy * Width / 2, by - side * hx * Width / 2);
                    // Today's planner keeps the implement the U-turn distance from a hard fence in a turn
                    // (none of its 24,000 hard-fence turns comes nearer). SPIKE_HARD_MARGIN=0 asks only that it stays inside.
                    if (g < HardMargin - Tol) return (HardMargin > 0 ? "the implement would come nearer the hard boundary than the U-turn distance" : "the implement would cross the hard boundary", HardMargin - g);
                }
            }
            return null;
        }
    }

    public sealed class Plan
    {
        public bool Found;
        public string Word = "";
        public double Back1, Back2, Length, Gap;    // set back from each end; the path's length; along the track between the two ends
        public int Tried;
        public string Miss = "";                    // when none passes: the rule the nearest miss breaks
        public double MissBy = double.MaxValue;
        public List<(double X, double Y)>? Path;
        public Piece? To;
        public double StartS, EndS;                 // the search's: where along the pass driven the turn starts, and along the next pass it ends
        public int K2;
    }

    /// <summary>
    /// A turn from the end of <paramref name="from"/> (pass k, travelling dir along the track) onto
    /// pass k2: onto its piece whose end on this side is nearest, or the next nearest. Every
    /// candidate (a Dubins word, started set back from the end of the pass driven and coming onto
    /// the next pass set back from its end) has a cost, its length plus half of what it is set
    /// back; they go through the check cheapest first, and the first that passes is the turn. A
    /// path that turns more than a turn and a quarter is not a candidate.
    /// </summary>
    public static Plan PlanTurn(Field f, int k, Piece from, int dir, int k2, double maxBack1 = double.MaxValue)
    {
        var plan = new Plan();
        if (!f.Table.Pieces.TryGetValue(k2, out var targets)) { plan.Miss = "no pass there"; plan.MissBy = 0; return plan; }
        double x1 = f.PassX(k), x2 = f.PassX(k2), end1 = from.End(dir), mine = from.EndRun(dir).Length;
        var cands = new List<(double Cost, double B1, double B2, string Word, Piece To, (double T, double P, double Q) W)>();
        foreach (var to in targets.OrderBy(p => Math.Abs(p.End(dir) - end1)).Take(2))
        {
            double end2 = to.End(dir);
            foreach (double b1 in Setbacks)
            {
                if (b1 > (from.To - from.From) - 5) continue;
                if (b1 > maxBack1) { Note(plan, "the turn would start behind the tractor", b1 - maxBack1); continue; }
                foreach (double b2 in Setbacks)
                {
                    // Room on the next pass from where the turn comes onto it, back the way it is then driven.
                    double room = to.EndRun(dir).Length - b2;
                    if (room < Math.Min(Landing, mine)) { Note(plan, "room on the next pass", Math.Min(Landing, mine) - room); continue; }
                    foreach (var word in Words)
                    {
                        if (DubinsWord(x1, end1 - dir * b1, dir * Math.PI / 2, x2, end2 - dir * b2, -dir * Math.PI / 2, f.Radius, word) is not { } w) continue;
                        double turning = (word[0] != 'S' ? w.T : 0) + (word[1] != 'S' ? w.P : 0) + (word[2] != 'S' ? w.Q : 0);
                        if (turning > 2.5 * Math.PI) continue;
                        cands.Add(((w.T + w.P + w.Q) * f.Radius + 0.5 * (b1 + b2), b1, b2, word, to, w));
                    }
                }
            }
        }
        cands.Sort((p, q) => p.Cost.CompareTo(q.Cost));
        foreach (var cd in cands)
        {
            double end2 = cd.To.End(dir);
            var path = Sample(x1, end1 - dir * cd.B1, dir * Math.PI / 2, x2, end2 - dir * cd.B2, -dir * Math.PI / 2, f.Radius, cd.Word, cd.W);
            if (path == null) continue;
            plan.Tried++;
            // How far from the turn line a turn reaches: passes two radii or more apart, a half circle's
            // diameter; nearer, the tractor has to swing out first, half as much again. A quarter radius of slack.
            double band = (Math.Abs(x2 - x1) >= 2 * f.Radius ? 2.25 : 3.25) * f.Radius + 2;
            if (f.Check(path, band) is { } miss) { Note(plan, miss.Rule, miss.By); continue; }
            plan.Found = true; plan.Word = cd.Word; plan.Back1 = cd.B1; plan.Back2 = cd.B2; plan.Path = path; plan.To = cd.To;
            plan.Length = cd.Cost - 0.5 * (cd.B1 + cd.B2); plan.Gap = Math.Abs(end2 - end1);
            return plan;
        }
        return plan;
    }
    public sealed class Driven { public double MinFence = double.MaxValue, MaxOff, EndOff, EndHeadingDeg; public bool Completed; public int MaxOffAt, MaxOffStep, Points; }

    /// <summary>
    /// The turn driven: a bicycle model at 9 km/h steered by the app's own turn follower
    /// (YouTurnGuidanceService), from 4 m before the turn on the pass driven to the follower's
    /// "turn complete" on the next pass. The follower takes eastings and northings; track
    /// coordinates are those turned, so X and Y go in as they are, headings clockwise from +Y.
    /// </summary>
    public static Driven Drive(Field f, Plan plan, int k2, int dir, ConfigurationStore c, YouTurnGuidanceService follower)
    {
        var path = new List<Vec3>();
        var pts = new List<(double X, double Y)>();
        var first = plan.Path![0]; var last = plan.Path[^1];
        for (double s = 4; s > 0.2; s -= 0.4) pts.Add((first.X, first.Y - dir * s));
        pts.AddRange(plan.Path);
        for (double s = 0.4; s <= 12; s += 0.4) pts.Add((last.X, last.Y - dir * s));
        for (int i = 0; i < pts.Count; i++)
        {
            int j = i + 1 < pts.Count ? i + 1 : i;
            int i0 = j == i ? i - 1 : i;
            path.Add(new Vec3(pts[i].X, pts[i].Y, Math.Atan2(pts[j].X - pts[i0].X, pts[j].Y - pts[i0].Y)));
        }
        var d = new Driven();
        double x = pts[0].X, y = pts[0].Y, h = dir > 0 ? 0 : Math.PI, step = 9 / 3.6 * 0.1, xte = 0;
        double wheelbase = c.Vehicle.Wheelbase;
        int nearest = 0;
        for (int i = 0; i < 4000; i++)
        {
            var o = follower.CalculateGuidance(new Models.YouTurn.YouTurnGuidanceInput
            {
                TurnPath = path, PivotPosition = new Vec3(x, y, h),
                SteerPosition = new Vec3(x + Math.Sin(h) * wheelbase, y + Math.Cos(h) * wheelbase, h),
                Wheelbase = wheelbase, MaxSteerAngle = c.Vehicle.MaxSteerAngle, UseStanley = c.Guidance.IsStanley,
                StanleyHeadingErrorGain = c.Guidance.StanleyHeadingErrorGain, StanleyDistanceErrorGain = c.Guidance.StanleyDistanceErrorGain,
                GoalPointDistance = AgOpenWeb.Services.Pipeline.GoalLookAheadDistance.For(c, 9, xte),
                UTurnCompensation = c.Guidance.UTurnCompensation, FixHeading = h, AvgSpeed = 9, IsReverse = false, UTurnStyle = c.Guidance.UTurnStyle,
            });
            if (o.IsTurnComplete) { d.Completed = true; break; }
            xte = o.DistanceFromCurrentLine;
            h += step / wheelbase * Math.Tan(o.SteerAngle * Math.PI / 180);
            x += Math.Sin(h) * step; y += Math.Cos(h) * step;
            d.MinFence = Math.Min(d.MinFence, f.FenceDistance(x, y));
            double off = double.MaxValue;
            for (int q = Math.Max(0, nearest - 5); q < Math.Min(pts.Count, nearest + 40); q++)
            {
                double e = Math.Sqrt(Math.Pow(pts[q].X - x, 2) + Math.Pow(pts[q].Y - y, 2));
                if (e < off) { off = e; nearest = q; }
            }
            if (nearest < pts.Count - 2 && off > d.MaxOff) { d.MaxOff = off; d.MaxOffAt = nearest; d.MaxOffStep = i; d.Points = pts.Count; }
        }
        d.EndOff = Math.Abs(x - f.PassX(k2));
        d.EndHeadingDeg = Math.Abs(Math.IEEERemainder(h - (dir > 0 ? Math.PI : 0), 2 * Math.PI)) * 180 / Math.PI;
        return d;
    }

    private static void Note(Plan plan, string rule, double by)
    {
        if (by < plan.MissBy) { plan.MissBy = by; plan.Miss = rule; }
    }

    private sealed class S1Turn { public int FromPass = 0, ToPass = 0; public double PlanE = 0, PlanN = 0, Length = 0, MinFence = 0; public bool Left = false; public List<string> Fails = new(); public string? Path = null; }
    private sealed class S1Walk { public string Id = ""; public List<S1Turn> Turns = new(); }

    [Test]
    public void Plan_turns_with_candidates_and_one_check()
    {
        string outPath = Environment.GetEnvironmentVariable("SPIKE_OUT") ?? Path.Combine(Path.GetTempPath(), "turn-spike-s3.jsonl");
        var shard = (Environment.GetEnvironmentVariable("SPIKE_SHARD") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        string? only = Environment.GetEnvironmentVariable("SPIKE_ONLY");
        var json = new JsonSerializerOptions { IncludeFields = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        // S1's turns by case (field|track|rig|fence), whatever the mode and side.
        var s1 = new Dictionary<string, List<(string Walk, S1Turn Turn)>>();
        if (Environment.GetEnvironmentVariable("SPIKE_S1") is { } s1Path)
            foreach (var line in File.ReadLines(s1Path))
            {
                var walk = JsonSerializer.Deserialize<S1Walk>(line, json)!;
                string key = string.Join('|', walk.Id.Split('|').Take(4));
                if (!s1.TryGetValue(key, out var list)) s1[key] = list = new();
                foreach (var t in walk.Turns) list.Add((walk.Id, t));
            }
        using var w = new StreamWriter(outPath, append: false);
        var totals = new SortedDictionary<string, int>();
        void Count(string key, int n = 1) => totals[key] = totals.GetValueOrDefault(key) + n;
        double foundMs = 0, refusedMs = 0; int nFound = 0, nRefused = 0;
        int caseNo = -1;

        foreach (var field in TurnSpikeS1.LoadFields())
            foreach (var (trackName, trackPts) in field.Tracks.Where(t => t.Points.Count == 2))
                foreach (var rig in TurnSpikeS1.Rigs)
                    foreach (bool hard in new[] { false, true })
                    {
                        string id = $"{field.Name}|{trackName}|{rig.Name}|{(hard ? "hard" : "soft")}";
                        caseNo++;
                        if (caseNo % shard[1] != shard[0]) continue;
                        if (only != null && !id.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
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
                        c.Vehicle.ThreePointHitchLength = c.Vehicle.FrontHitchLength = Hitch;
                        c.Tool.Width = rig.Width; c.NumSections = 1; c.Tool.SetSectionWidth(0, (int)(rig.Width * 100));
                        c.Tool.Overlap = 0; c.Tool.IsToolFrontFixed = false; c.Tool.IsToolRearFixed = true;
                        c.Tool.IsToolTrailing = false; c.Tool.IsToolTBT = false;
                        c.Guidance.UTurnRadius = rig.Radius; c.Guidance.UTurnDistanceFromBoundary = rig.FromBoundary;
                        var offset = new PolygonOffsetService();
                        var inward = offset.CreateInwardOffset(fence, rig.FromBoundary);
                        if (inward is not { Count: > 2 }) continue;
                        var turnLine = offset.CalculatePointHeadings(inward);
                        var boundary = new Boundary
                        {
                            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = hard },
                        };
                        var track = TrackModel.FromABLine("AB", new Vec3(a.Easting, a.Northing, h), new Vec3(b.Easting, b.Northing, h));
                        var reach = PassEnds.RigSides(c, onToolLine: true);
                        var f = new Field
                        {
                            Fence = fence.Select(p => T(p.Easting, p.Northing)).ToList(),
                            FromBoundary = rig.FromBoundary, Width = rig.Width, Radius = rig.Radius, Hard = hard,
                            Edge = PassGeometry.EdgeOffset(track, rig.Width),
                        };
                        f.Table = PassTableSpikeS2.Build(f.Fence, turnLine.Select(p => T(p.Easting, p.Northing)).ToList(),
                            rig.Width, f.Edge, hard, Math.Max(reach.Left, reach.Right), Math.Max(reach.Left, reach.Right));

                        var memo = new Dictionary<(int, Piece, int, int), Plan>();
                        var follower = new YouTurnGuidanceService();
                        c.Vehicle.MaxSteerAngle = 40;
                        Plan Timed(int k, Piece piece, int dir, int k2)
                        {
                            if (memo.TryGetValue((k, piece, dir, k2), out var known)) return known;
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            var plan = memo[(k, piece, dir, k2)] = PlanTurn(f, k, piece, dir, k2);
                            if (plan.Found) { foundMs += sw.Elapsed.TotalMilliseconds; nFound++; } else { refusedMs += sw.Elapsed.TotalMilliseconds; nRefused++; }
                            return plan;
                        }
                        string PathText(Plan p) => p.Path == null ? "" : string.Join(" ", p.Path.Select(q => { var (e, n) = At(q.X, q.Y); return FormattableString.Invariant($"{e:F2},{n:F2}"); }));

                        // ── A. the ends where today's planner made a turn (S1) ──────────────────────
                        var seen = new HashSet<(int, int, int, int)>();
                        foreach (var (walk, t) in s1.GetValueOrDefault(id) ?? new())
                        {
                            if (!f.Table.Pieces.TryGetValue(t.FromPass, out var pieces)) { Count("A: today's turn starts on a pass the table does not have"); continue; }
                            var (_, y) = T(t.PlanE, t.PlanN);
                            int toward = Math.Sign(t.ToPass - t.FromPass);
                            if (toward == 0) continue;
                            int dir = t.Left ? -toward : toward;
                            var piece = pieces.OrderBy(p => Math.Abs(p.End(dir) - y)).First();
                            bool bad = t.Fails.Any(x => x.StartsWith("LEAVES") || x.StartsWith("INSIDE"));
                            var key = (t.FromPass, t.ToPass, dir, (int)Math.Round(piece.End(dir)));
                            bool first = seen.Add(key);
                            var plan = Timed(t.FromPass, piece, dir, t.ToPass);
                            string kind = (bad ? "A: today's turn breaks the fence rules" : "A: today's turn is clean")
                                + (plan.Found ? ", a candidate passes" : ", no candidate passes");
                            Count(kind + " (turns)");
                            if (!first) continue;
                            Count(kind + " (ends)");
                            // No candidate of ours: today's own path as a candidate, through the same check
                            // (the plan keeps today's shapes, the wide turn along the edge among them).
                            if (!plan.Found && t.Path is { Length: > 0 } text)
                            {
                                var today = text.Split(' ').Select(q => { var xy = q.Split(','); return T(double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture)); }).ToList();
                                // Today's paths are 0.5 m apart with a lead point 4 m before some: take them at 0.4 m for the check.
                                var fine = new List<(double X, double Y)>();
                                for (int i = 0; i + 1 < today.Count; i++)
                                {
                                    double seg = Math.Sqrt(Math.Pow(today[i + 1].X - today[i].X, 2) + Math.Pow(today[i + 1].Y - today[i].Y, 2));
                                    int n = Math.Max(1, (int)Math.Ceiling(seg / 0.4));
                                    for (int q = 0; q < n; q++) fine.Add((today[i].X + (today[i + 1].X - today[i].X) * q / n, today[i].Y + (today[i + 1].Y - today[i].Y) * q / n));
                                }
                                fine.Add(today[^1]);
                                double band = (Math.Abs(t.ToPass - t.FromPass) * rig.Width >= 2 * rig.Radius ? 2.25 : 3.25) * rig.Radius + 2;
                                var miss = f.Check(fine, band);
                                var missNoBand = f.Check(fine, 1e9);
                                string verdict = miss == null ? "passes the check" : missNoBand == null ? "passes but for the edge rule" : "fails the check: " + missNoBand.Value.Rule;
                                Count((bad ? "E: today's faulty turn as a candidate " : "E: today's clean turn as a candidate ") + verdict);
                                w.WriteLine(JsonSerializer.Serialize(new { Kind = "E", Case = id, Walk = walk, t.FromPass, t.ToPass, Bad = bad, Verdict = verdict, By = (miss ?? missNoBand)?.By ?? 0, t.Length, OurMiss = plan.Miss }, json));
                            }
                            Driven? drv = null;
                            if (plan.Found)
                            {
                                drv = Drive(f, plan, t.ToPass, dir, c, follower);
                                Count("D: candidates driven");
                                if (!drv.Completed) Count("D: the follower never said the turn was complete");
                                if (drv.MinFence < 0) Count("D: driven out of the field");
                                else if (drv.MinFence < rig.FromBoundary - 1) Count("D: driven over 1 m inside the U-turn distance");
                                if (drv.MaxOff > 2) Count("D: driven over 2 m off the path");
                                if (drv.EndOff > 0.5) Count("D: over 0.5 m off the next pass when the turn completes");
                                if (drv.EndHeadingDeg > 10) Count("D: over 10 degrees off the next pass when the turn completes");
                                w.WriteLine(JsonSerializer.Serialize(new { Kind = "D", Case = id, t.FromPass, t.ToPass, plan.Word, plan.Back1, plan.Back2, plan.Length, TodayLength = t.Length, drv.MinFence, drv.MaxOff, drv.MaxOffAt, drv.MaxOffStep, drv.Points, drv.EndOff, drv.EndHeadingDeg, drv.Completed }, json));
                            }
                            if (bad || !plan.Found)
                                w.WriteLine(JsonSerializer.Serialize(new
                                {
                                    Kind = kind, Case = id, Walk = walk, t.FromPass, t.ToPass, Dir = dir, Step = Math.Abs(t.ToPass - t.FromPass),
                                    TodayLength = t.Length, TodayMinFence = t.MinFence, t.Fails,
                                    plan.Found, plan.Word, plan.Back1, plan.Back2, plan.Length, plan.Gap, plan.Miss, plan.MissBy, plan.Tried, Path = PathText(plan),
                                }, json));
                        }

                        // ── B. every end of every piece, onto the passes one and two over ──────────
                        var pathing = new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, c);
                        var reached = new HashSet<(int, Piece)>();
                        int longPieces = 0;
                        foreach (var (k, pieces) in f.Table.Pieces)
                            foreach (var piece in pieces)
                            {
                                if (piece.Runs.Sum(r => r.Length) < 30) continue;
                                longPieces++;
                                foreach (int dir in new[] { 1, -1 })
                                    foreach (int step in new[] { -2, -1, 1, 2 })
                                    {
                                        int k2 = k + step;
                                        var (pe, pn) = At(f.PassX(k), piece.End(dir) - dir * 10);
                                        var pos = new Position { Easting = pe, Northing = pn, Heading = (dir > 0 ? h : h + Math.PI) * 180 / Math.PI };
                                        bool app = pathing.IsPathLandable(track, h, k2, boundary, turnLine, pos, dir > 0, 10, k);
                                        var plan = Timed(k, piece, dir, k2);
                                        if (plan.Found)
                                        {
                                            reached.Add((k2, plan.To!));
                                        }
                                        string kind = "B: " + (app ? "today says it can be landed on" : "today says it cannot be landed on")
                                            + (plan.Found ? ", a candidate passes" : ", no candidate passes");
                                        Count(kind); Count((Math.Abs(step) == 1 ? "B1: " : "B2: ") + kind[3..]);
                                        if (!plan.Found) Count("B refused because: " + plan.Miss);
                                        if (plan.Found) { Count("B word " + plan.Word); Count("B set back " + (plan.Back1 + plan.Back2 <= 2 * rig.Radius + 2 ? "up to the radius each" : plan.Back1 + plan.Back2 <= 40 ? "up to 40 m in all" : "over 40 m in all")); }
                                        if (app != plan.Found)
                                            w.WriteLine(JsonSerializer.Serialize(new
                                            {
                                                Kind = kind, Case = id, FromPass = k, ToPass = k2, Dir = dir, Step = Math.Abs(step), At = piece.End(dir),
                                                plan.Found, plan.Word, plan.Back1, plan.Back2, plan.Length, plan.Gap, plan.Miss, plan.MissBy, plan.Tried,
                                            }, json));
                                    }
                            }
                        int unreached = f.Table.Pieces.Sum(kv => kv.Value.Count(p => p.Runs.Sum(r => r.Length) >= 30 && !reached.Contains((kv.Key, p))));
                        Count("B: pieces of 30 m or more", longPieces);
                        Count("B: pieces of 30 m or more that no turn from one or two passes away reaches", unreached);

                        // ── C. a whole field, looking 1, 2 or 3 turns ahead ───────────────────────
                        // From the outermost long piece inward. A turn may go onto a piece not yet worked
                        // up to three passes over, either side. "next" is today's order: the next pass or stop.
                        // Looking N turns ahead, the first turn of the longest run of turns found is taken;
                        // among equals the nearest pass on the side being worked.
                        List<(int K, Piece P, int Dir)> Options((int K, Piece P, int Dir) at, int side, HashSet<(int, Piece)> done, bool nextOnly)
                        {
                            var list = new List<(int, Piece, int)>();
                            foreach (int sgn in nextOnly ? new[] { side } : new[] { side, -side })
                                for (int j = 1; j <= (nextOnly ? 1 : 3); j++)
                                {
                                    var plan = Timed(at.K, at.P, at.Dir, at.K + sgn * j);
                                    if (plan.Found && !done.Contains((at.K + sgn * j, plan.To!))) list.Add((at.K + sgn * j, plan.To!, -at.Dir));
                                }
                            return list;
                        }
                        int Depth((int K, Piece P, int Dir) at, int side, HashSet<(int, Piece)> done, int n)
                        {
                            if (n == 0) return 0;
                            int best = 0;
                            foreach (var o in Options(at, side, done, false))
                            {
                                done.Add((o.K, o.P));
                                best = Math.Max(best, 1 + Depth(o, side, done, n - 1));
                                done.Remove((o.K, o.P));
                                if (best == n) break;
                            }
                            return best;
                        }
                        var ks = f.Table.Pieces.Where(kv => kv.Value.Any(p => p.To - p.From >= 30)).Select(kv => kv.Key).OrderBy(x => x).ToList();
                        if (ks.Count > 2)
                            foreach (int side in new[] { 1, -1 })
                                foreach (int look in new[] { 0, 1, 2, 3 })
                                {
                                    int k0 = side > 0 ? ks[0] : ks[^1];
                                    var start = (K: k0, P: f.Table.Pieces[k0].OrderByDescending(p => p.To - p.From).First(), Dir: 1);
                                    var done = new HashSet<(int, Piece)> { (start.K, start.P) };
                                    var at = start;
                                    for (int n = 0; n < 5000; n++)
                                    {
                                        var opts = Options(at, side, done, look == 0);
                                        if (opts.Count == 0) break;
                                        var pick = opts[0];
                                        if (look > 1)
                                        {
                                            int bestDepth = -1;
                                            foreach (var o in opts)
                                            {
                                                done.Add((o.K, o.P));
                                                int dep = Depth(o, side, done, look - 1);
                                                done.Remove((o.K, o.P));
                                                if (dep > bestDepth) { bestDepth = dep; pick = o; }
                                                if (dep == look - 1) break;
                                            }
                                        }
                                        done.Add((pick.K, pick.P));
                                        at = pick;
                                    }
                                    int workedLong = done.Count(x => x.Item2.To - x.Item2.From >= 30);
                                    string name = look == 0 ? "next pass only" : $"look {look}";
                                    Count($"C {name}: long pieces worked", workedLong);
                                    if (look == 0) Count("C: long pieces in the fields walked", longPiecesAll());
                                    // Where it stopped and why: what is left, how far away, and what each turn within reach was refused for.
                                    var left = f.Table.Pieces.SelectMany(kv => kv.Value.Where(p => p.To - p.From >= 30 && !done.Contains((kv.Key, p))).Select(p => (K: kv.Key, P: p))).ToList();
                                    int behind = left.Count(x => (x.K - at.K) * side < 0), ahead = left.Count(x => (x.K - at.K) * side > 0), same = left.Count - behind - ahead;
                                    int nearestLeft = left.Count > 0 ? left.Min(x => Math.Abs(x.K - at.K)) : 0;
                                    var why = new List<string>();
                                    for (int j = 1; j <= 3; j++)
                                        foreach (int sgn in new[] { side, -side })
                                        {
                                            var plan = Timed(at.K, at.P, at.Dir, at.K + sgn * j);
                                            bool unworkedThere = left.Any(x => x.K == at.K + sgn * j);
                                            why.Add($"{sgn * j:+0;-0}:" + (plan.Found ? "worked already" : unworkedThere ? plan.Miss : "nothing left there"));
                                        }
                                    w.WriteLine(JsonSerializer.Serialize(new { Kind = "C", Case = id, Side = side, Look = look, Worked = workedLong, Of = longPiecesAll(),
                                        StopPass = at.K, StopDir = at.Dir, StopAt = at.P.End(at.Dir), Left = left.Count, Behind = behind, Ahead = ahead, Same = same, NearestLeft = nearestLeft, Why = why,
                                        LeftPasses = left.Select(x => x.K).Distinct().OrderBy(x => x).Take(60).ToList() }, json));
                                }
                        int longPiecesAll() => f.Table.Pieces.Sum(kv => kv.Value.Count(p => p.To - p.From >= 30));
                        TestContext.Progress.WriteLine($"{id}: {longPieces} pieces, {unreached} unreached");
                    }

        foreach (var (k, v) in totals) TestContext.Progress.WriteLine($"{v,8}  {k}");
        w.WriteLine(JsonSerializer.Serialize(new
        {
            totals, nFound, nRefused,
            foundMsEach = nFound > 0 ? foundMs / nFound : 0, refusedMsEach = nRefused > 0 ? refusedMs / nRefused : 0,
        }));
        TestContext.Progress.WriteLine($"planning: {nFound} found at {foundMs / Math.Max(1, nFound):F2} ms each, {nRefused} refused at {refusedMs / Math.Max(1, nRefused):F2} ms each");
    }
}
