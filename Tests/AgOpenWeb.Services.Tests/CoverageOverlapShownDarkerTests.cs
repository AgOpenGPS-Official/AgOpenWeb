// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Ground painted twice is drawn darker, as AgOpenGPS's (#1067): AgOpenGPS draws each pass half
/// transparent, so where one lies over another (a tight turn, a section left on, passes too
/// close) the operator sees the product went on twice. AgOpenWeb kept one colour for ground
/// painted once or more.
/// </summary>
[TestFixture, NonParallelizable]
public class CoverageOverlapShownDarkerTests
{
    private string _jobDir = null!;
    private ConfigurationStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        _jobDir = Path.Combine(Path.GetTempPath(), $"agopenweb_covagain_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_jobDir);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_jobDir, true); } catch (IOException) { }
    }

    private CoverageMapService Field()
    {
        var svc = new CoverageMapService(_store);
        svc.SetFieldBounds(-100, 100, -100, 100);
        return svc;
    }

    // One section from (e0, n0) to (e0, n1), its edges at e0 - half and e0 + half, in 0.3 m steps.
    private static void Pass(CoverageMapService svc, int zone, double left, double right, double n0, double n1)
    {
        double dir = Math.Sign(n1 - n0);
        // Driving south the left edge is the east one.
        (double l, double r) = dir > 0 ? (left, right) : (right, left);
        svc.StartMapping(zone, new Vec2(l, n0), new Vec2(r, n0));
        for (double n = n0 + dir * 0.3; dir * (n1 - n) >= 0; n += dir * 0.3)
            svc.AddCoveragePoint(zone, new Vec2(l, n), new Vec2(r, n));
        svc.StopMapping(zone);
    }

    private static Dictionary<(int, int), CoverageColor> Shown(CoverageMapService svc) =>
        svc.GetPaintedDisplayCells().ToDictionary(c => (c.X, c.Y), c => c.Color);

    private static (int X, int Y) CellAt(CoverageMapService svc, double e, double n)
    {
        var dim = svc.DisplayDimensions!.Value;
        var b = svc.DisplayBoundsWorld!.Value;
        return ((int)Math.Floor((e - b.MinE) / dim.CellSize), (int)Math.Floor((n - b.MinN) / dim.CellSize));
    }

    private static int Brightness(CoverageColor c) => c.R + c.G + c.B;

    // Two 10 m passes, the second back 6 m over: the 4 m between them darker, the rest not.
    [Test]
    public void Ground_painted_twice_is_darker()
    {
        var svc = Field();
        Pass(svc, 0, 0, 10, 0, 50);
        Pass(svc, 0, 6, 16, 50, 0);

        var shown = Shown(svc);
        var once = shown[CellAt(svc, 3, 25)];
        var twice = shown[CellAt(svc, 8, 25)];
        TestContext.Out.WriteLine($"once {once.R},{once.G},{once.B}  twice {twice.R},{twice.G},{twice.B}");
        Assert.That(Brightness(twice), Is.LessThan(Brightness(once) * 0.7), "painted twice is darker");
        Assert.That(shown[CellAt(svc, 13, 25)], Is.EqualTo(once), "the second pass's own ground is not");

        // Every cell well inside the 4 m is darker; none well outside it is.
        int wrongInside = 0, wrongOutside = 0;
        for (double n = 2; n <= 48; n += 0.5)
            for (double e = 0.5; e <= 15.5; e += 0.25)
            {
                var c = shown[CellAt(svc, e, n)];
                if (e > 6.5 && e < 9.5 && !c.Equals(twice)) wrongInside++;
                if ((e < 5.5 || e > 10.5) && !c.Equals(once)) wrongOutside++;
            }
        Assert.Multiple(() =>
        {
            Assert.That(wrongInside, Is.Zero, "ground painted twice not darker");
            Assert.That(wrongOutside, Is.Zero, "ground painted once drawn darker");
        });
    }

    // A pass of three sections side by side, straight and round a bend, in the GPS cycle's steps
    // and the 100 Hz tick's: the sections' seams and the quads' are painted twice by the coverage
    // margin on every cycle, and are not drawn darker.
    [Test]
    public void One_pass_of_several_sections_is_not_darker_anywhere(
        [Values(0.3, 0.03)] double step, [Values(40.0, double.PositiveInfinity)] double radius)
    {
        var svc = Field();
        double[] edges = { -6, -2, 2, 6 };
        for (int z = 0; z < 3; z++) svc.StartMapping(z, Edge(0, edges[z]), Edge(0, edges[z + 1]));
        for (double a = step; a <= 80; a += step)
            for (int z = 0; z < 3; z++)
                svc.AddCoveragePoint(z, Edge(a, edges[z]), Edge(a, edges[z + 1]));
        for (int z = 0; z < 3; z++) svc.StopMapping(z);

        // Along a bend of the radius: x across the pass, a along it.
        Vec2 Edge(double a, double x)
        {
            if (double.IsInfinity(radius)) return new Vec2(x, a - 50);
            double r = radius, t = a / r, rr = r - x;
            return new Vec2(-r + rr * Math.Cos(t), rr * Math.Sin(t) - 50);
        }

        var shown = Shown(svc).Values.Select(Brightness).ToList();
        int once = shown.Max();
        int darker = shown.Count(b => b < once * 0.7);
        TestContext.Out.WriteLine($"{shown.Count} cells painted, {darker} darker");
        Assert.That(darker, Is.Zero);
    }

    // Five sections of 1.5 m driven over their own ground again in the 100 Hz tick's steps (4, 11.5
    // and 20 km/h), straight and round a bend: all of the ground is darker, with no light dots in
    // it and no light line between two sections (#1277: a third to a half of it stayed light).
    [Test]
    public void Driven_over_again_at_the_control_rate_all_of_the_ground_is_darker(
        [Values(0.011, 0.032, 0.056)] double step, [Values(12.0, double.PositiveInfinity)] double radius)
    {
        var svc = Field();
        double[] edges = { -3.75, -2.25, -0.75, 0.75, 2.25, 3.75 };
        const double length = 60;
        void Drive()
        {
            for (int z = 0; z < 5; z++) svc.StartMapping(z, Edge(0, edges[z]), Edge(0, edges[z + 1]));
            for (double a = step; a <= length; a += step)
                for (int z = 0; z < 5; z++)
                    svc.AddCoveragePoint(z, Edge(a, edges[z]), Edge(a, edges[z + 1]));
            for (int z = 0; z < 5; z++) svc.StopMapping(z);
        }
        // Along a bend of the radius: x across the pass, a along it.
        Vec2 Edge(double a, double x)
        {
            if (double.IsInfinity(radius)) return new Vec2(x, a - 30);
            double r = radius, t = a / r, rr = r - x;
            return new Vec2(-r + rr * Math.Cos(t), rr * Math.Sin(t) - 30);
        }
        // Where a point is on the pass: x across it, a along it.
        (double X, double A) OnPass(double e, double n)
        {
            if (double.IsInfinity(radius)) return (e, n + 30);
            double de = e + radius, dn = n + 30;
            double t = Math.Atan2(dn, de);
            if (t < 0) t += 2 * Math.PI;
            return (radius - Math.Sqrt(de * de + dn * dn), t * radius);
        }

        Drive();
        var first = Shown(svc).Values.Select(Brightness).ToList();
        int once = first.Max();
        Assert.That(first.Count(b => b < once * 0.7), Is.Zero, "darker after one pass");

        Drive();
        var dim = svc.DisplayDimensions!.Value;
        var bounds = svc.DisplayBoundsWorld!.Value;
        int inside = 0, light = 0;
        foreach (var (cell, color) in Shown(svc))
        {
            var (x, a) = OnPass(bounds.MinE + (cell.Item1 + 0.5) * dim.CellSize, bounds.MinN + (cell.Item2 + 0.5) * dim.CellSize);
            // Well inside the ground driven twice: not the tool's two ends, nor where the drive starts and stops.
            if (Math.Abs(x) > 3.5 || a < 0.5 || a > length - 0.5) continue;
            inside++;
            if (Brightness(color) >= once * 0.7) light++;
        }
        TestContext.Out.WriteLine($"{inside} cells painted twice, {light} still light ({100.0 * light / inside:F1} %)");
        Assert.That(inside, Is.GreaterThan(10000));
        Assert.That(light, Is.Zero);
    }

    // The page is sent a cell again when it turns darker: the live stream ends where the snapshot is.
    [Test]
    public void The_live_stream_sends_ground_painted_twice()
    {
        var svc = Field();
        double cell = svc.DisplayDimensions!.Value.CellSize;
        var live = new Dictionary<(int, int), CoverageColor>();
        void Drain()
        {
            foreach (var (x, y, c) in svc.GetNewCoverageBitmapCellsServer(cell)) live[(x, y)] = c;
        }

        Pass(svc, 0, 0, 10, 0, 50);
        Drain();
        Pass(svc, 0, 6, 16, 50, 0);
        Drain();

        var shown = Shown(svc);
        var wrong = shown.Where(c => !live.TryGetValue(c.Key, out var v) || !v.Equals(c.Value)).ToList();
        Assert.That(wrong, Is.Empty, $"{wrong.Count} of {shown.Count} cells differ between the live stream and the snapshot");
        Assert.That(live[CellAt(svc, 8, 25)], Is.EqualTo(shown[CellAt(svc, 8, 25)]));
    }

    // The job opened again shows the same: the display tiles keep the darker shade.
    [Test]
    public void A_job_opened_again_shows_ground_painted_twice()
    {
        var svc = Field();
        Pass(svc, 0, 0, 10, 0, 50);
        Pass(svc, 0, 6, 16, 50, 0);
        var before = Shown(svc);
        svc.SaveToFile(_jobDir);

        var reopened = Field();
        reopened.LoadFromFile(_jobDir);
        var after = Shown(reopened);
        Assert.That(after[CellAt(reopened, 8, 25)], Is.EqualTo(before[CellAt(svc, 8, 25)]));
        Assert.That(Brightness(after[CellAt(reopened, 8, 25)]), Is.LessThan(Brightness(after[CellAt(reopened, 3, 25)]) * 0.7));
    }

    // ── A large field: the map's cells are coarser than the 0.1 m the coverage is kept at ──

    // 3.3 km by 1.2 km, as the field of the report: 0.5 m cells on the map.
    private CoverageMapService LargeField()
    {
        var svc = new CoverageMapService(_store);
        svc.SetFieldBounds(-1673, 1673, -607, 607);
        Assert.That(svc.DisplayDimensions!.Value.CellSize, Is.EqualTo(0.5).Within(1e-9), "the case needs coarse cells");
        return svc;
    }

    // A 16 m pass 80 m long, at 23.3 degrees to the grid, its middle `across` metres to the right of the origin's.
    private static void SlantedPass(CoverageMapService svc, double across)
    {
        double h = 23.3 * Math.PI / 180, fe = Math.Sin(h), fn = Math.Cos(h), re = fn, rn = -fe;
        Vec2 Edge(double along, double side) => new(fe * along + re * (across + side), fn * along + rn * (across + side));
        svc.StartMapping(0, Edge(0, -8), Edge(0, 8));
        for (double along = 0.3; along <= 80; along += 0.3)
            svc.AddCoveragePoint(0, Edge(along, -8), Edge(along, 8));
        svc.StopMapping(0);
    }

    private static int Darker(CoverageMapService svc)
    {
        var shown = Shown(svc).Values.ToList();
        int light = shown.Max(Brightness);
        return shown.Count(c => Brightness(c) < light * 0.7);
    }

    // Two passes side by side, a few centimetres over each other: one 0.1 m cell painted twice made its whole
    // 0.5 m map cell darker, a stepped dark strip half a metre wide along the seam (131 cells, 32 m2, where
    // 1.6 m2 was painted twice).
    [TestCase(0.01)]
    [TestCase(0.02)]
    [TestCase(0.05)]
    [TestCase(0.10)]
    public void On_a_large_field_passes_a_little_over_each_other_are_not_darker_along_their_seam(double overlap)
    {
        var svc = LargeField();
        SlantedPass(svc, 16 - overlap);
        SlantedPass(svc, 0);

        Assert.That(Darker(svc), Is.Zero, $"map cells drawn darker for {overlap * 80:F1} m2 painted twice");
    }

    // A second pass 6 m over the first: the ground painted twice is darker, as wide as it is (to a map cell
    // at each side: a cell half over is darker, one less is not).
    [Test]
    public void On_a_large_field_ground_painted_twice_is_darker()
    {
        var svc = LargeField();
        SlantedPass(svc, 10);
        SlantedPass(svc, 0);

        double darker = Darker(svc) * 0.25, twice = 6 * 80;
        Assert.That(darker, Is.EqualTo(twice).Within(twice * 0.05), "m2 drawn darker, of 480 m2 painted twice");
    }
}
