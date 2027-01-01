// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A screen that connects is seeded with the job's coverage (#1105, a bug report of 2026-12-19). It was sent one
/// entry of 12 bytes per display cell: on a job of 40 ha at the Ultra display quality (0.25 m cells), 6.4 million
/// cells in one 77 MB message. Nothing else reached the screen while it came, the screen dropped the link after
/// 2.5 s without a message and lost control after 1.5 s without word from it, and every reconnect began with the
/// same 77 MB. The seed is now the runs of painted cells along each row: a worked field is long runs of one colour.
/// </summary>
[TestFixture, NonParallelizable]
public class CoverageSeedTests
{
    private const byte CoverageCellsFrame = 4, CoverageRunsFrame = 30;

    /// <summary>A field of about 900 by 1,150 m (0.25 m display cells at Ultra) with 40 ha worked in 12 m passes,
    /// a hand's breadth of ground missed between them.</summary>
    private static CoverageMapService WorkedJob()
    {
        var cov = new CoverageMapService(new ConfigurationStore());
        cov.SetFieldBounds(-450, 450, -575, 575);
        for (double e = -300; e + 12 <= 300; e += 12.1)
        {
            cov.StartMapping(0, new Vec2(e, -335), new Vec2(e + 12, -335));
            for (double n = -334; n <= 335; n += 1) cov.AddCoveragePoint(0, new Vec2(e, n), new Vec2(e + 12, n));
            cov.StopMapping(0);
        }
        return cov;
    }

    /// <summary>The coverage frame a screen is seeded with, on connecting and on a reseed
    /// (<c>MapBroadcaster.BuildSeed</c> and its cold start).</summary>
    private static IReadOnlyList<byte[]> Seed(ICoverageMapService cov) =>
        new[] { WireCodec.EncodeCoverageRuns(new CoverageProjector(cov).Snapshot()!) };

    /// <summary>The cells a seed's coverage frames paint: cells as (x, y, argb), runs as (x, y, length, argb).</summary>
    private static Dictionary<(int X, int Y), int> Painted(IEnumerable<byte[]> frames)
    {
        var cells = new Dictionary<(int, int), int>();
        foreach (var f in frames)
        {
            if (f.Length < 5 || f[0] is not (CoverageCellsFrame or CoverageRunsFrame)) continue;
            int n = BitConverter.ToInt32(f, 1);
            var v = new int[n];
            Buffer.BlockCopy(f, 5, v, 0, n * 4);
            if (f[0] == CoverageCellsFrame)
                for (int i = 0; i + 2 < n; i += 3) cells[(v[i], v[i + 1])] = v[i + 2];
            else
                for (int i = 0; i + 3 < n; i += 4)
                    for (int k = 0; k < v[i + 2]; k++) cells[(v[i] + k, v[i + 1])] = v[i + 3];
        }
        return cells;
    }

    [Test]
    public void A_screen_connecting_to_a_job_of_40_ha_is_seeded_in_a_few_hundred_kilobytes()
    {
        var cov = WorkedJob();
        Assume.That(cov.DisplayDimensions!.Value.CellSize, Is.EqualTo(0.25).Within(1e-9), "Ultra on a field this size");
        long bytes = Seed(cov).Where(f => f.Length > 0 && f[0] is CoverageCellsFrame or CoverageRunsFrame).Sum(f => (long)f.Length);
        Assert.That(bytes, Is.LessThan(1_000_000), $"the coverage seed is {bytes / 1e6:F1} MB");
    }

    [Test]
    public void The_seed_paints_every_painted_cell_in_its_colour_and_nothing_else()
    {
        var cov = WorkedJob();
        var painted = Painted(Seed(cov));
        var expected = cov.GetPaintedDisplayCells().ToDictionary(c => (c.X, c.Y), c => (c.Alpha << 24) | (c.Color.R << 16) | (c.Color.G << 8) | c.Color.B);
        Assert.That(expected.Count, Is.GreaterThan(6_000_000), "40 ha of 0.25 m cells");
        Assert.That(painted.Count, Is.EqualTo(expected.Count));
        Assert.That(expected.All(c => painted.TryGetValue(c.Key, out var v) && v == c.Value), Is.True, "each cell in its colour and alpha");
    }

    /// <summary>The page's drain (<c>drawCoverageSk</c> in js/map-layers.js, as written there) paints a run as one
    /// rect of its length and a cell as one of 1, in its colour, on a GPU screen and on one that draws in 2D; a
    /// batch the budget cuts is taken up again where it stopped.</summary>
    [TestCase(false, TestName = "The_page_paints_each_run_as_one_rect_on_a_gpu_screen")]
    [TestCase(true, TestName = "The_page_paints_each_run_as_one_rect_on_a_2d_screen")]
    public void The_page_paints_runs_and_cells(bool twoD)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-layers.js"));
        var draw = Regex.Match(js, @"\nfunction drawCoverageSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(draw.Success, "drawCoverageSk in js/map-layers.js");
        string script = """
            const RENDER_DELAY = 0, COV_DRAIN_BUDGET = 2, COV_REBUILD_MS = 0;
            let covCells = 0, covEdgeRgb = 0, colour = '';
            const rects = [];
            function drawCoverageSharpSk() { return true; }
            function drawImageWorldSk() {}
            function clipOutsideCoverageEdges() {}
            const CK = {
              Color: (r, g, b, a) => r + ',' + g + ',' + b + ',' + a.toFixed(2),
              XYWHRect: (x, y, w, h) => [x, y, w, h],
              MakeImageFromCanvasImageSource: () => ({ delete() {} }),
            };
            const paint = { setColor(c) { colour = c; } };
            const sk = { drawRect(r, p) { rects.push(r.join(' ') + ' ' + colour); } };
            const cctx = {
              set fillStyle(v) { const p = v.slice(5, -1).split(','); colour = p.slice(0, 3).join(',') + ',' + (+p[3]).toFixed(2); },
              clearRect() {},
              fillRect(x, y, w, h) { rects.push([x, y, w, h].join(' ') + ' ' + colour); },
            };
            const cov = { width: 50, height: 10, cellSize: 0.25, originE: 0, originN: 0, pending: [], dirty: false,
              covPaint: paint, surface: TWO_D ? null : { getCanvas: () => sk, flush() {}, makeImageSnapshot: () => ({ delete() {} }) },
              canvas: TWO_D ? {} : null, cctx };
            const green = (255 << 24) | (40 << 16) | (160 << 8) | 60, edge = (128 << 24) | (40 << 16) | (160 << 8) | 60;
            cov.pending.push({ cells: new Int32Array([3, 2, 17, green, 20, 2, 1, edge, 0, 4, 50, green]), stride: 4, t: 0 });
            cov.pending.push({ cells: new Int32Array([21, 2, edge]), stride: 3, t: 0 });
            const screen = { getSaveCount: () => 1, save: () => 1, restoreToCount() {} };
            drawCoverageSk(screen);
            drawCoverageSk(screen);
            process.stdout.write(rects.join('; ') + ' | cells=' + covCells + ' left=' + cov.pending.length);
            """.Replace("TWO_D", twoD ? "true" : "false") + "\n" + draw.Value;
        Assert.That(Node(script), Is.EqualTo(
            "3 7 17 1 40,160,60,1.00; 20 7 1 1 40,160,60,0.50; 0 5 50 1 40,160,60,1.00; 21 7 1 1 40,160,60,0.50 | cells=69 left=0"));
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "the repo root (AgOpenWeb.sln) above the test's folder");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-coverage-seed-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }
}
