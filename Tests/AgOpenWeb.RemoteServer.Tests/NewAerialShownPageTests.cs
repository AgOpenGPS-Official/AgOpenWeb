// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A field's new aerial image took the old one's place on the map only in name (#1378): a frame drawn while it loaded
/// copied the old image for the GPU as the new one, and stretched it over the new one's ground. The page's own code
/// (<c>onScene</c> in <c>js/core.js</c>, <c>drawImagerySk</c> in <c>js/map-draw.js</c>) is run in node, with images that
/// arrive when told.
/// </summary>
[TestFixture]
public class NewAerialShownPageTests
{
    [Test]
    public void The_old_image_stays_in_its_place_until_the_new_one_is_here()
    {
        Assert.That(Run("scene(1, 100); draw(); load(1); draw(); scene(2, 300); draw(); load(2); draw(); draw();"),
            Is.EqualTo("nothing, v1 over 100 m, v1 over 100 m, v2 over 300 m, v2 over 300 m"));
    }

    [Test]
    public void One_that_arrives_after_a_newer_one_is_not_shown()
    {
        Assert.That(Run("scene(1, 100); scene(2, 300); load(2); load(1); draw();"), Is.EqualTo("v2 over 300 m"));
    }

    [Test]
    public void One_that_arrives_after_the_field_was_closed_is_not_shown()
    {
        Assert.That(Run("scene(1, 100); scene(0); load(1); draw(); scene(1, 100); load(1); draw();"), Is.EqualTo("nothing, v1 over 100 m"));
    }

    [Test]
    public void One_that_cannot_be_loaded_leaves_no_other_in_its_place()
    {
        Assert.That(Run("scene(1, 100); load(1); scene(2, 300); fail(2); draw();"), Is.EqualTo("nothing"));
    }

    private static string Run(string body)
    {
        string core = Js("core.js"), draw = Js("map-draw.js");
        return Node("""
            const asked = [], drawn = []; let config = null, shown = null;
            globalThis.Image = class { constructor() { this.naturalWidth = 10; asked.push(this); } };
            const CK = { MakeImageFromCanvasImageSource: img => ({ of: img.src, delete() {} }), FilterMode: {} };
            const drawImageWorldSk = (c, img, minE, minN, maxE) => { shown = img.of.replace(/^.*v=/, 'v') + ' over ' + (maxE - minE) + ' m'; };
            """ + "\n" + Between(core, "let imageryRect", "let imageryVer") + Between(core, "let imageryVer", "\n")
            + "\nfunction onScene(s) {\n" + Between(core, "    // Background imagery: (re)load", "    if (saPanel") + "}\n"
            + Between(draw, "let skImagery", "// Draw a north-up image") + """
            const scene = (version, size) => onScene({ imagery: version ? { version, minE: 0, minN: 0, maxE: size, maxN: size } : null });
            const last = v => asked.filter(i => i.src.endsWith('v=' + v)).pop();
            const load = v => last(v).onload(), fail = v => { const i = last(v); if (i.onerror) i.onerror(); };
            const draw = () => { shown = 'nothing'; drawImagerySk(null); drawn.push(shown); };
            """ + "\n" + body + "\nconsole.log(drawn.join(', '));");
    }

    private static string Between(string text, string from, string to)
    {
        int a = text.IndexOf(from, StringComparison.Ordinal);
        int b = a < 0 ? -1 : text.IndexOf(to, a, StringComparison.Ordinal);
        Assert.That(b, Is.GreaterThan(a), $"the page's code from \"{from}\" to \"{to}\"");
        return text[a..b];
    }

    private static string Node(string script)
    {
        string path = Path.Combine(Path.GetTempPath(), $"agow-page-{Guid.NewGuid():N}.js");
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
            return stdout.Result.Trim();
        }
        finally { File.Delete(path); }
    }

    private static string Js(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", file));
    }
}
