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
/// What three of the map's layers cost a slow screen every frame (<c>js/map-layers.js</c>, run in node on a stand-in
/// of CanvasKit that counts what is made and drawn).
/// <list type="bullet">
/// <item>The painted area's crisp edge (<c>drawCoverageEdgeSk</c>): Skia strokes an anti-aliased path through a CPU
/// mask the size of its box on the screen, so each edge line across the view cost a mask of the whole screen, and
/// a job painted live has more edge lines the longer it runs (both sides of every pass with rows skipped, every gap
/// where sections were off). It is one triangle mesh, drawn in one call with no mask, and the picture is the
/// stroke's: the mesh the page makes is drawn here in Skia beside the stroke the page drew, from above and tilted.</item>
/// <item>The coverage target (<c>drawCoverageSk</c>): while the last snapshot is held, Skia copies the whole target
/// before new cells are drawn on it (copy on write; 48 MB on a big field's 0.1 m grid), in every frame that paints.</item>
/// <item>The light bar (<c>lightbarSk</c>): its 14 cells were 56 paths made and filled in every frame.</item>
/// </list>
/// </summary>
[TestFixture]
public class MapDrawCostTests
{
    // ---- The painted area's edge ----

    [Test]
    public void Forty_edge_lines_are_one_mesh_and_no_stroke()
    {
        var lines = new StringBuilder("[");
        for (int i = 0; i < 40; i++)
            lines.Append(i == 0 ? "" : ",").Append(string.Create(CultureInfo.InvariantCulture,
                $"[{{e:-9,n:{-9 + i * 0.45}}},{{e:-3,n:{-8.8 + i * 0.45}}},{{e:3,n:{-9 + i * 0.45}}},{{e:9,n:{-8.8 + i * 0.45}}}]"));
        lines.Append(']');
        var r = Edge(TopView, lines.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(r.Strokes, Is.EqualTo(0), "no line is stroked (a CPU mask each)");
            Assert.That(r.Paths, Is.EqualTo(0), "no path is made");
            Assert.That(r.Meshes.Count, Is.EqualTo(1), "the forty lines are one mesh, drawn in one call");
            Assert.That(r.Alive, Is.EqualTo(0), "the mesh and the shader are deleted");
            Assert.That(r.Saves, Is.EqualTo(1), "the canvas is put back");
        });
    }

    [Test]
    public void A_line_wholly_off_the_screen_gives_the_mesh_nothing()
    {
        var r = Edge(TopView, "[[{e:40,n:0},{e:60,n:0}],[{e:-60,n:-30},{e:-40,n:-30}],[{e:-5,n:0},{e:5,n:0}]]");
        Assert.That(r.Meshes.Single().Rows, Is.EqualTo(Edge(TopView, "[[{e:-5,n:0},{e:5,n:0}]]").Meshes.Single().Rows),
            "the two lines off the screen add no row");
    }

    [Test]
    public void A_line_running_behind_the_camera_is_cut_in_front_of_it()
    {
        // From 30 m ahead to 40 m behind the camera, tilted: every vertex is in front of the camera and on its side
        // of the screen's horizon (a point behind it projects to a mirrored place).
        var r = Edge(Tilted, "[[{e:1,n:30},{e:1,n:10},{e:1,n:-10},{e:1,n:-40}]]");
        var mesh = r.Meshes.Single();
        double horizon = Tilted[5] / Tilted[13]; // where the ground far ahead meets the sky: a point behind the camera lands above it
        Assert.Multiple(() =>
        {
            Assert.That(mesh.Rows, Is.GreaterThan(2));
            Assert.That(mesh.Pos.All(float.IsFinite), Is.True);
            Assert.That(mesh.Pos.Where((_, i) => i % 2 == 1).Min(), Is.GreaterThan(horizon), "no vertex mirrored from behind the camera");
        });
    }

    /// <summary>
    /// The picture is the stroke's: the mesh the page makes for a straight line, an arc and a zigzag of sharp bends
    /// is drawn in Skia (the engine the page's CanvasKit is built from) as the page draws it, and so is the stroke
    /// the page drew before (0.6 m wide, butt ends, round joins: in screen pixels from above, in metres under the
    /// ground's projection tilted). Within a quarter of full strength on all but a few pixels at the joins and ends.
    /// </summary>
    [TestCase(false, TestName = "The_mesh_draws_the_picture_the_stroke_drew_from_above")]
    [TestCase(true, TestName = "The_mesh_draws_the_picture_the_stroke_drew_tilted")]
    public void The_mesh_draws_the_picture_the_stroke_drew(bool tilted)
    {
        double[][][] lines = tilted
            ? [Straight(-6, 14, 6, 14), Arc(0, 26, 7, 200, 340), [[-7, 38], [-4, 44], [-1, 38], [2, 44], [5, 38]]]
            : [Straight(-8, -9, 8, -9), Arc(0, 0, 6, 200, 340), [[-8, 3], [-5, 7], [-2, 3], [1, 7], [4, 3], [7, 7]]];
        var m = tilted ? Tilted : TopView;
        var r = Edge(m, "[" + string.Join(",", lines.Select(l => "[" + string.Join(",", l.Select(p =>
            $"{{e:{p[0].ToString("R", CultureInfo.InvariantCulture)},n:{p[1].ToString("R", CultureInfo.InvariantCulture)}}}")) + "]")) + "]");
        Assert.That(r.Meshes, Has.Count.EqualTo(1));

        using var mesh = Picture(c =>
        {
            var e = r.Meshes[0];
            var pos = Enumerable.Range(0, e.Pos.Length / 2).Select(i => new SKPoint(e.Pos[i * 2], e.Pos[i * 2 + 1])).ToArray();
            var col = e.Col.Select(v => new SKColor(v)).ToArray();
            using var v = SKVertices.CreateCopy(SKVertexMode.Triangles, pos, null, col, e.Idx.Select(i => (ushort)i).ToArray());
            using var sh = SKShader.CreateColor(Green);
            using var p = new SKPaint { Shader = sh, IsAntialias = true };
            c.DrawVertices(v, SKBlendMode.Modulate, p);
        });
        using var stroke = Picture(c =>
        {
            using var p = new SKPaint
            {
                Style = SKPaintStyle.Stroke, IsAntialias = true, Color = Green,
                StrokeCap = SKStrokeCap.Butt, StrokeJoin = SKStrokeJoin.Round,
            };
            if (tilted)
            {
                c.SetMatrix(new SKMatrix((float)m[0], (float)m[1], (float)m[3], (float)m[4], (float)m[5], (float)m[7],
                    (float)m[12], (float)m[13], (float)m[15]));
                p.StrokeWidth = 0.6f; // metres on the ground
            }
            else p.StrokeWidth = (float)(0.6 * m[0]);
            foreach (var l in lines)
            {
                using var path = new SKPath();
                for (int i = 0; i < l.Length; i++)
                {
                    var xy = tilted ? new SKPoint((float)l[i][0], (float)l[i][1]) : new SKPoint((float)(m[0] * l[i][0] + m[3]), (float)(m[5] * l[i][1] + m[7]));
                    if (i == 0) path.MoveTo(xy); else path.LineTo(xy);
                }
                c.DrawPath(path, p);
            }
        });

        int drawn = 0, off = 0; long sumMesh = 0, sumStroke = 0;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int a = mesh.GetPixel(x, y).Alpha, b = stroke.GetPixel(x, y).Alpha;
                sumMesh += a; sumStroke += b;
                if (a > 0 || b > 0) drawn++;
                if (Math.Abs(a - b) > 64) off++;
            }
        TestContext.Out.WriteLine($"drawn {drawn} px, {off} off by more than a quarter; strength {sumMesh / 255.0:F0} against {sumStroke / 255.0:F0}");
        Assert.Multiple(() =>
        {
            Assert.That(sumStroke, Is.GreaterThan(0));
            Assert.That((double)sumMesh / sumStroke, Is.EqualTo(1).Within(0.04), "as much drawn as the stroke drew");
            Assert.That(off, Is.LessThan(drawn * 0.02), "the same pixels, within a quarter of full strength");
        });
    }

    // ---- The coverage target ----

    [Test]
    public void New_cells_are_painted_with_no_snapshot_held()
    {
        Assert.That(Coverage("""
            draw();
            out('held while painting=' + held.join(',') + ' snapshots=' + snapshots + ' image=' + (cov.skImg ? 'yes' : 'no'));
            """), Is.EqualTo("held while painting=0,0 snapshots=1 image=yes"));
    }

    [Test]
    public void A_frame_with_nothing_to_paint_keeps_its_snapshot()
    {
        Assert.That(Coverage("""
            draw(); const img = cov.skImg; draw();
            out('made=' + made + ' snapshots=' + snapshots + ' same=' + (cov.skImg === img));
            """), Is.EqualTo("made=2 snapshots=1 same=true"));
    }

    // ---- The light bar ----

    /// <summary>16 cm right of the line at 5 cm a cell: three cells lit on the left (steer left), each cell a shadow,
    /// its body and two facets, drawn as all the shadows, then all the bodies, then all the facets: five paths.</summary>
    [Test]
    public void The_light_bars_fourteen_cells_are_five_paths()
    {
        Assert.That(LightBar(), Is.EqualTo(
            "made=5 alive=0 | rgba(0,0,0,0.45)x14 #1c2230x11 #ff7a3dx3 rgba(255,255,255,0.28)x14 rgba(0,0,0,0.22)x14 | lit left=3"));
    }

    // ---- The page's functions, as written in js/map-layers.js, on a stand-in of CanvasKit ----

    private const int W = 400, H = 300;
    private static readonly SKColor Green = new(40, 160, 60);

    // From above at 12.5 px/m, the camera's place in the middle of the picture (row-major 4 x 4, camera-relative).
    private static readonly double[] TopView = [12.5, 0, 0, W / 2.0, 0, -12.5, 0, H / 2.0, 0, 0, 1, 0, 0, 0, 0, 1];

    // Tilted 60 degrees from straight down, looking north from 15 m up: w is the depth in metres.
    private static readonly double[] Tilted = Pinhole(60, 15, 340);

    private static double[] Pinhole(double tiltDeg, double height, double focal)
    {
        double s = Math.Sin(tiltDeg * Math.PI / 180), c = Math.Cos(tiltDeg * Math.PI / 180), cx = W / 2.0, cy = H / 2.0;
        return [focal, cx * s, 0, cx * height * c,
                0, -focal * c + cy * s, 0, focal * height * s + cy * height * c,
                0, 0, 1, 0,
                0, s, 0, height * c];
    }

    private static double[][] Straight(double e0, double n0, double e1, double n1) =>
        Enumerable.Range(0, 9).Select(i => new[] { e0 + (e1 - e0) * i / 8, n0 + (n1 - n0) * i / 8 }).ToArray();

    private static double[][] Arc(double ce, double cn, double r, double fromDeg, double toDeg) =>
        Enumerable.Range(0, 15).Select(i =>
        {
            double a = (fromDeg + (toDeg - fromDeg) * i / 14) * Math.PI / 180;
            return new[] { ce + r * Math.Cos(a), cn + r * Math.Sin(a) };
        }).ToArray();

    private static SKBitmap Picture(Action<SKCanvas> draw)
    {
        var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        draw(canvas);
        canvas.Flush();
        return bmp;
    }

    private sealed record MeshDrawn(float[] Pos, uint[] Col, int[] Idx)
    {
        public int Rows => Pos.Length / 8;
    }

    private sealed record EdgeDrawn(int Paths, int Strokes, List<MeshDrawn> Meshes, int Alive, int Saves);

    // drawCoverageEdgeSk and its constants (from its comment to the tool footprint's) on a stand-in that keeps every
    // mesh drawn and counts the paths made and stroked.
    private static EdgeDrawn Edge(double[] perspM, string lines)
    {
        var js = MapLayersJs();
        var edge = Regex.Match(js, @"\n// Crisp worked-area edge.*?\nfunction drawCoverageEdgeSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(edge.Success, "drawCoverageEdgeSk in js/map-layers.js");
        var script = new StringBuilder($$"""
            const EDGE_OFF = false;
            let coverageEdges = {{lines}};
            let covEdgeRgb = 0x28a03c, camE = 0, camN = 0, dpr = 1, vw = {{W}}, vh = {{H}};
            const perspM = [{{string.Join(", ", perspM.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}}];
            let pxPerM = perspM[0];
            const SKP = {};
            function applyM(M, e, n) {
              const x = M[0] * e + M[1] * n + M[3], y = M[4] * e + M[5] * n + M[7], w = M[12] * e + M[13] * n + M[15];
              return [x / w, y / w];
            }
            function w2s(e, n) { return applyM(perspM, e - camE, n - camN); }
            function pw(e, n) { return perspM[12] * (e - camE) + perspM[13] * (n - camN) + perspM[15]; }
            const log = { paths: 0, strokes: 0, meshes: [], alive: 0 };
            const CK = {
              MOVE_VERB: 0, LINE_VERB: 1, CLOSE_VERB: 5,
              PaintStyle: { Stroke: 'stroke' }, StrokeCap: { Butt: 'butt' }, StrokeJoin: { Round: 'round' },
              VertexMode: { Triangles: 'triangles' }, BlendMode: { Modulate: 'modulate' }, ColorSpace: { SRGB: 'srgb' },
              Color: (r, g, b, a) => [r, g, b, a],
              Paint: class {
                setStyle() {} setAntiAlias() {} setStrokeCap() {} setStrokeJoin() {} setStrokeWidth() {}
                setColor(c) { this.color = c; } setShader(s) { this.shader = s; }
              },
              Shader: { MakeColor(c) { log.alive++; return { color: c, delete() { log.alive--; } }; } },
              Path: { MakeFromCmds(cmds) { log.paths++; log.alive++; return { delete() { log.alive--; } }; } },
              MakeVertices(mode, pos, tex, col, idx) {
                log.alive++;
                return { pos: Array.from(pos), col: Array.from(col), idx: Array.from(idx), delete() { log.alive--; } };
              },
            };
            const canvas = {
              saves: 1,
              getSaveCount() { return this.saves; }, save() { return this.saves++; }, restoreToCount(n) { this.saves = n; },
              concat() {},
              drawPath() { log.strokes++; },
              drawVertices(v) { log.meshes.push({ pos: v.pos, col: v.col, idx: v.idx }); },
            };

            """);
        script.AppendLine(edge.Value);
        script.AppendLine("""
            drawCoverageEdgeSk(canvas);
            process.stdout.write(JSON.stringify({ paths: log.paths, strokes: log.strokes, meshes: log.meshes, alive: log.alive, saves: canvas.saves }));
            """);
        using var doc = JsonDocument.Parse(Node(script.ToString()));
        var root = doc.RootElement;
        var meshes = root.GetProperty("meshes").EnumerateArray().Select(m => new MeshDrawn(
            m.GetProperty("pos").EnumerateArray().Select(v => (float)v.GetDouble()).ToArray(),
            m.GetProperty("col").EnumerateArray().Select(v => (uint)v.GetDouble()).ToArray(),
            m.GetProperty("idx").EnumerateArray().Select(v => v.GetInt32()).ToArray())).ToList();
        return new EdgeDrawn(root.GetProperty("paths").GetInt32(), root.GetProperty("strokes").GetInt32(), meshes,
            root.GetProperty("alive").GetInt32(), root.GetProperty("saves").GetInt32());
    }

    // drawCoverageSk on a GPU screen's stand-in: a snapshot of the frame before is held, two new cells are waiting.
    // `held` is how many snapshots were alive as each cell was drawn on the target.
    private static string Coverage(string body)
    {
        var draw = Regex.Match(MapLayersJs(), @"\nfunction drawCoverageSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(draw.Success, "drawCoverageSk in js/map-layers.js");
        return Node("""
            const RENDER_DELAY = 0, COV_DRAIN_BUDGET = 1000, COV_REBUILD_MS = 0;
            let covCells = 0, covEdgeRgb = 0, snapshots = 0, made = 0;
            const held = [];
            function drawCoverageSharpSk() { return true; }
            function drawImageWorldSk() {}
            function clipOutsideCoverageEdges() {}
            const CK = { Color: () => 0, XYWHRect: (x, y, w, h) => [x, y, w, h] };
            const snapshot = () => { snapshots++; made++; return { delete() { snapshots--; } }; };
            const target = { drawRect() { held.push(snapshots); } };
            const cov = { width: 50, height: 10, cellSize: 0.25, originE: 0, originN: 0, dirty: false,
              covPaint: { setColor() {} }, surface: { getCanvas: () => target, flush() {}, makeImageSnapshot: snapshot },
              pending: [{ cells: new Int32Array([1, 1, 0xff28a03c | 0, 2, 1, 0xff28a03c | 0]), stride: 3, t: 0 }] };
            cov.skImg = snapshot(); // the frame before's
            const draw = () => drawCoverageSk({ getSaveCount: () => 1, save: () => 1, restoreToCount() {} });
            const out = v => process.stdout.write(String(v));

            """ + draw.Value + "\n" + body);
    }

    // lightbarSk and its cell function (up to the steer bar's), 16 cm right of the line: each path drawn as its colour
    // and how many cells (closed outlines) it holds, consecutive draws of one colour summed.
    private static string LightBar()
    {
        var bar = Regex.Match(MapLayersJs(), @"\nfunction lightbarSk\(canvas\) \{.*?\n(?=// Steer bar)", RegexOptions.Singleline);
        Assert.That(bar.Success, "lightbarSk in js/map-layers.js");
        return Node("""
            const tick = { guidanceActive: true, crossTrackError: 0.16 };
            const config = { autosteer: { guidanceBarOn: true, lightbarEnabled: true, steerBarEnabled: false, cmPerPixel: 5 } };
            const tramLightsEl = { classList: { contains: () => false } };
            const LB_TRAM_W = 0, hudK = 1, lbHalfW = 40, vw = 1200, lbCy = 30;
            function steerBarSk() {}
            function ckColor(c) { return c; }
            let made = 0, alive = 0;
            const SKP = { lbFill: { setColor(c) { this.c = c; } } };
            const CK = { MOVE_VERB: 0, LINE_VERB: 1, CLOSE_VERB: 5,
              Path: { MakeFromCmds(cmds) { made++; alive++; return { cmds: Array.from(cmds), delete() { alive--; } }; } } };
            const drawn = []; let litLeft = 0;
            const canvas = { drawPath(path, paint) {
              const c = path.cmds; let cells = 0;
              for (let i = 0; i < c.length;) {
                if (c[i] === CK.MOVE_VERB) { cells++; if (paint.c === '#ff7a3d' && c[i + 1] < vw / 2) litLeft++; i += 3; }
                else if (c[i] === CK.LINE_VERB) i += 3; else i++;
              }
              const last = drawn[drawn.length - 1];
              if (last && last.c === paint.c) last.n += cells; else drawn.push({ c: paint.c, n: cells });
            } };

            """ + bar.Value + """

            lightbarSk(canvas);
            process.stdout.write('made=' + made + ' alive=' + alive + ' | ' + drawn.map(d => d.c + 'x' + d.n).join(' ') + ' | lit left=' + litLeft);
            """);
    }

    private static string MapLayersJs() => File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-layers.js"));

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-map-draw-cost-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "the repo root (AgOpenWeb.sln) above the test's folder");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
