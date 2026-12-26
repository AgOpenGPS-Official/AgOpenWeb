// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The painted area's edge is cut sharp in the page (<c>js/map-layers.js</c>, <c>drawCoverageSharpSk</c>): a cell
/// of the coverage image holds the share of it painted as its alpha, and the page draws the painted area where that
/// alpha, sampled bilinearly between the cells, is at least the alpha the host gives a cell half painted
/// (<c>COV_HALF</c>). Drawn as it was, with bilinear sampling alone, the painted area faded out over one to two
/// cells along every edge: about half a metre on a big field (0.2 m cells and more past 25 ha). The host's alpha
/// is not the share itself (a cell 75 % painted is sent whole, <see cref="CoverageMapService.GetDisplayCellAlpha255"/>),
/// so the page's number must follow it; the page's own shader is run here in Skia, and its draw in node.
/// </summary>
[TestFixture, NonParallelizable]
public class PaintedAreaEdgeTests
{
    [Test]
    public void The_page_cuts_the_painted_area_where_the_host_says_a_cell_is_half_painted()
    {
        var previous = ConfigurationStore.Instance; // put back after: other fixtures read the singleton
        IReadOnlyList<(int X, int Y, AgOpenWeb.Models.Coverage.CoverageColor Color, int Alpha)> cells;
        try
        {
            var store = new ConfigurationStore();
            ConfigurationStore.SetInstance(store);
            store.Display.DisplayResolutionMultiplier = 2.0; // 0.2 m cells: two by two detection cells each
            store.Tool.CoverageMargin = 0;                   // cm: the strip's edges as given
            var svc = new CoverageMapService(store);
            svc.SetFieldBounds(-200, 200, -200, 200); // the strip far from its edges: the grid does not grow

            // A strip whose left edge runs through the middle of a column of cells (10.0 to 10.2 m): each of them
            // is half painted, its right detection cell in, its left one out.
            svc.StartMapping(0, new Vec2(10.1, 0), new Vec2(20, 0));
            for (double n = 0.5; n <= 10; n += 0.5) svc.AddCoveragePoint(0, new Vec2(10.1, n), new Vec2(20, n));
            svc.StopMapping(0);
            Assume.That(svc.DisplayDimensions!.Value.CellSize, Is.EqualTo(0.2).Within(1e-9));
            cells = svc.GetPaintedDisplayCells();
        }
        finally { ConfigurationStore.SetInstance(previous); }

        int leftColumn = cells.Min(c => c.X);
        var edge = cells.Where(c => c.X == leftColumn).Select(c => c.Alpha).Distinct().ToList();
        var inside = cells.Where(c => c.X == leftColumn + 2).Select(c => c.Alpha).Distinct().ToList();
        double pageCut = PageCut();
        Assert.Multiple(() =>
        {
            Assert.That(inside, Is.EqualTo(new[] { 255 }), "the cells inside the strip are whole");
            Assert.That(edge, Has.Count.EqualTo(1), "every cell of the edge column is painted alike");
            Assert.That(edge[0] / 255.0, Is.EqualTo(pageCut).Within(1.0 / 255), "a cell half painted is cut at its own alpha");
        });
    }

    /// <summary>
    /// The number above is only half of it: the shader must cut there. The page's own shader (COV_SHARP_SKSL,
    /// COV_HALF put in as the page puts it) is run in Skia, the engine the page's CanvasKit is built from: a cell
    /// painted a little less than half comes out clear, a little more comes out whole, in the coverage colour.
    /// </summary>
    [Test]
    public void The_shader_cuts_the_painted_area_at_that_alpha()
    {
        double cut = PageCut();
        var sksl = Regex.Match(MapLayersJs(), @"const COV_SHARP_SKSL = `(.*?)`;", RegexOptions.Singleline);
        Assert.That(sksl.Success, "COV_SHARP_SKSL in js/map-layers.js");
        string source = sksl.Groups[1].Value.Replace("${COV_HALF}", cut.ToString("R", CultureInfo.InvariantCulture));
        Assert.That(source, Does.Not.Contain("${"), "the shader uses no other value of the page");
        using var effect = SKRuntimeEffect.CreateShader(source, out string errors);
        Assert.That(effect, Is.Not.Null, "the page's shader compiles in Skia: " + errors);

        byte below = (byte)Math.Floor((cut - 0.08) * 255), at = (byte)Math.Round(cut * 255), above = (byte)Math.Ceiling((cut + 0.08) * 255);
        Assert.Multiple(() =>
        {
            Assert.That(Drawn(effect!, below).Alpha, Is.EqualTo(0), "a cell painted a little less than half is not drawn");
            Assert.That(Drawn(effect!, at).Alpha, Is.InRange(64, 192), "the cut is at the host's half-painted alpha");
            Assert.That(Drawn(effect!, above).Alpha, Is.EqualTo(255), "a cell painted a little more than half is drawn whole");
            Assert.That(Drawn(effect!, 255).Alpha, Is.EqualTo(255), "a whole cell is drawn whole");
            Assert.That(Drawn(effect!, 0).Alpha, Is.EqualTo(0), "an empty cell is not drawn");
            var c = Drawn(effect!, above);
            Assert.That(new[] { (int)c.Red, (int)c.Green, (int)c.Blue }, Is.EqualTo(new[] { 40, 160, 60 }).Within(2), "in the coverage colour");
        });
    }

    /// <summary>
    /// The page's draw (<c>drawCoverageSk</c> and <c>drawCoverageSharpSk</c> as written in js/map-layers.js) run in
    /// node on a CanvasKit stand-in: on a GPU screen the painted area goes through the cut, with a softness of about
    /// one screen pixel, and never through the bilinear image; the canvas and the shaders are put back.
    /// </summary>
    [Test]
    public void On_a_gpu_screen_the_painted_area_is_drawn_through_the_cut()
    {
        Assert.That(Run("draw(); report();"), Is.EqualTo(
            "sharp=true coverage=decal,decal,linear,none uniforms=0.1250 children=cov rect=0,0,300,200 bilinear=0 saves=1 alive=0 paint=none"));
    }

    [TestCase(2, "0.3333", TestName = "The_cut_is_no_softer_than_a_whole_cell_allows_zoomed_out")]
    [TestCase(1000, "0.0050", TestName = "The_cut_is_never_harder_than_its_floor_zoomed_in")]
    public void The_cut_follows_the_zoom(double pxPerM, string softness)
    {
        Assert.That(Run($"pxPerM = {pxPerM.ToString(CultureInfo.InvariantCulture)}; draw(); report();"),
            Does.Contain("uniforms=" + softness + " "));
    }

    [Test]
    public void A_screen_that_draws_on_the_cpu_keeps_the_bilinear_image()
    {
        Assert.That(Run("cpu = true; draw(); report();"), Is.EqualTo(
            "sharp=false coverage= uniforms= children= rect= bilinear=1 saves=1 alive=0 paint=none"));
    }

    [Test]
    public void Without_the_shader_the_painted_area_is_drawn_as_before()
    {
        Assert.That(Run("noShader = true; draw(); report();"), Does.StartWith("sharp=false ").And.Contain(" bilinear=1 "));
    }

    /// <summary>
    /// A draw that throws must not end the frame: renderSkia's own save would stay on the canvas, and skFrame draws
    /// the next frame on it. The canvas and the shaders are put back, the frame gets the bilinear image, and the
    /// failure is said once.
    /// </summary>
    [Test]
    public void A_draw_that_throws_puts_everything_back_and_draws_the_bilinear_image()
    {
        Assert.That(Run("failDraw = true; draw(); report(); draw(); out(' warned=' + warned);"), Is.EqualTo(
            "sharp=false coverage=decal,decal,linear,none uniforms=0.1250 children=cov rect=0,0,300,200 bilinear=1 saves=1 alive=0 paint=none warned=1"));
    }

    [TestCase("nullShader = true;", TestName = "A_shader_not_made_this_frame_leaves_the_bilinear_image")]
    [TestCase("failShader = true;", TestName = "A_shader_that_throws_leaves_the_bilinear_image")]
    public void A_shader_that_fails_leaves_the_bilinear_image(string failure)
    {
        // Drawn without its shader, the paint would fill the whole coverage image with one colour.
        var r = Run(failure + " draw(); report();");
        Assert.That(r, Does.StartWith("sharp=false ").And.Contain(" rect= bilinear=1 saves=1 alive=0 paint=none"));
    }

    [TestCase("SwiftShader Device (Subzero)", "webgl2", true, true, TestName = "SwiftShader_draws_on_the_cpu")]
    [TestCase("llvmpipe (LLVM 17.0.6, 256 bits)", "webgl2", true, true, TestName = "Llvmpipe_draws_on_the_cpu")]
    [TestCase("ANGLE (Intel, Intel(R) HD Graphics 620 Direct3D11)", "webgl2", true, false, TestName = "A_graphics_card_does_not")]
    [TestCase("", "none", true, true, TestName = "No_WebGL_draws_on_the_cpu")]
    [TestCase("ANGLE (Intel, Intel(R) HD Graphics 620 Direct3D11)", "webgl2", false, true, TestName = "No_CanvasKit_context_draws_on_the_cpu")]
    public void Which_screen_draws_on_the_cpu(string renderer, string kind, bool hasContext, bool cpu)
    {
        var alerts = Regex.Match(ReadJs("alerts.js"), @"\nlet _drawnByCpu;\nfunction drawnByCpu\(\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(alerts.Success, "drawnByCpu in js/alerts.js");
        string script = $$"""
            let grCtx = {{(hasContext ? "{}" : "null")}};
            function glInfo() { return { kind: {{JsString(kind)}}, renderer: {{JsString(renderer)}} }; }
            {{alerts.Value}}
            process.stdout.write(String(drawnByCpu()));
            """;
        Assert.That(Node(script), Is.EqualTo(cpu ? "true" : "false"));
    }

    // The colour the shader draws for a coverage cell of this alpha (the coverage colour green), one pixel.
    private static SKColor Drawn(SKRuntimeEffect effect, byte coverageAlpha)
    {
        var uniforms = new SKRuntimeEffectUniforms(effect) { ["soft"] = 0.02f };
        using var cov = SKShader.CreateColor(new SKColor(40, 160, 60, coverageAlpha));
        var children = new SKRuntimeEffectChildren(effect) { ["cov"] = cov };
        using var shader = effect.ToShader(uniforms, children);
        using var surface = SKSurface.Create(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src };
        surface.Canvas.DrawRect(0, 0, 1, 1, paint);
        using var pixmap = surface.PeekPixels();
        return pixmap.GetPixelColor(0, 0);
    }

    // drawCoverageSk and the sharp edge's part of js/map-layers.js, as written there, on a stand-in of CanvasKit and
    // the canvas that logs what is made, drawn and put back. A coverage image of 300 x 200 cells of 0.2 m, at
    // 20 px/m: 4 px a cell, so the cut is 0.5 / 4 = 0.125 either side.
    private static string Run(string body)
    {
        var js = MapLayersJs();
        var drawCoverage = Regex.Match(js, @"\nfunction drawCoverageSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        var sharp = Regex.Match(js, @"\n// ---- A sharp edge on the painted area ----\n.*?\nfunction drawCoverageSharpSk\(.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(drawCoverage.Success, "drawCoverageSk in js/map-layers.js");
        Assert.That(sharp.Success, "the sharp edge's part of js/map-layers.js");
        var script = new StringBuilder("""
            const RENDER_DELAY = 130;
            let pxPerM = 20, dpr = 1, camE = 0, camN = 0, cpu = false, noShader = false, failDraw = false;
            let nullShader = false, failShader = false, warned = 0;
            console.warn = () => { warned++; };
            const perspM = [1, 0, 0, 0, 1, 0, 0, 0, 1];
            const log = { coverage: '', uniforms: '', children: '', rect: '', bilinear: 0, sharp: '' };
            let alive = 0;
            const shader = name => { alive++; return { name, delete() { alive--; } }; };
            function drawnByCpu() { return cpu; }
            function drawImageWorldSk() { log.bilinear++; }
            function clipOutsideCoverageEdges() {}
            let lastPaint = null;
            const CK = {
              TileMode: { Decal: 'decal' }, FilterMode: { Linear: 'linear' }, MipmapMode: { None: 'none' },
              RuntimeEffect: { Make(src) { return noShader ? null : {
                makeShaderWithChildren(u, ch) {
                  log.uniforms = u.map(x => x.toFixed(4)).join(',');
                  log.children = ch.map(c => c.name).join(',');
                  if (failShader) throw new Error('shader');
                  return nullShader ? null : shader('sharp');
                } }; } },
              Paint: class { constructor() { lastPaint = this; this.shader = null; } setAntiAlias() {} setShader(s) { this.shader = s; } },
              LTRBRect: (l, t, r, b) => [l, t, r, b],
            };
            const cov = {
              cellSize: 0.2, originE: 0, originN: 0, width: 300, height: 200,
              surface: null, pending: [], dirty: false, lastBuild: 0,
              skImg: { width: () => 300, height: () => 200,
                       makeShaderOptions(...a) { log.coverage = a.join(','); return shader('cov'); } },
            };
            const canvas = {
              saves: 1,
              getSaveCount() { return this.saves; }, save() { return this.saves++; }, restoreToCount(n) { this.saves = n; },
              concat() {},
              drawRect(r, p) {
                log.rect = r.join(',');
                if (failDraw) throw new Error('draw');
                log.sharp = p.shader && p.shader.name === 'sharp' ? 'true' : 'false';
              },
            };
            const out = v => process.stdout.write(String(v));
            const draw = () => drawCoverageSk(canvas);
            const report = () => out(`sharp=${log.sharp || 'false'} coverage=${log.coverage} uniforms=${log.uniforms} children=${log.children} rect=${log.rect} bilinear=${log.bilinear} saves=${canvas.saves} alive=${alive} paint=${lastPaint && lastPaint.shader ? 'shader' : 'none'}`);

            """);
        script.AppendLine(sharp.Value);
        script.AppendLine(drawCoverage.Value);
        script.AppendLine(body);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-painted-edge-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(path);   // one argument, whatever the temporary folder's name holds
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

    // A JavaScript string literal of this text.
    private static string JsString(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    private static string MapLayersJs() => ReadJs("map-layers.js");

    private static string ReadJs(string file) => File.ReadAllText(Path.Combine(WwwRoot(), "js", file));

    // COV_HALF in js/map-layers.js: "a / b" or a number, in brackets or not.
    private static double PageCut()
    {
        var m = Regex.Match(MapLayersJs(), @"^const COV_HALF = \(?\s*([0-9.]+)(?:\s*/\s*([0-9.]+))?\s*\)?\s*;",
            RegexOptions.Multiline);
        Assert.That(m.Success, "COV_HALF in js/map-layers.js");
        double a = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return m.Groups[2].Success ? a / double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : a;
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
