// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Every button that zeroes a calibration asks first, on a click. Zero Roll, Zero Now, Zero WAS and Remove Offset acted as
/// the finger came down: one that scrolled the panel or slipped at 7 km/h took the roll or the wheel angle of that moment as
/// the zero, with nothing said. The page's own handlers are pressed in node: a touch alone, then a tap, then Confirm.
/// </summary>
[TestFixture]
public class ZeroButtonsAskFirstTests
{
    private const string Page = """
        const out = [], on = {}, sent = [];
        const node = id => ({ addEventListener: (kind, f) => { (on[id] ??= {})[kind] = f; } });
        const document = { getElementById: node };
        const transport = { send: c => sent.push(c) }, rnSend = c => sent.push(c), cfgSend = (k, v) => sent.push(k + '=' + v);
        const cfgGet = key => key === 'roll.rollZero' ? -2.124 : undefined;
        const tr = (text, v) => text.replace(/\{(\w+)\}/g, (_, k) => v[k]);
        let iHoldControl = true, tick = { roll: 5.31 }, yes = null;
        let statusBar = { actualSteerAngle: 3.42 };
        const showConfirm = (title, text, ok) => { out.push('  ' + title + ' ' + text); yes = ok; };
        const told = () => sent.splice(0).join() || 'nothing';
        // a finger that rests on the button, or scrolls by it: a touch and no click; then a tap, then the question's Confirm
        function press(id, target) {
          yes = null;
          const e = { stopPropagation() {}, preventDefault() {}, target };
          out.push(id);
          if (on[id].pointerdown) on[id].pointerdown(e);
          out.push('  touch: ' + told());
          if (on[id].click) on[id].click(e);
          out.push('  tap: ' + told());
          if (yes) { yes(); out.push('  confirmed: ' + told()); }
        }

        """;

    [Test]
    public void Zero_WAS_asks_first_with_the_angle_it_takes_as_straight()
    {
        string js = Js("config-panels.js");
        string run = Node(Page + Function(js, "askZeroWas") + Wiring(js, "as-zerowas") + """

            press('as-zerowas');
            iHoldControl = false;
            press('as-zerowas');
            process.stdout.write(out.join('\n'));
            """);
        Assert.That(run, Is.EqualTo("""
            as-zerowas
              touch: nothing
              Zero the wheel angle sensor? Only with the front wheels straight ahead: the angle they read now, 3.4°, becomes 0°.
              tap: nothing
              confirmed: autosteer.zeroWas
            as-zerowas
              touch: nothing
              tap: nothing
            """.Replace("\r\n", "\n")));
    }

    [Test]
    public void Remove_Offset_asks_first_with_the_zero_it_would_lose()
    {
        string run = Node(Page + Wiring(Js("settings-panels.js"), "vc-rollremove") + """

            press('vc-rollremove');
            process.stdout.write(out.join('\n'));
            """);
        Assert.That(run, Is.EqualTo("""
            vc-rollremove
              touch: nothing
              Remove the tractor's roll zero? The zero goes from -2.12° back to 0°, as if it had never been measured.
              tap: nothing
              confirmed: roll.setZero=1
            """.Replace("\r\n", "\n")));
    }

    [Test]
    public void Zero_Roll_and_Zero_Now_ask_first_with_the_zero_before_and_after()
    {
        string run = Node(Page + Function(Js("left-nav.js"), "askRollZero") + Wiring(Js("left-nav.js"), "rc-zero") + "\n"
            + Wiring(Js("settings-panels.js"), "vc-rollzero") + """

            press('rc-zero');
            press('vc-rollzero');
            process.stdout.write(out.join('\n'));
            """);
        const string asks = """

              touch: nothing
              Zero the tractor's roll? Only with the tractor standing still on level ground: the roll it reads now becomes level. The zero goes from -2.12° to about 3.2°.
              tap: nothing
              confirmed: roll.zeroCalibrate
            """;
        Assert.That(run, Is.EqualTo(("rc-zero" + asks + "\nvc-rollzero" + asks).Replace("\r\n", "\n")));
    }

    [Test]
    public void The_steer_wizards_zeros_ask_first_and_its_other_buttons_still_act_at_a_touch()
    {
        string js = Js("wizards.js");
        string run = Node(Page + """
            const wzContent = node('wizard'), button = act => ({ closest: () => ({ dataset: { act } }) });

            """ + Function(Js("left-nav.js"), "askRollZero") + Function(Js("config-panels.js"), "askZeroWas")
            + Slice(js, "const WZ_ASKED = ", "\n});\n") + Slice(js, "wzContent.addEventListener('pointerdown'", "\n});\n") + """

            for (const act of ['ZeroRoll', 'ZeroWas', 'StartTest']) press('wizard', button(act));
            iHoldControl = false;
            press('wizard', button('ZeroRoll'));
            process.stdout.write(out.join('\n'));
            """);
        Assert.That(run, Is.EqualTo("""
            wizard
              touch: nothing
              Zero the tractor's roll? Only with the tractor standing still on level ground: the roll it reads now becomes level. The zero goes from -2.12° to about 3.2°.
              tap: nothing
              confirmed: wizard.action|ZeroRoll
            wizard
              touch: nothing
              Zero the wheel angle sensor? Only with the front wheels straight ahead: the angle they read now, 3.4°, becomes 0°.
              tap: nothing
              confirmed: wizard.action|ZeroWas
            wizard
              touch: wizard.action|StartTest
              tap: nothing
            wizard
              touch: nothing
              tap: nothing
            """.Replace("\r\n", "\n")));
    }

    [Test]
    public void No_button_of_the_page_sends_a_zero_at_a_touch()
    {
        // data-cmd and data-key buttons act on pointerdown (wireCfgControls and the panels' own loops)
        string html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var atATouch = Regex.Matches(html, "data-(cmd|key)=\"(autosteer\\.zeroWas|roll\\.setZero|roll\\.zeroCalibrate)\"");
        Assert.That(atATouch.Select(m => m.Value), Is.Empty);
    }

    private static string Js(string file) => File.ReadAllText(Path.Combine(WwwRoot(), "js", file)).Replace("\r\n", "\n");

    /// <summary>The statement that wires the button, over one line or up to its closing "});".</summary>
    private static string Wiring(string js, string id)
    {
        string start = $"document.getElementById('{id}').addEventListener(";
        string? line = js.Split('\n').FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal));
        Assert.That(line, Is.Not.Null, $"{id} has no handler of its own");
        return line!.EndsWith('{') ? Slice(js, start, "\n});\n") : line;
    }

    private static string Function(string js, string name) => Slice(js, $"function {name}(", "\n}\n");

    /// <summary>From <paramref name="start"/> to <paramref name="end"/>; nothing where the page has no such code, so a button
    /// that acts at a touch again is told by what it sends.</summary>
    private static string Slice(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        return from < 0 ? "" : text[from..(text.IndexOf(end, from, StringComparison.Ordinal) + end.Length)];
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-zeroasks-" + Guid.NewGuid().ToString("N") + ".js");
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
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
