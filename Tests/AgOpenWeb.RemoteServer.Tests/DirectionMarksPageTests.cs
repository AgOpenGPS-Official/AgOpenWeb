// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Coverage;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The worked area's direction markers on the page (#1304): the host's frames (<c>WireCodec.EncodeDirectionMarks</c>)
/// read by the page's own code (<c>transport.js</c>), kept (<c>js/core.js</c>) and drawn (<c>drawDirectionMarksSk</c>
/// in <c>js/map-layers.js</c>), run in node on a stand-in of CanvasKit that keeps what is drawn.
/// </summary>
[TestFixture]
public class DirectionMarksPageTests
{
    private const int W = 400, H = 300;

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

    private const uint Green = 0x28A03C;
    private const uint Base = 0x96D75FC3; // the opposite of the green, alpha 150 of 255
    private const uint Tip = 0xFFD9D9FF;

    private static DirectionMark Mark(double e, double n, double headingDeg, double width = 10, uint rgb = Green) =>
        new((float)e, (float)n, (float)(headingDeg * Math.PI / 180), (float)width, rgb);

    [Test]
    public void A_marks_sides_are_faded_by_half_a_pixel_each_way()
    {
        // A mesh has no anti-aliasing: with hard sides a mark's edge jumps a whole pixel as the map moves, and
        // the marks shimmer (seen in the app on 2026-12-31).
        var mesh = Draw(TopView, true, (0, [Mark(0, 0, 0)])).Meshes.Single();
        // The base is level at y = 150: inside it is half a pixel up, outside half a pixel down.
        Assert.That(mesh.Pos[1], Is.EqualTo(149.5).Within(0.01));
        Assert.That(mesh.Pos[7], Is.EqualTo(150.5).Within(0.01));
    }

    [Test]
    public void A_mark_is_a_triangle_across_the_strips_middle_that_points_the_way_driven()
    {
        // A strip 10 m wide driven north through the middle of the picture, and one driven east above it.
        var d = Draw(TopView, true, (0, [Mark(0, 0, 0), Mark(0, 8, 90)]));
        var mesh = d.Meshes.Single();
        Assert.Multiple(() =>
        {
            // The base 1.3 m each side of the middle (16.25 px), the tip 3.9 m on (48.75 px). Each corner is
            // there twice: a little inside its true place in its colour, a little outside it see-through.
            double[] north = [183.75, 150, 216.25, 150, 200, 101.25], east = [200, 33.75, 200, 66.25, 248.75, 50];
            Assert.That(mesh.Pos.Take(6), Is.EqualTo(north).Within(2.0), "north, inside");
            Assert.That(mesh.Pos.Skip(6).Take(6), Is.EqualTo(north).Within(2.0), "north, outside");
            for (int i = 0; i < 6; i++)
                Assert.That((mesh.Pos[i] + mesh.Pos[i + 6]) / 2, Is.EqualTo(north[i]).Within(0.01), "the fade is across the true side");
            // Driven east: the base's left end is to the north (up), its tip to the east.
            Assert.That(mesh.Pos.Skip(12).Take(6), Is.EqualTo(east).Within(2.0), "east");
            Assert.That(mesh.Col.Take(6), Is.EqualTo(new[] { Base, Base, Tip, Base & 0xFFFFFF, Base & 0xFFFFFF, Tip & 0xFFFFFF }));
            // The triangle itself and a band of two triangles along each side.
            Assert.That(mesh.Idx.Take(21), Is.EqualTo(new[] { 0, 1, 2, 0, 1, 3, 1, 4, 3, 1, 2, 4, 2, 5, 4, 2, 0, 5, 0, 3, 5 }));
            Assert.That(mesh.Idx.Skip(21).Take(3), Is.EqualTo(new[] { 6, 7, 8 }), "the second mark's own corners");
            Assert.That(d.Alive, Is.EqualTo(0), "the mesh is deleted");
            Assert.That(d.Paths, Is.EqualTo(0), "no path is made (a mask the size of the screen)");
        });
    }

    [Test]
    public void All_the_marks_on_the_screen_are_one_mesh()
    {
        var marks = Enumerable.Range(0, 600).Select(i => Mark(-14 + i % 30, -10 + i / 30, 0, width: 2)).ToArray();
        var d = Draw(TopView, true, (0, marks));
        Assert.That(d.Meshes, Has.Count.EqualTo(1));
        Assert.That(d.Meshes[0].Pos.Length / 12, Is.EqualTo(600));
    }

    [Test]
    public void With_the_switch_off_none_is_drawn()
    {
        Assert.That(Draw(TopView, false, (0, [Mark(0, 0, 0)])).Meshes, Is.Empty);
    }

    [Test]
    public void Marks_off_the_screen_and_marks_too_small_to_see_are_left_out()
    {
        var d = Draw(TopView, true, (0, [
            Mark(0, 0, 0),              // seen
            Mark(40, 0, 0),             // 500 px right of the middle
            Mark(0, -30, 0),            // below
            Mark(5, 5, 0, width: 0.5),  // its base 1.6 px across
        ]));
        Assert.That(d.Meshes.Single().Pos.Length / 12, Is.EqualTo(1));
    }

    [Test]
    public void A_mark_behind_the_camera_is_left_out()
    {
        // Tilted, looking north: 40 m south of the camera's place is behind it.
        var d = Draw(Tilted, true, (0, [Mark(0, 20, 0), Mark(0, -40, 0)]));
        var mesh = d.Meshes.Single();
        Assert.That(mesh.Pos.Length / 12, Is.EqualTo(1));
        Assert.That(mesh.Pos, Is.All.InRange(-1000.0, 1000.0));
        Assert.That(mesh.Pos[5], Is.LessThan(mesh.Pos[1]), "the tip is further up the screen than the base: north");
    }

    [Test]
    public void Later_frames_add_marks_and_a_frame_seen_twice_adds_nothing()
    {
        // The seed has three marks; the loop's next frame starts at the third again and brings a fourth.
        var d = Draw(TopView, true,
            (0, [Mark(-10, 0, 0), Mark(-5, 0, 0), Mark(0, 0, 0)]),
            (2, [Mark(0, 0, 0), Mark(5, 0, 0)]),
            (2, [Mark(0, 0, 0), Mark(5, 0, 0)]));
        Assert.That(d.Kept, Is.EqualTo(4));
        Assert.That(d.Meshes.Single().Pos.Length / 12, Is.EqualTo(4));
    }

    [Test]
    public void A_frame_from_the_start_replaces_the_marks()
    {
        // The worked area was cleared, or another job's opened.
        Assert.That(Draw(TopView, true, (0, [Mark(-10, 0, 0), Mark(-5, 0, 0)]), (0, [])).Kept, Is.EqualTo(0));
        Assert.That(Draw(TopView, true, (0, [Mark(-10, 0, 0), Mark(-5, 0, 0)]), (0, [Mark(3, 3, 0)])).Kept, Is.EqualTo(1));
    }

    [Test]
    public void The_draw_runs_after_the_worked_area_in_every_frame()
    {
        string frame = File.ReadAllText(Path.Combine(WwwRoot(), "js", "frame.js"));
        int coverage = frame.IndexOf("drawCoverageSk(canvas)", StringComparison.Ordinal);
        int marks = frame.IndexOf("drawDirectionMarksSk(canvas)", StringComparison.Ordinal);
        int grid = frame.IndexOf("drawGridSk(canvas)", StringComparison.Ordinal);
        Assert.That(coverage, Is.GreaterThan(0));
        Assert.That(marks, Is.GreaterThan(coverage).And.LessThan(grid), "over the worked area, under the lines");
    }

    [Test]
    public void The_switch_is_in_screen_and_alerts_and_the_page_reads_it_from_the_config()
    {
        string html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        string transport = File.ReadAllText(Path.Combine(WwwRoot(), "transport.js"));
        // The button's key ends in the name the page's config has (js/settings-panels.js shows it on from that).
        Assert.That(html, Does.Contain("data-key=\"display.directionMarkersVisible\""));
        Assert.That(transport, Does.Match(@"imageryVisible: !!u8\(\),\s*directionMarkersVisible: !!u8\(\),"),
            "read where WireCodec.EncodeConfig writes it: after the imagery switch");
    }

    // ---- the page's own code in node ----

    private sealed record Mesh(double[] Pos, uint[] Col, int[] Idx);
    private sealed record Drawn(List<Mesh> Meshes, int Kept, int Alive, int Paths);

    private static Drawn Draw(double[] perspM, bool on, params (int From, DirectionMark[] Marks)[] frames)
    {
        string layers = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-layers.js"));
        string core = File.ReadAllText(Path.Combine(WwwRoot(), "js", "core.js"));
        string transport = File.ReadAllText(Path.Combine(WwwRoot(), "transport.js"));
        var draw = Regex.Match(layers, @"\n// Direction markers \(#1304\).*?\nfunction drawDirectionMarksSk\(canvas\) \{.*?\n\}\n", RegexOptions.Singleline);
        var keep = Regex.Match(core, @"\n  onDirectionMarks\(from, marks\) \{.*?\n  \},\n", RegexOptions.Singleline);
        var read = Regex.Match(transport, @"case TYPE\.DIRECTION_MARKS: \{(.*?)\n          break;", RegexOptions.Singleline);
        Assert.That(draw.Success, "drawDirectionMarksSk in js/map-layers.js");
        Assert.That(keep.Success, "onDirectionMarks in js/core.js");
        Assert.That(read.Success, "the DIRECTION_MARKS frame in transport.js");

        string hex = string.Join(", ", frames.Select(f => "'" + Convert.ToHexString(WireCodec.EncodeDirectionMarks(f.From, f.Marks)) + "'"));
        string script = $$"""
            let dirMarks = [];
            const config = { display: { directionMarkersVisible: {{(on ? "true" : "false")}} } };
            let camE = 0, camN = 0, dpr = 1, vw = {{W}}, vh = {{H}};
            const perspM = [{{string.Join(", ", perspM.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}}];
            const SKP = {};
            const log = { meshes: [], alive: 0, paths: 0 };
            const CK = {
              VertexMode: { Triangles: 'triangles' }, BlendMode: { Dst: 'dst' },
              Paint: class {},
              Path: { MakeFromCmds() { log.paths++; return { delete() {} }; } },
              MakeVertices(mode, pos, tex, col, idx) {
                log.alive++;
                return { pos: Array.from(pos), col: Array.from(col), idx: Array.from(idx), delete() { log.alive--; } };
              },
            };
            const canvas = { drawVertices(v, mode) { log.meshes.push({ pos: v.pos, col: v.col, idx: v.idx }); }, drawPath() { log.paths++; } };
            const handlers = {
            {{keep.Value}}
            };
            function frame(buffer) {
              const dv = new DataView(buffer);
              let o = 1;
              const i32 = () => { const v = dv.getInt32(o, true); o += 4; return v; };
              const f32 = () => { const v = dv.getFloat32(o, true); o += 4; return v; };
              {{read.Groups[1].Value}}
            }
            for (const h of [{{hex}}]) {
              const b = Uint8Array.from(h.match(/../g).map(x => parseInt(x, 16)));
              if (b[0] !== {{WireCodec.DirectionMarks}}) throw new Error('not a direction marks frame');
              frame(b.buffer);
            }
            {{draw.Value}}
            drawDirectionMarksSk(canvas);
            process.stdout.write(JSON.stringify({ meshes: log.meshes, kept: dirMarks.length / 6, alive: log.alive, paths: log.paths }));
            """;
        using var doc = JsonDocument.Parse(Node(script));
        var root = doc.RootElement;
        var meshes = root.GetProperty("meshes").EnumerateArray().Select(m => new Mesh(
            m.GetProperty("pos").EnumerateArray().Select(v => v.GetDouble()).ToArray(),
            m.GetProperty("col").EnumerateArray().Select(v => (uint)v.GetDouble()).ToArray(),
            m.GetProperty("idx").EnumerateArray().Select(v => v.GetInt32()).ToArray())).ToList();
        return new Drawn(meshes, root.GetProperty("kept").GetInt32(), root.GetProperty("alive").GetInt32(),
            root.GetProperty("paths").GetInt32());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-direction-marks-" + Guid.NewGuid().ToString("N") + ".js");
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
