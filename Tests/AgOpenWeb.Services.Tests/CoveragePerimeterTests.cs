// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The worked-area perimeter the web client strokes over the coverage raster
/// (CoverageMapService.GetCoveragePerimeter).
/// </summary>
[TestFixture, NonParallelizable]
public class CoveragePerimeterTests
{
    private static CoverageMapService PaintStrip(double e0, double e1, double n0, double n1)
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var svc = new CoverageMapService(store);
        svc.SetFieldBounds(-100, 100, -100, 100);
        svc.StartMapping(0, new Vec2(e0, n0), new Vec2(e1, n0));
        for (double n = n0 + 1; n <= n1; n += 1)
            svc.AddCoveragePoint(0, new Vec2(e0, n), new Vec2(e1, n));
        svc.StopMapping(0);
        return svc;
    }

    [Test]
    public void Perimeter_line_is_half_a_stroke_inside_the_swept_edge()
    {
        // The client strokes the line 0.6 m wide: on the edge itself it painted 0.3 m past
        // each end of the tool (#325).
        var lines = PaintStrip(10, 16, 0, 20).GetCoveragePerimeter();

        Assert.That(lines, Has.Count.EqualTo(2));
        var eastings = lines.SelectMany(l => l).Select(p => p.Easting).Distinct().OrderBy(e => e).ToArray();
        Assert.That(eastings, Is.EqualTo(new[] { 10.3, 15.7 }).Within(1e-9));
    }

    [Test]
    public void Perimeter_of_a_section_narrower_than_the_stroke_runs_down_its_middle()
    {
        var lines = PaintStrip(10, 10.4, 0, 20).GetCoveragePerimeter();

        Assert.That(lines.SelectMany(l => l).Select(p => p.Easting), Is.All.EqualTo(10.2).Within(1e-9));
    }

    [Test]
    public void Every_perimeter_line_has_the_unworked_side_on_its_left()
    {
        // The page takes the painted cells off a strip on each line's left, so the cells cut
        // past the swept edge never show there (#1162): the left must be the unworked side.
        var lines = PaintStrip(10, 16, 0, 20).GetCoveragePerimeter();

        Assert.That(lines, Has.Count.EqualTo(2));
        foreach (var line in lines)
        {
            Vec2 a = line[0], b = line[^1];
            double len = Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));
            // Half a metre to the left of the line's middle, (-dN, dE) being the left of (dE, dN).
            double leftE = (a.Easting + b.Easting) / 2 - (b.Northing - a.Northing) / len * 0.5;
            Assert.That(leftE, Is.LessThan(10).Or.GreaterThan(16),
                $"the left of the line from ({a.Easting}, {a.Northing}) to ({b.Easting}, {b.Northing}) is the worked strip 10-16 m");
        }
    }

    [Test]
    public void A_section_still_painting_has_its_line_up_to_the_implement()
    {
        // The ribbon keeps a pair every 2 m; the line of a section still painting goes on to the
        // implement's edge now, so nothing behind the implement is left without it (#1162).
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var svc = new CoverageMapService(store);
        svc.SetFieldBounds(-100, 100, -100, 100);
        svc.StartMapping(0, new Vec2(10, 0), new Vec2(16, 0));
        for (double n = 0.5; n <= 9.5; n += 0.5)
            svc.AddCoveragePoint(0, new Vec2(10, n), new Vec2(16, n));

        var lines = svc.GetCoveragePerimeter();

        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines.Select(l => l.Max(p => p.Northing)), Is.All.EqualTo(9.5).Within(1e-9));
    }

    [Test]
    public void A_section_that_stopped_ends_its_line_at_its_last_pair()
    {
        var lines = PaintStrip(10, 16, 0, 9).GetCoveragePerimeter();

        Assert.That(lines.Select(l => l.Max(p => p.Northing)), Is.All.EqualTo(8.0).Within(1e-9));
    }

    // 20 passes of a 6 m section side by side, each 100 m, the way a field is worked.
    private static CoverageMapService PaintPasses(int passes)
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var svc = new CoverageMapService(store);
        svc.SetFieldBounds(-200, 200, -200, 200);
        for (int pass = 0; pass < passes; pass++)
        {
            double e0 = -60 + pass * 6, e1 = e0 + 6;
            bool up = pass % 2 == 0;
            double n0 = up ? -50 : 50, step = up ? 1 : -1;
            svc.StartMapping(0, new Vec2(e0, n0), new Vec2(e1, n0));
            for (int i = 1; i <= 100; i++)
                svc.AddCoveragePoint(0, new Vec2(e0, n0 + i * step), new Vec2(e1, n0 + i * step));
            svc.StopMapping(0);
        }
        return svc;
    }

    [Test]
    public void The_walk_does_not_probe_again_an_edge_the_next_pass_covered()
    {
        // The walk runs twice a second under the coverage lock, which the control tick takes to
        // paint: probing every pair ever laid made it grow with the area worked, and on a 250 ha
        // field the tick rate fell as the work went on. An edge with worked ground outside it
        // stays inside (coverage only grows until it is cleared), so it is probed once.
        var svc = PaintPasses(20);
        var first = svc.GetCoveragePerimeter();

        long before = WorkCounters.CoverageLookups;
        var second = svc.GetCoveragePerimeter();
        long probes = WorkCounters.CoverageLookups - before;

        // The outside edges of the first and last pass, 51 pairs each, are all still open.
        Assert.That(probes, Is.LessThanOrEqualTo(2 * 51 + 2 * 20),
            "the walk probed the edges between passes again");
        Assert.That(second.Select(l => l.ToArray()), Is.EqualTo(first.Select(l => l.ToArray())));
    }

    [Test]
    public void An_edge_found_inside_comes_back_once_the_coverage_is_cleared()
    {
        var svc = PaintPasses(3);
        svc.GetCoveragePerimeter();
        svc.ClearAll();
        PaintStrip(svc, -60, -54, -50, 50);

        Assert.That(svc.GetCoveragePerimeter(), Has.Count.EqualTo(2));
    }

    private static void PaintStrip(CoverageMapService svc, double e0, double e1, double n0, double n1)
    {
        svc.StartMapping(0, new Vec2(e0, n0), new Vec2(e1, n0));
        for (double n = n0 + 1; n <= n1; n += 1)
            svc.AddCoveragePoint(0, new Vec2(e0, n), new Vec2(e1, n));
        svc.StopMapping(0);
    }
}
