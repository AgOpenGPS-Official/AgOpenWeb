// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The painted cells are cut off past a live pass's edge (#1162, <c>makeCoverageEdgeClip</c> and
/// <c>clipOutsideCoverageEdges</c> in <c>js/map-layers.js</c>). A cell the implement painted in part is drawn by
/// its share, and the edge of the painted area wanders up to most of a cell past the swept edge: soft bumps
/// beside the implement, outside the edge band. The page's clip path, made in node on a stand-in of CanvasKit,
/// is drawn here in Skia over cells that run a whole cell past the edge: nothing may show past the edge, and
/// the pass itself must keep its cells.
/// </summary>
[TestFixture]
public class CoverageEdgeClipTests
{
    // The host sends each line 0.3 m inside the swept edge (EDGE_STROKE_WIDTH / 2), the unworked side on its left.
    // A pass 10 to 16 m east, driven north: the west line runs north at 10.3, the east line south at 15.7.
    private const string StraightPass = "[[{e:10.3,n:0},{e:10.3,n:20}],[{e:15.7,n:20},{e:15.7,n:0}]]";
    private const double Cell = 0.25;

    [Test]
    public void No_painted_cell_shows_past_a_straight_pass_edge()
    {
        var clip = ClipPath(StraightPass, Cell);
        using var bmp = Draw(clip, canvas => canvas.DrawRect(SKRect.Create(ToX(10 - Cell), ToY(20), (float)((6 + 2 * Cell) * Scale), (float)(20 * Scale)), Paint));

        Assert.Multiple(() =>
        {
            foreach (double e in new[] { 9.76, 9.9, 9.98, 16.02, 16.1, 16.24 })
                Assert.That(Painted(bmp, e, 10), Is.False, $"a cell past the swept edge shows at {e} m");
            foreach (double e in new[] { 10.1, 10.5, 13, 15.5, 15.9 })
                Assert.That(Painted(bmp, e, 10), Is.True, $"the pass lost its cells at {e} m");
        });
    }

    [Test]
    public void No_painted_cell_shows_past_the_outside_of_a_bend()
    {
        // A headland arc's outside, radius 20.3 m around (0, 0) (its line at 20 m, 0.3 m in), worked from 14 m out: the
        // line runs clockwise, north round to east, so the unworked outside is on its left.
        var line = new StringBuilder("[[");
        for (int i = 0; i <= 12; i++)
        {
            double a = (90 - i * 7.5) * Math.PI / 180; // clockwise from north to east
            line.Append(i == 0 ? "" : ",").Append(string.Create(CultureInfo.InvariantCulture, $"{{e:{20 * Math.Cos(a)},n:{20 * Math.Sin(a)}}}"));
        }
        line.Append("]]");
        var clip = ClipPath(line.ToString(), Cell);
        using var bmp = Draw(clip, canvas =>
        {
            using var ring = new SKPath();
            ring.AddCircle(ToX(0), ToY(0), (float)((20.3 + Cell) * Scale));
            ring.AddCircle(ToX(0), ToY(0), (float)(14 * Scale), SKPathDirection.CounterClockwise);
            canvas.DrawPath(ring, Paint);
        });

        Assert.Multiple(() =>
        {
            for (int deg = 3; deg <= 87; deg += 3)
            {
                double a = deg * Math.PI / 180;
                Assert.That(Painted(bmp, 20.4 * Math.Cos(a), 20.4 * Math.Sin(a)), Is.False, $"a cell past the arc shows at {deg} degrees");
                Assert.That(Painted(bmp, 20.1 * Math.Cos(a), 20.1 * Math.Sin(a)), Is.True, $"the arc lost its cells at {deg} degrees");
            }
        });
    }

    [Test]
    public void The_clip_is_made_once_for_the_same_lines_and_the_canvas_is_put_back()
    {
        var r = JsonDocument.Parse(Node(Script(StraightPass, Cell, """
            const canvas = { m: [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1], clips: [],
              concat(m) { this.m = mul(this.m, m.length === 9 ? [m[0],m[1],0,m[2], m[3],m[4],0,m[5], 0,0,1,0, m[6],m[7],0,m[8]] : m); },
              clipPath(p, op, aa) { this.clips.push({ op, aa, id: p.id }); } };
            clipOutsideCoverageEdges(canvas); clipOutsideCoverageEdges(canvas);
            const off = Math.max(...canvas.m.map((v, i) => Math.abs(v - (i % 5 === 0 ? 1 : 0))));
            out(JSON.stringify({ clips: canvas.clips, made, alive, off }));
            """))).RootElement;

        Assert.Multiple(() =>
        {
            Assert.That(r.GetProperty("made").GetInt32(), Is.EqualTo(1), "the path is made once for the same lines");
            Assert.That(r.GetProperty("alive").GetInt32(), Is.EqualTo(1), "only the path kept for the next frame is alive");
            var clips = r.GetProperty("clips").EnumerateArray().ToList();
            Assert.That(clips, Has.Count.EqualTo(2));
            Assert.That(clips.Select(c => c.GetProperty("op").GetString()), Is.All.EqualTo("difference"));
            Assert.That(clips.Select(c => c.GetProperty("aa").GetBoolean()), Is.All.False, "not anti-aliased");
            Assert.That(r.GetProperty("off").GetDouble(), Is.LessThan(1e-9), "the canvas's matrix is put back");
        });
    }

    [Test]
    public void The_edge_switched_off_clips_nothing()
    {
        var r = Node(Script(StraightPass, Cell, """
            const canvas = { concat() {}, clipPath() { out('clipped'); } };
            clipOutsideCoverageEdges(canvas); out('done');
            """, edgeOff: true));
        Assert.That(r, Is.EqualTo("done"));
    }

    [Test]
    public void Tilted_the_strips_are_cut_in_front_of_the_camera()
    {
        // Looking north, tilted 60 degrees, from 15 m up over (13, 10): the pass runs 10 m behind the camera, where a
        // point projects to a flipped place. Every point of the clip is a metre or more in front, and the path made
        // for the frame is deleted after it.
        double[] m = Tilted(60, 15, 340);
        var r = JsonDocument.Parse(Node(Script(StraightPass, Cell, """
            camE = 13; camN = 10;
            const canvas = { concat() {}, clipPath(p) { this.p = p; } };
            clipOutsideCoverageEdges(canvas);
            let least = Infinity, points = 0;
            for (const v of canvas.p.verbs) if (v[0] !== 'close') { least = Math.min(least, perspM[12] * (v[1] - camE) + perspM[13] * (v[2] - camN) + perspM[15]); points++; }
            clipOutsideCoverageEdges(canvas);
            out(JSON.stringify({ least, points, alive }));
            """, perspM: m))).RootElement;

        Assert.Multiple(() =>
        {
            Assert.That(r.GetProperty("points").GetInt32(), Is.GreaterThan(0), "the strips in front are clipped");
            Assert.That(r.GetProperty("least").GetDouble(), Is.GreaterThanOrEqualTo(1 - 1e-9), "no point of the clip is under a metre deep");
            Assert.That(r.GetProperty("alive").GetInt32(), Is.Zero, "the tilted frame's path is deleted");
        });
    }

    // Tilted from straight down, looking north from `height` up: w is the depth in metres (as MapDrawCostTests).
    private static double[] Tilted(double tiltDeg, double height, double focal)
    {
        double s = Math.Sin(tiltDeg * Math.PI / 180), c = Math.Cos(tiltDeg * Math.PI / 180), cx = W / 2.0, cy = H / 2.0;
        return [focal, cx * s, 0, cx * height * c,
                0, -focal * c + cy * s, 0, focal * height * s + cy * height * c,
                0, 0, 1, 0,
                0, s, 0, height * c];
    }

    // ---- The page's functions on a stand-in of CanvasKit ----

    private const int W = 400, H = 400;
    private const double Scale = 16; // px/m: from above, field (0, 0) at the picture's (40, 360)
    private static float ToX(double e) => (float)(40 + e * Scale);
    private static float ToY(double n) => (float)(360 - n * Scale);
    private static readonly SKPaint Paint = new() { Color = new SKColor(40, 160, 60), IsAntialias = false };

    private static bool Painted(SKBitmap bmp, double e, double n) => bmp.GetPixel((int)ToX(e), (int)ToY(n)).Alpha > 0;

    /// <summary>The cells drawn under the page's clip, as drawCoverageSk does (Difference, not anti-aliased).</summary>
    private static SKBitmap Draw(SKPath clip, Action<SKCanvas> cells)
    {
        var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.ClipPath(clip, SKClipOperation.Difference, antialias: false);
        cells(canvas);
        canvas.Restore();
        canvas.Flush();
        clip.Dispose();
        return bmp;
    }

    /// <summary>The page's clip path for the lines, in the picture's pixels.</summary>
    private static SKPath ClipPath(string lines, double cell)
    {
        using var doc = JsonDocument.Parse(Node(Script(lines, cell, """
            const p = makeCoverageEdgeClip(0);
            out(JSON.stringify({ fill: p.fill, verbs: p.verbs }));
            """)));
        var root = doc.RootElement;
        Assert.That(root.GetProperty("fill").GetString(), Is.EqualTo("winding"));
        var path = new SKPath { FillType = SKPathFillType.Winding };
        foreach (var v in root.GetProperty("verbs").EnumerateArray())
        {
            var k = v[0].GetString();
            if (k == "close") { path.Close(); continue; }
            float x = ToX(v[1].GetDouble()), y = ToY(v[2].GetDouble());
            if (k == "move") path.MoveTo(x, y); else path.LineTo(x, y);
        }
        return path;
    }

    private static string Script(string lines, double cell, string body, bool edgeOff = false, double[]? perspM = null)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-layers.js"));
        var half = Regex.Match(js, @"\nconst EDGE_HALF = [^\n]*\n");
        var clip = Regex.Match(js, @"\n// ---- The painted cells cut off past a live pass's edge.*?\nfunction clipOutsideCoverageEdges\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(half.Success, "EDGE_HALF in js/map-layers.js");
        Assert.That(clip.Success, "makeCoverageEdgeClip and clipOutsideCoverageEdges in js/map-layers.js");
        return string.Create(CultureInfo.InvariantCulture, $$"""
            const EDGE_OFF = {{(edgeOff ? "true" : "false")}};
            let coverageEdges = {{lines}};
            const cov = { cellSize: {{cell}} };
            let camE = 3, camN = 4;
            const perspM = {{(perspM is null ? "[16,0,0,200, 0,-16,0,200, 0,0,1,0, 0,0,0,1]" : "[" + string.Join(", ", perspM.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]")}};
            const perspMInv = {{(perspM is null ? "[1/16,0,0,-12.5, 0,-1/16,0,12.5, 0,0,1,0, 0,0,0,1]" : "invert(perspM)")}};
            function invert(m) { // Gauss-Jordan on a 4 x 4
              const a = m.slice(), r = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1];
              for (let c = 0; c < 4; c++) {
                let piv = c; for (let i = c + 1; i < 4; i++) if (Math.abs(a[i * 4 + c]) > Math.abs(a[piv * 4 + c])) piv = i;
                for (let j = 0; j < 4; j++) { [a[c * 4 + j], a[piv * 4 + j]] = [a[piv * 4 + j], a[c * 4 + j]]; [r[c * 4 + j], r[piv * 4 + j]] = [r[piv * 4 + j], r[c * 4 + j]]; }
                const d = a[c * 4 + c]; for (let j = 0; j < 4; j++) { a[c * 4 + j] /= d; r[c * 4 + j] /= d; }
                for (let i = 0; i < 4; i++) if (i !== c) { const f = a[i * 4 + c]; for (let j = 0; j < 4; j++) { a[i * 4 + j] -= f * a[c * 4 + j]; r[i * 4 + j] -= f * r[c * 4 + j]; } }
              }
              return r; }
            function mul(a, b) { const r = new Array(16).fill(0);
              for (let i = 0; i < 4; i++) for (let j = 0; j < 4; j++) for (let k = 0; k < 4; k++) r[i * 4 + j] += a[i * 4 + k] * b[k * 4 + j];
              return r; }
            let made = 0, alive = 0;
            const CK = { ClipOp: { Difference: 'difference' }, FillType: { Winding: 'winding' }, MOVE_VERB: 0, LINE_VERB: 1, CLOSE_VERB: 5,
              Path: { MakeFromCmds(c) {
                const verbs = [];
                for (let i = 0; i < c.length;) {
                  if (c[i] === 0) { verbs.push(['move', c[i + 1], c[i + 2]]); i += 3; }
                  else if (c[i] === 1) { verbs.push(['line', c[i + 1], c[i + 2]]); i += 3; }
                  else if (c[i] === 5) { verbs.push(['close']); i++; }
                  else throw new Error('verb ' + c[i]);
                }
                alive++;
                return { id: ++made, verbs, setFillType(f) { this.fill = f; }, delete() { alive--; } };
              } } };
            const out = v => process.stdout.write(String(v));

            """) + half.Value + clip.Value + "\n" + body;
    }

    [TestCase(true, TestName = "The_clip_ends_with_the_painted_cells(sharp)")]
    [TestCase(false, TestName = "The_clip_ends_with_the_painted_cells(image)")]
    public void The_clip_ends_with_the_painted_cells(bool sharp)
    {
        // The tractor, the implement and the lines are drawn after the painted cells: a clip left on the canvas
        // cut them out along every live edge of the painted area (#1209).
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-layers.js"));
        var draw = Regex.Match(js, @"\nfunction drawCoverageSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(draw.Success, "drawCoverageSk in js/map-layers.js");
        var script = $$"""
            const RENDER_DELAY = 0, COV_DRAIN_BUDGET = 1, CK = { FilterMode: {}, MipmapMode: {} };
            const performance = { now: () => 0 };
            const cov = { surface: {}, pending: [], dirty: false, skImg: {}, cellSize: 1, originE: 0, originN: 0, width: 10, height: 10 };
            function clipOutsideCoverageEdges(c) { c.clipPath('edges'); }
            function drawCoverageSharpSk() { return {{(sharp ? "true" : "false")}}; }
            function drawImageWorldSk() {}
            // A canvas's state stack, as Skia keeps it: a clip belongs to the state it was set in.
            const canvas = { stack: [null],
              getSaveCount() { return this.stack.length; },
              save() { this.stack.push(this.stack[this.stack.length - 1]); return this.stack.length - 1; },
              restoreToCount(n) { while (this.stack.length > Math.max(1, n)) this.stack.pop(); },
              clipPath(p) { this.stack[this.stack.length - 1] = p; } };
            """ + draw.Value + """
            drawCoverageSk(canvas);
            process.stdout.write(JSON.stringify({ clip: canvas.stack[canvas.stack.length - 1], depth: canvas.stack.length }));
            """;
        var r = JsonDocument.Parse(Node(script)).RootElement;

        Assert.Multiple(() =>
        {
            Assert.That(r.GetProperty("clip").ValueKind, Is.EqualTo(JsonValueKind.Null), "the clip is still on the canvas after the painted cells");
            Assert.That(r.GetProperty("depth").GetInt32(), Is.EqualTo(1), "the canvas is put back as it was");
        });
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-edge-clip-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "the repo root (AgOpenWeb.sln) above the test's folder");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
