// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page's scripts load one after another, and handlers registered by the early ones reach into the
/// later ones (<c>js/map-input.js</c>'s gestures use <c>js/tracks.js</c>'s edit state). A press while the
/// page was still loading threw <c>ReferenceError: editDragIdx is not defined</c> (the web client
/// harness, F10, on a loaded machine). <c>js/core.js</c> now stops every press and key until
/// <c>js/frame.js</c>, the last script, says the page is loaded.
/// </summary>
[TestFixture]
public class InputWaitsForPageTests
{
    [Test]
    public void A_press_while_the_page_loads_reaches_no_handler_and_one_after_it_does()
    {
        var gate = Regex.Match(Read("js", "core.js"), @"\nlet pageLoaded = false;.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(gate.Success, Is.True, "js/core.js holds the input back until the page is loaded");
        var script = """
            const listeners = [];
            globalThis.addEventListener = (type, fn, opts) => listeners.push({ type, fn, capture: opts === true || !!(opts && opts.capture) });
            function dispatch(type) {
              const e = { type, cancelable: true, stopped: false, prevented: false,
                stopImmediatePropagation() { this.stopped = true; }, preventDefault() { this.prevented = true; } };
              for (const phase of [true, false])
                for (const l of listeners.filter(l => l.type === type && l.capture === phase)) { if (e.stopped) return e; l.fn(e); }
              return e;
            }
            """ + gate.Value + """
            // map-input.js, loaded before tracks.js: its pointerup reads tracks.js's edit state.
            addEventListener('pointerup', () => { if (editDragIdx >= 0) {} });
            addEventListener('keydown', () => { if (satBnd) {} });
            const out = [];
            for (const t of ['pointerup', 'keydown']) {
              try { const e = dispatch(t); out.push(`${t} loading: stopped=${e.stopped} prevented=${e.prevented}`); }
              catch (err) { out.push(`${t} loading: ${err.name}`); }
            }
            pageLoaded = true; // js/frame.js
            globalThis.editDragIdx = -1; globalThis.satBnd = null; // tracks.js has loaded
            for (const t of ['pointerup', 'keydown']) { const e = dispatch(t); out.push(`${t} loaded: stopped=${e.stopped}`); }
            process.stdout.write(out.join('\n'));
            """;
        Assert.That(RunNode(script), Is.EqualTo(string.Join("\n",
            "pointerup loading: stopped=true prevented=true",
            "keydown loading: stopped=true prevented=true",
            "pointerup loaded: stopped=false",
            "keydown loaded: stopped=false")));
    }

    [Test]
    public void The_gate_is_set_before_any_input_handler_and_opened_by_the_last_script()
    {
        var html = Read("index.html");
        var scripts = Regex.Matches(html, @"<script src=""/([^""]+\.js)""></script>").Select(m => m.Groups[1].Value)
            .Where(s => !s.StartsWith("vendor/", StringComparison.Ordinal)).ToList();
        int core = scripts.IndexOf("js/core.js");
        Assert.That(core, Is.GreaterThanOrEqualTo(0), "index.html loads js/core.js");
        Assert.That(scripts[^1], Is.EqualTo("js/frame.js"), "js/frame.js is the last script");

        var inputEvent = new Regex(@"addEventListener\(\s*'(pointer\w+|mouse\w+|click|dblclick|contextmenu|touch\w+|wheel|key\w+)'");
        foreach (var before in scripts.Take(core))
            Assert.That(inputEvent.IsMatch(Read(before.Split('/'))), Is.False,
                $"{before} loads before js/core.js and handles input: the gate would not cover it");

        Assert.That(Regex.IsMatch(Read("js", "frame.js"), @"(?m)^pageLoaded = true;"), Is.True,
            "js/frame.js opens the gate at its top level, with every script loaded");
    }

    private static string RunNode(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-inputgate-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([WwwRoot(), .. parts]));

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
