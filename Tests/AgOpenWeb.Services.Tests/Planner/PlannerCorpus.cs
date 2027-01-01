// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A field of the corpus, in its own metres: fence, obstacles (those not drive-through) and tracks.</summary>
public sealed record CorpusField(
    string Name,
    IReadOnlyList<Vec2> Fence,
    IReadOnlyList<IReadOnlyList<Vec2>> Obstacles,
    IReadOnlyList<(string Name, IReadOnlyList<Vec3> Points)> Tracks);

/// <summary>A rig of the corpus: the tool and the operator's U-turn settings that go with it.</summary>
public sealed record CorpusRig(string Name, ToolGeometry Tool, double Radius, double FromBoundary)
{
    public double Width => Tool.Width;
}

/// <summary>One thing to plan: a field, one of its tracks, a rig, the fence hard or soft, a mode.</summary>
public sealed record CorpusCase(CorpusField Field, int Track, CorpusRig Rig, bool Hard, TurnMode Mode, string ModeName)
{
    public string Id => $"{Field.Name}|{Field.Tracks[Track].Name}|{Rig.Name}|{(Hard ? "hard" : "soft")}|{ModeName}";
    public PlannerInputs Inputs => PlannerCorpus.Inputs(Field, Track, Rig, Hard);
}

/// <summary>What AgOpenGPS itself did on a field of the corpus, driven by hand in its simulator
/// (4 Dec 2026, read from screenshots): the least the planner must do there.</summary>
public sealed record AgOpenGpsDrive(string Field, string Track, string Rig, string Mode, string What);

/// <summary>
/// The fields every step of Plans/UTURN_PLANNER_BUILD_PLAN.md is tested on (step 1.1). Three sets:
/// <list type="bullet">
/// <item>the five farm fields the job harness drives (its J, C, P, T and U jobs), with their
/// obstacles. The spike of December 2026 walked them without: it read the fences only, and so
/// never saw a pass meet an obstacle on them;</item>
/// <item>fields nobody drew: slanted ends, an acute tip, a bay in an end, a neck, a bay in a side,
/// a blob, each turned to a random heading with an AB line and two curves through it. The same
/// numbers as the spike's (36 from seed 7), so its report's G fields are these;</item>
/// <item>the same kinds with one or two obstacles inside (18 from seed 11: the report's I fields);</item>
/// <item>fields from issues (<c>TestData/PlannerCorpus/issue-fields.json</c>, named <c>#&lt;issue&gt; ...</c>): the field of
/// a bug's report dump, kept so that every walk goes on driving it after the fix. Last in the list, so a field added
/// there leaves the other cases where they are and the samples of the corpus as they were.</item>
/// </list>
/// Everything is made the same on every run and every machine.
/// </summary>
public static class PlannerCorpus
{
    public const double MaxTurnLength = TurnSettings.DefaultMaxTurnLength;

    /// <summary>The spike's four rigs: a tool mounted a metre behind the axle, none to one side.</summary>
    public static readonly IReadOnlyList<CorpusRig> Rigs = new[]
    {
        Rig("3m-r6", 3, 6, 2.8),        // passes nearer than twice the radius: a looping turn
        Rig("6m-r6", 6, 6, 2),
        Rig("12m-r8", 12, 8, 3),
        Rig("21m-r8", 21, 8, 10.5),     // wider than twice the radius
    };

    /// <summary>A big sprayer, for the corpus walks only (the planner's fixed values on a real rig: its long turns,
    /// the landing room, the search budget): not in <see cref="Cases"/>, which the unit tests go through.</summary>
    public static readonly IReadOnlyList<CorpusRig> BigRigs = new[]
    {
        Rig("36m-r10", 36, 10, 18),
    };

    public static readonly IReadOnlyList<(string Name, TurnMode Mode)> Modes = new[]
    {
        ("normal", new TurnMode(TurnOrder.Normal)),
        ("skip1", new TurnMode(TurnOrder.Normal, 1)),
        ("alt1", new TurnMode(TurnOrder.Alternate, 1)),
        ("snake", new TurnMode(TurnOrder.Snake)),
    };

    public static readonly IReadOnlyList<AgOpenGpsDrive> AgOpenGpsDrives = new[]
    {
        new AgOpenGpsDrive("Baetas", "1 Principal AB 8 deg", "3m-r6", "normal",
            "Turning left: 29 of the 31 passes on that side worked; no turn at 28L, the tractor drives out."),
        new AgOpenGpsDrive("I01 blob", "AB 40 deg", "3m-r6", "normal",
            "2 passes: a turn refused beside an obstacle, then none at that pass's end; the tractor drives out."),
        new AgOpenGpsDrive("G04 sidebay", "AB 108 deg", "21m-r8", "normal",
            "The first turn near the bay lands on a pass that leaves the field after a few metres; the tractor crosses the bay outside the fence."),
    };

    private static CorpusRig Rig(string name, double width, double radius, double fromBoundary) =>
        new(name, new ToolGeometry(ToolMount.RearFixed, width, 0, -1.0, 0, 0, 0), radius, fromBoundary);

    private static readonly Lazy<IReadOnlyList<CorpusField>> _farm = new(LoadFarm);
    private static readonly Lazy<IReadOnlyList<CorpusField>> _generated = new(() => Generate(36, 7, obstacles: false));
    private static readonly Lazy<IReadOnlyList<CorpusField>> _withObstacles = new(() => Generate(18, 11, obstacles: true));
    private static readonly Lazy<IReadOnlyList<CorpusField>> _fromIssues = new(LoadFromIssues);

    public static IReadOnlyList<CorpusField> Farm => _farm.Value;
    public static IReadOnlyList<CorpusField> Generated => _generated.Value;
    public static IReadOnlyList<CorpusField> GeneratedWithObstacles => _withObstacles.Value;
    public static IReadOnlyList<CorpusField> FromIssues => _fromIssues.Value;
    public static IEnumerable<CorpusField> Fields => Farm.Concat(Generated).Concat(GeneratedWithObstacles).Concat(FromIssues);

    public static CorpusField Field(string name) => Fields.First(f => f.Name == name);

    /// <summary>Every field, each of its tracks, every rig, the fence soft and hard, every mode.</summary>
    public static IEnumerable<CorpusCase> Cases() =>
        from field in Fields
        from track in Enumerable.Range(0, field.Tracks.Count)
        from rig in Rigs
        from hard in new[] { false, true }
        from mode in Modes
        select new CorpusCase(field, track, rig, hard, mode.Mode, mode.Name);

    /// <summary><see cref="Cases"/> and the same with <see cref="BigRigs"/>.</summary>
    public static IEnumerable<CorpusCase> AllCases() => Cases().Concat(
        from field in Fields
        from track in Enumerable.Range(0, field.Tracks.Count)
        from rig in BigRigs
        from hard in new[] { false, true }
        from mode in Modes
        select new CorpusCase(field, track, rig, hard, mode.Mode, mode.Name));

    public static PlannerInputs Inputs(CorpusField field, int track, CorpusRig rig, bool hard) => new(
        new PlannerField(field.Fence, hard, field.Obstacles),
        new PlannerTrack(field.Tracks[track].Points),
        new PlannerRig(rig.Tool, PassSpacing: rig.Width),
        new TurnSettings(rig.Radius, rig.FromBoundary, MaxTurnLength, LandingRoom));

    /// <summary>The landing room of every case: 20 m, or WALK_ROOM for a corpus walk that measures another.</summary>
    public static readonly double LandingRoom =
        double.TryParse(Environment.GetEnvironmentVariable("WALK_ROOM"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double room)
            ? room : TurnSettings.DefaultLandingRoom;

    // ── The farm fields ─────────────────────────────────────────────────────────────────────────

    private static string RepoFile(params string[] path)
    {
        string dir = TestContext.CurrentContext.TestDirectory;
        while (!File.Exists(Path.Combine(dir, "AgOpenWeb.sln"))) dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("AgOpenWeb.sln not found above the tests");
        return Path.Combine(new[] { dir }.Concat(path).ToArray());
    }

    private static IReadOnlyList<CorpusField> LoadFarm()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("Tests", "AgOpenWeb.FieldJobScenarios.Tests", "TestData", "fields.json")));
        var list = new List<CorpusField>();
        foreach (var f in doc.RootElement.GetProperty("fields").EnumerateArray())
        {
            var o = f.GetProperty("origin");
            var plane = new LocalPlane(new Wgs84(o[0].GetDouble(), o[1].GetDouble()), new SharedFieldProperties());
            GeoCoord At(JsonElement p) => plane.ConvertWgs84ToGeoCoord(new Wgs84(p[0].GetDouble(), p[1].GetDouble()));
            List<Vec2> Ring(JsonElement e) => e.EnumerateArray().Select(At).Select(g => new Vec2(g.Easting, g.Northing)).ToList();
            list.Add(new CorpusField(
                f.GetProperty("name").GetString() ?? "",
                Ring(f.GetProperty("outer")),
                f.GetProperty("inner").EnumerateArray().Where(i => !i.GetProperty("driveThrough").GetBoolean())
                    .Select(i => (IReadOnlyList<Vec2>)Ring(i.GetProperty("ring"))).ToList(),
                f.GetProperty("tracks").EnumerateArray().Select(t => (t.GetProperty("name").GetString() ?? "",
                    (IReadOnlyList<Vec3>)t.GetProperty("points").EnumerateArray().Select(At).Select(g => new Vec3(g.Easting, g.Northing, 0)).ToList())).ToList()));
        }
        return list;
    }

    // ── Fields from issues ──────────────────────────────────────────────────────────────────────

    /// <summary>Already in field metres (easting, northing), as the bug report's field file had them.</summary>
    private static IReadOnlyList<CorpusField> LoadFromIssues()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("Tests", "AgOpenWeb.Services.Tests", "TestData", "PlannerCorpus", "issue-fields.json")));
        static Vec2 At(JsonElement p) => new(p[0].GetDouble(), p[1].GetDouble());
        return doc.RootElement.GetProperty("fields").EnumerateArray().Select(f => new CorpusField(
            f.GetProperty("name").GetString() ?? "",
            f.GetProperty("fence").EnumerateArray().Select(At).ToList(),
            f.GetProperty("obstacles").EnumerateArray().Select(o => (IReadOnlyList<Vec2>)o.EnumerateArray().Select(At).ToList()).ToList(),
            f.GetProperty("tracks").EnumerateArray().Select(t => (t.GetProperty("name").GetString() ?? "",
                (IReadOnlyList<Vec3>)t.GetProperty("points").EnumerateArray().Select(p => new Vec3(p[0].GetDouble(), p[1].GetDouble(), 0)).ToList())).ToList()))
            .ToList();
    }

    // ── Fields nobody drew ──────────────────────────────────────────────────────────────────────

    private static readonly string[] Kinds = { "slant", "tip", "endbay", "neck", "sidebay", "blob" };

    /// <summary>The spike's generator, number for number (the random numbers are drawn in its order),
    /// so that a field here is the field of that name in the spike's report.</summary>
    private static IReadOnlyList<CorpusField> Generate(int count, int seed, bool obstacles)
    {
        var rnd = new Random(seed);
        double U(double a, double b) => a + rnd.NextDouble() * (b - a);
        var list = new List<CorpusField>();
        for (int i = 0; i < count; i++)
        {
            int kind = obstacles ? new[] { 0, 5, 2 }[i % 3] : i % Kinds.Length;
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
            Vec2 At(double x, double y)
            {
                double dx = x - cx, dy = y - cy;
                return new Vec2(dx * Math.Cos(rot) - dy * Math.Sin(rot), dx * Math.Sin(rot) + dy * Math.Cos(rot));
            }
            double ab = U(0, Math.PI);
            var fence = pts.Select(q => At(q.X, q.Y)).ToList();
            var inner = new List<IReadOnlyList<Vec2>>();
            if (obstacles)
            {
                // One or two obstacles (a pond, a pylon's base, a clump of trees) well inside the field.
                double spanX = pts.Max(q => q.X) - pts.Min(q => q.X), spanY = pts.Max(q => q.Y) - pts.Min(q => q.Y);
                int n = 1 + i % 2;
                for (int o = 0; o < n; o++)
                {
                    double ox = cx + U(-0.2, 0.2) * spanX + (n == 2 ? (o == 0 ? -0.12 : 0.12) * spanX : 0), oy = cy + U(-0.2, 0.2) * spanY, rad = U(4, 22), ph = U(0, 6.28);
                    var ring = new List<Vec2>();
                    for (int q = 0; q < 12; q++)
                    {
                        double th = q * 2 * Math.PI / 12, rr = rad * (1 + 0.25 * Math.Sin(2 * th + ph));
                        ring.Add(At(ox + rr * Math.Cos(th), oy + rr * Math.Sin(th)));
                    }
                    inner.Add(ring);
                }
            }
            var tracks = new List<(string, IReadOnlyList<Vec3>)>
            {
                (FormattableString.Invariant($"AB {ab * 180 / Math.PI:F0} deg"), new List<Vec3>
                {
                    new(-50 * Math.Sin(ab), -50 * Math.Cos(ab), 0),
                    new(50 * Math.Sin(ab), 50 * Math.Cos(ab), 0),
                }),
            };

            // Two curves through the middle of the field, as an operator would have driven them: a wave (no bend
            // tighter than about 80 m) and a bow (one gentle bend the whole way), each kept to its longest stretch
            // inside the field, 6 m short of the fence at either end.
            var crnd = new Random(seed * 1000 + i);
            double CU(double a, double b) => a + crnd.NextDouble() * (b - a);
            bool In(double e, double n)
            {
                bool inside = false;
                for (int a = 0, b = fence.Count - 1; a < fence.Count; b = a++)
                    if ((fence[a].Northing > n) != (fence[b].Northing > n)
                        && e < (fence[b].Easting - fence[a].Easting) * (n - fence[a].Northing) / (fence[b].Northing - fence[a].Northing) + fence[a].Easting) inside = !inside;
                return inside;
            }
            foreach (string kindName in new[] { "wave", "bow" })
            {
                double amp = kindName == "wave" ? CU(5, 15) : CU(10, 35), lambda = CU(220, 420), ph = CU(0, 6.28), cab = CU(0, Math.PI), sgn = crnd.Next(2) == 0 ? 1 : -1;
                var run = new List<Vec3>(); var best = new List<Vec3>();
                for (double t = -450; t <= 450; t += 2)
                {
                    double disp = kindName == "wave" ? amp * Math.Sin(2 * Math.PI * t / lambda + ph) : sgn * amp * (1 - t / 300 * (t / 300));
                    double e = t * Math.Sin(cab) + disp * Math.Cos(cab), n = t * Math.Cos(cab) - disp * Math.Sin(cab);
                    if (In(e, n)) { run.Add(new Vec3(e, n, 0)); if (run.Count > best.Count) best = new List<Vec3>(run); }
                    else run.Clear();
                }
                if (best.Count >= 40) tracks.Add(($"Curve {kindName}", best.Skip(3).Take(best.Count - 6).ToList()));
            }
            list.Add(new CorpusField(FormattableString.Invariant($"{(obstacles ? "I" : "G")}{i:00} {Kinds[kind]}"), fence, inner, tracks));
        }
        return list;
    }
}
