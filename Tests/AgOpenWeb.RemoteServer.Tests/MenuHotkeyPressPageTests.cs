// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The hotkeys of the field menu and the vehicle settings press the menu's button themselves. The filter for a touch
/// screen's ghost presses (#465) took that for a pointer that went down and never came up, and dropped every second
/// one (#1377). The filter and the hotkeys (<c>js/map-input.js</c>) are run in node, on a window and buttons that pass an event
/// as a browser does.
/// </summary>
[TestFixture]
public class MenuHotkeyPressPageTests
{
    [Test]
    public void Each_press_of_a_menu_hotkey_reaches_the_menu()
    {
        Assert.That(Run("""
            for (const k of ['FieldMenu', 'FieldMenu', 'FieldMenu', 'VehicleSettings', 'VehicleSettings']) HOTKEY_UI[k]();
            """), Is.EqualTo("ln-fieldops,ln-fieldops,ln-fieldops,ln-vehicle,ln-vehicle"));
    }

    [Test]
    public void A_second_press_of_a_finger_that_is_still_down_is_dropped_as_before()
    {
        Assert.That(Run("""
            finger('ln-fieldops', 'pointerdown', 7); finger('ln-fieldops', 'pointerdown', 7);
            finger('ln-vehicle', 'pointerdown', 8); finger('ln-vehicle', 'pointerup', 8); finger('ln-vehicle', 'pointerdown', 8);
            """), Is.EqualTo("ln-fieldops,ln-vehicle,ln-vehicle"));
    }

    private static string Run(string body)
    {
        string input = Js("map-input.js");
        return Node("""
            const win = [], pressed = [];
            globalThis.addEventListener = (type, fn) => win.push({ type, fn });
            globalThis.PointerEvent = class { constructor(type) { this.type = type; this.pointerId = 0; this.pointerType = ''; this.isTrusted = false; } };
            function deliver(id, e) {
              let stopped = false;
              Object.assign(e, { timeStamp: 5000, clientX: 0, clientY: 0, target: { closest: () => null },
                preventDefault() {}, stopImmediatePropagation() { stopped = true; } });
              for (const l of win) if (l.type === e.type && !stopped) l.fn(e);
              if (!stopped && e.type === 'pointerdown') pressed.push(id);
            }
            globalThis.document = { getElementById: id => ({ dispatchEvent: e => deliver(id, e) }) };
            const finger = (id, type, pointerId) => deliver(id, { type, pointerId, pointerType: 'touch', isTrusted: true });
            """ + "\n" + Between(input, "const GHOST_PRESS_MS", "// A tap on the vehicle resets")
            + Between(input, "const HOTKEY_UI", "// Case-insensitive") + body + "\nconsole.log(pressed.join(','));");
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
