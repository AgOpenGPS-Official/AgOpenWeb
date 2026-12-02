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

    /// <summary>
    /// One Dubins word between two poses (angles counter-clockwise from +X), sampled every
    /// <paramref name="step"/> m; null when the word does not exist for them. Dubins 1957, in the
    /// usual normalised form; the end reached is compared with the end asked for, so a slip in a
    /// formula shows as no path, not as a wrong one.
    /// </summary>
    public static List<(double X, double Y)>? Dubins(double x0, double y0, double th0, double x1, double y1, double th1,
        double r, string word, out double turning, double step = 0.4)
    {
        turning = 0;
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
        var pts = new List<(double X, double Y)> { (x0, y0) };
        double x = x0, y = y0, th = th0;
        var segs = new[] { (word[0], t), (word[1], p), (word[2], q) };
        foreach (var (kind, amount) in segs)
        {
            double len = amount * r;
            if (kind != 'S') turning += amount;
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

        /// <summary>
        /// The one check of a turn's path. Null when it passes; otherwise which rule it breaks and
        /// by how much. The tractor's path keeps the U-turn distance from the fence; beside a hard
        /// fence the implement's ends stay inside it.
        /// </summary>
        public (string Rule, double By)? Check(List<(double X, double Y)> path)
        {
            for (int i = 0; i < path.Count; i++)
            {
                double f = FenceDistance(path[i].X, path[i].Y);
                if (f < 0) return ("leaves the field", -f);
                if (f < FromBoundary - Tol) return ("nearer the boundary than the U-turn distance", FromBoundary - f);
                // A turn is made at the edge of the field. Nothing else in the check says so, and
                // without it two ends 150 m apart are joined by a diagonal across the crop.
                if (f > FromBoundary + 3 * Radius + Width) return ("runs through the field, not along its edge", f - (FromBoundary + 3 * Radius + Width));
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
                    if (g < 0) return ("the implement would cross the hard boundary", -g);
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
    }

    /// <summary>
    /// A turn from the end of <paramref name="from"/> (pass k, travelling dir along the track) onto
    /// pass k2: onto its piece whose end on this side is nearest, then the next nearest. The turn
    /// starts set back from the end of the pass driven and comes onto the next pass set back from
    /// its end, least set back first; a path that turns more than a turn and a quarter is not a turn.
    /// </summary>
    public static Plan PlanTurn(Field f, int k, Piece from, int dir, int k2)
    {
        var plan = new Plan();
        if (!f.Table.Pieces.TryGetValue(k2, out var targets)) { plan.Miss = "no pass there"; plan.MissBy = 0; return plan; }
        double x1 = f.PassX(k), x2 = f.PassX(k2), end1 = from.End(dir), mine = from.EndRun(dir).Length;
        var order = new List<(double Sum, double B1, double B2)>();
        foreach (double b1 in Setbacks) foreach (double b2 in Setbacks) order.Add((b1 + b2, b1, b2));
        order.Sort();
        foreach (var to in targets.OrderBy(p => Math.Abs(p.End(dir) - end1)).Take(2))
        {
            double end2 = to.End(dir);
            plan.Gap = Math.Abs(end2 - end1);
            foreach (var (_, b1, b2) in order)
            {
                // Room on the next pass from where the turn comes onto it, back the way it is then driven.
                double room = (to.EndRun(dir).Length) - b2;
                if (room < Math.Min(Landing, mine)) { Note(plan, "room on the next pass", Math.Min(Landing, mine) - room); continue; }
                if (b1 > (from.To - from.From) - 5) continue;
                double y1 = end1 - dir * b1, y2 = end2 - dir * b2;
                (string Word, double Len, List<(double X, double Y)> Path)? best = null;
                foreach (var word in Words)
                {
                    var path = Dubins(x1, y1, dir * Math.PI / 2, x2, y2, -dir * Math.PI / 2, f.Radius, word, out double turning);
                    if (path == null || turning > 2.5 * Math.PI) continue;
                    plan.Tried++;
                    double len = 0;
                    for (int i = 1; i < path.Count; i++) len += Math.Sqrt(Math.Pow(path[i].X - path[i - 1].X, 2) + Math.Pow(path[i].Y - path[i - 1].Y, 2));
                    if (best is { } bb && bb.Len <= len) continue;
                    if (f.Check(path) is { } miss) { Note(plan, miss.Rule, miss.By); continue; }
                    best = (word, len, path);
                }
                if (best is { } ok)
                {
                    plan.Found = true; plan.Word = ok.Word; plan.Back1 = b1; plan.Back2 = b2; plan.Length = ok.Len; plan.Path = ok.Path;
                    return plan;
                }
            }
        }
        return plan;
    }
    private static void Note(Plan plan, string rule, double by)
    {
        if (by < plan.MissBy) { plan.MissBy = by; plan.Miss = rule; }
    }

    private sealed class S1Turn { public int FromPass = 0, ToPass = 0; public double PlanE = 0, PlanN = 0, Length = 0, MinFence = 0; public bool Left = false; public List<string> Fails = new(); }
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

                        Plan Timed(int k, Piece piece, int dir, int k2)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            var plan = PlanTurn(f, k, piece, dir, k2);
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
                                            var to = f.Table.Pieces[k2].OrderBy(p => Math.Abs(p.End(dir) - plan.Path![^1].Y)).First();
                                            reached.Add((k2, to));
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
