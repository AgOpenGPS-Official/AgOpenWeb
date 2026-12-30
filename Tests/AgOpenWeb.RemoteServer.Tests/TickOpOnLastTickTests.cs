// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// <c>lastTick</c> (js/core.js) carries the Tick's <c>op</c>: the hotkeys' screens (#1246) and the steer wizard read
/// <c>lastTick.op.autoSteer</c>, which was never set, so a key opened the Steer Wizard, Vehicle Settings or the field
/// menu with AutoSteer on, the tractor standing still. The page's own code, run in node.
/// </summary>
[TestFixture]
public class TickOpOnLastTickTests
{
    [Test]
    public void LastTick_carries_the_ticks_op_so_a_key_does_not_open_a_screen_with_AutoSteer_on()
    {
        var core = File.ReadAllText(Path.Combine(WwwRoot(), "js", "core.js"));
        var input = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-input.js"));
        var set = Regex.Match(core, @"\n\s*lastTick = \{.*?\n\s*\};", RegexOptions.Singleline);
        var refused = Regex.Match(input, @"const HOTKEY_SCREENS = .*?\nfunction hotkeyScreenRefused\(action, t\) \{.*?\n\}",
            RegexOptions.Singleline);
        Assert.That(set.Success, Is.True, "core.js sets lastTick from a Tick");
        Assert.That(refused.Success, Is.True, "map-input.js has the hotkeys' screen rule");

        var output = Node($$"""
            let lastTick = null;
            const out = [];
            function onTick(t) {
            {{set.Value}}
            }
            {{refused.Value}}
            const pose = { e: 10, n: 20, heading: 0, speed: 0 };
            onTick({ pose, op: { autoSteer: true }, hostMs: 1 });
            out.push(String(lastTick.op && lastTick.op.autoSteer), hotkeyScreenRefused('SteerWizard', lastTick));
            onTick({ pose, op: { autoSteer: false }, hostMs: 2 });
            out.push(hotkeyScreenRefused('SteerWizard', lastTick));
            onTick({ pose: { ...pose, speed: 3 }, op: { autoSteer: false }, hostMs: 3 });
            out.push(hotkeyScreenRefused('FieldMenu', lastTick), hotkeyScreenRefused('AutoSteer', lastTick));
            console.log(out.join(' '));
            """.Replace("performance.now()", "0"));

        Assert.That(output.Trim(), Is.EqualTo("true true false true false"),
            "AutoSteer on standing still: refused; off: opened; driving at 10.8 km/h: refused, AutoSteer's own key never");
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-tickop-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.EqualTo(0), stderr.Result);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
