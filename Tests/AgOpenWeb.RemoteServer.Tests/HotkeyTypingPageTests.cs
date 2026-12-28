// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Text typed into the page by mistake fired the hotkeys (#1246): on the HAT unit, driving with
/// AutoSteer on, a W in it opened the steer wizard over the map and took AutoSteer off. The hotkeys
/// are single keys (cab keypads send them), so a typed sentence could also switch or move the line and
/// toggle sections. The page's hotkey code (<c>js/map-input.js</c>, from its "configured hotkeys"
/// section to the end) is run in node, with the default bindings, a clock of its own and keys pressed
/// as a keyboard sends them.
/// </summary>
[TestFixture]
public class HotkeyTypingPageTests
{
    private const string Driving = "globalThis.lastTick = { speed: 3, op: { autoSteer: true } };";   // 10.8 km/h
    private const string Parked = "globalThis.lastTick = { speed: 0, op: { autoSteer: false } };";

    [Test]
    public void A_sentence_typed_by_mistake_while_driving_changes_nothing()
    {
        Assert.That(Run(Driving + """
            type('well, the gate by the yellow pivot is cut, so we turn left at 8, then go on to 4.');
            report();
            """), Is.EqualTo("sent=[] screens=[]"));
    }

    // The simulator's keys too (seen on the HAT unit after #1249): a space is sim.stop, so every space
    // in a sentence typed by mistake stopped the simulator, and AutoSteer went off with it.
    [Test]
    public void A_sentence_typed_while_the_simulator_drives_stops_nothing_and_moves_no_view()
    {
        Assert.That(Run(Driving + """
            type('the field by the road is next, then 3 more [maybe] after lunch');
            report(); out(' view=' + cameraMode + '/' + pitch);
            """), Is.EqualTo("sent=[] screens=[] view=0/0"));
    }

    [Test]
    public void Simulator_keys_on_their_own_still_drive_it_a_held_arrow_steers_all_the_while()
    {
        Assert.That(Run(Driving + """
            key(' ', 2000); advance(1000);
            key('ArrowLeft', 1000); hold('ArrowLeft', 3); advance(1000);
            key('ArrowUp', 1000); advance(1000);
            report();
            """), Is.EqualTo("sent=[sim.stop,sim.steerLeft,sim.steerLeft,sim.steerLeft,sim.steerLeft,sim.speedUp] screens=[]"));
    }

    [Test]
    public void The_view_keys_on_their_own_still_work()
    {
        // [ and ] tilt the map (3 and F are hotkeys in the defaults: Section 3, the field menu).
        Assert.That(Run(Parked + "key(']', 2000); advance(1000); key(']', 1000); advance(1000); out('view=' + cameraMode + '/' + pitch);"),
            Is.EqualTo("view=0/0.2"));
    }

    [Test]
    public void A_doubled_letter_at_the_end_of_a_word_is_typing_too()
    {
        Assert.That(Run(Parked + "type('mutt'); report();"), Is.EqualTo("sent=[] screens=[]"));
    }

    [Test]
    public void W_on_its_own_while_driving_does_not_open_the_wizard_and_says_why()
    {
        Assert.That(Run(Driving + "key('w', 2000); advance(1000); report(); out(' hint=' + hints.length);"),
            Is.EqualTo("sent=[] screens=[] hint=1"));
    }

    [Test]
    public void W_on_its_own_parked_opens_the_wizard()
    {
        Assert.That(Run(Parked + "key('w', 2000); advance(1000); report();"), Is.EqualTo("sent=[] screens=[SteerWizard]"));
    }

    [Test]
    public void A_on_its_own_takes_AutoSteer_off_at_once()
    {
        Assert.That(Run(Driving + "key('a', 2000); report();"), Is.EqualTo("sent=[autosteer.toggle] screens=[]"),
            "the safe way waits for nothing");
    }

    [Test]
    public void A_on_its_own_turns_AutoSteer_on_once_no_other_key_follows()
    {
        Assert.That(Run(Parked + """
            key('a', 2000); out('now=' + sent.length + ' ');
            advance(1000); report();
            """), Is.EqualTo("now=0 sent=[autosteer.toggle] screens=[]"));
    }

    [Test]
    public void Keypad_presses_still_act_a_section_and_a_nudge_three_times()
    {
        Assert.That(Run(Driving + """
            key('3', 2000); advance(1000);
            key('t', 1000); key('t', 200); key('t', 200); advance(1000);
            report();
            """), Is.EqualTo("sent=[section.toggle|2,track.nudgeLeft,track.nudgeLeft,track.nudgeLeft] screens=[]"));
    }

    // From its button (Tools, AutoSteer settings) the wizard still opens while driving, but no longer
    // takes AutoSteer off without asking (#1246).
    [TestCase(true, "asked=1 opened=0 confirmed: opened=1", TestName = "The_wizard_asks_before_it_takes_AutoSteer_off")]
    [TestCase(false, "asked=0 opened=1 confirmed: opened=1", TestName = "The_wizard_opens_at_once_with_AutoSteer_off")]
    public void The_wizard_button_asks_first_while_AutoSteer_is_on(bool steering, string expected)
    {
        var wizards = File.ReadAllText(Path.Combine(WwwRoot(), "js", "wizards.js"));
        var open = System.Text.RegularExpressions.Regex.Match(wizards, @"\nfunction openSteerWizard\(\) \{.*?\n\}", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.That(open.Success, Is.True, "openSteerWizard is in js/wizards.js");
        var script = $$"""
            globalThis.lastTick = { speed: 3, op: { autoSteer: {{(steering ? "true" : "false")}} } };
            let asked = 0, opened = 0, confirm = null;
            globalThis.tr = s => s;
            globalThis.showConfirm = (title, message, onConfirm) => { asked++; confirm = onConfirm; };
            function openSteerWizardNow() { opened++; }
            {{open.Value}}
            openSteerWizard();
            const before = `asked=${asked} opened=${opened}`;
            if (confirm) confirm();
            process.stdout.write(`${before} confirmed: opened=${opened}`);
            """;
        var path = Path.Combine(Path.GetTempPath(), "aow-wizard-" + Guid.NewGuid().ToString("N") + ".js");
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
            Assert.That(stdout.Result, Is.EqualTo(expected));
        }
        finally { File.Delete(path); }
    }

    private static string Run(string body)
    {
        var script = new StringBuilder("""
            let now = 0; const timers = [];
            globalThis.performance = { now: () => now };
            globalThis.setTimeout = (fn, ms) => { const t = { at: now + ms, fn, live: true }; timers.push(t); return t; };
            globalThis.clearTimeout = t => { if (t) t.live = false; };
            function advance(ms) {
              const until = now + ms;
              for (;;) {
                const due = timers.filter(t => t.live && t.at <= until).sort((a, b) => a.at - b.at)[0];
                if (!due) break;
                now = due.at; due.live = false; due.fn();
              }
              now = until;
            }
            const sent = [], hints = [], screens = [];
            globalThis.transport = { send: c => sent.push(c) };
            globalThis.tr = s => s;
            globalThis.flashHint = h => hints.push(h);
            globalThis.iHoldControl = true;
            globalThis.cameraMode = 0; globalThis.pitch = 0;
            globalThis.DEFAULT_PITCH = 1, globalThis.PITCH_STEP = 0.1, globalThis.MAX_PITCH = 1.2;
            globalThis.satBnd = null; globalThis.abFlow = null; globalThis.hlFlow = null; globalThis.editSession = null;
            globalThis.openSteerWizard = () => screens.push('SteerWizard');
            globalThis.PointerEvent = class { constructor(type) { this.type = type; } };
            globalThis.document = {
              activeElement: null,
              getElementById: id => ({ classList: { contains: () => false }, dispatchEvent: () => screens.push(id) }),
              querySelector: () => null,
            };
            // Every keydown listener of the section, the capture ones first, as the browser calls them.
            const listeners = [];
            globalThis.addEventListener = (type, fn, capture) => { if (type === 'keydown') listeners.push({ fn, capture: !!capture }); };
            // The defaults (HotkeyConfig.Defaults).
            globalThis.appInfo = { hotkeys: [
              ['AutoSteer', 'A'], ['CycleLines', 'C'], ['FieldMenu', 'F'], ['Flag', 'G'], ['ManualSection', 'M'],
              ['AutoSection', 'N'], ['SnapPivot', 'P'], ['NudgeLeft', 'T'], ['NudgeRight', 'Y'],
              ['VehicleSettings', 'V'], ['SteerWizard', 'W'],
              ['Section1', '1'], ['Section2', '2'], ['Section3', '3'], ['Section4', '4'],
              ['Section5', '5'], ['Section6', '6'], ['Section7', '7'], ['Section8', '8'],
            ].map(([action, key]) => ({ action, key })) };

            """);
        script.AppendLine(HotkeySection());
        script.AppendLine("""
            // A key as a keyboard sends it, gapMs after the one before; held, it repeats every 50 ms.
            function press(k, repeat) {
              const e = { key: k, repeat, ctrlKey: false, metaKey: false, altKey: false, preventDefault() {} };
              for (const l of [...listeners.filter(l => l.capture), ...listeners.filter(l => !l.capture)]) l.fn(e);
            }
            function key(k, gapMs) { advance(gapMs); press(k, false); }
            function hold(k, repeats) { for (let i = 0; i < repeats; i++) { advance(50); press(k, true); } }
            // Typing at an ordinary pace (a key every 120 ms), then nothing for a second.
            function type(text) { for (const ch of text) key(ch, 120); advance(1000); }
            const out = v => process.stdout.write(String(v));
            const report = () => out(`sent=[${sent.join(',')}] screens=[${screens.join(',')}]`);
            """);
        script.AppendLine(body);
        var path = Path.Combine(Path.GetTempPath(), "aow-hotkeys-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script.ToString());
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

    /// <summary>js/map-input.js from its "map-tap capture mode" section to the end, as it is written there:
    /// every key the page acts on (the view keys, the simulator's, the configured hotkeys).</summary>
    private static string HotkeySection()
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-input.js"));
        int at = js.IndexOf("// ---- map-tap capture mode", StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThan(0), "the keyboard sections are in js/map-input.js");
        return js[at..];
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
