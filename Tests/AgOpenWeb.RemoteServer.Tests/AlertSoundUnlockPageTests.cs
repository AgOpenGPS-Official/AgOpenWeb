// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The alert sounds are unlocked by the operator's first tap or key anywhere on the page. A browser
/// plays sound only after a gesture, so <c>Sounds</c> (<c>js/alerts.js</c>) waits for the first
/// <c>pointerdown</c> or <c>keydown</c> on the window. It listened in the bubble phase, and the
/// buttons an operator taps first stop <c>pointerdown</c> on its way up so the map does not pan
/// (the AutoSteer, section and U-turn buttons, <c>rnRoot</c> in <c>js/control.js</c>; the menus; the
/// host prompt): a first tap there never reached the window, and the alerts stayed silent until the
/// map itself was tapped or a key pressed. The <c>Sounds</c> module is run in node, on a window and a
/// button that pass an event down and up as a browser does.
/// </summary>
[TestFixture]
public class AlertSoundUnlockPageTests
{
    [Test]
    public void The_buttons_tapped_first_stop_pointerdown_before_it_reaches_the_window()
    {
        // Why the unlock can't wait for the event to bubble up: these never let it.
        Assert.Multiple(() =>
        {
            Assert.That(Js("control.js"), Does.Contain("rnRoot.addEventListener('pointerdown', e => e.stopPropagation());"),
                "the AutoSteer, section and U-turn buttons");
            Assert.That(Js("alerts.js"), Does.Contain("HP.root.addEventListener('pointerdown', e => e.stopPropagation());"),
                "the host prompt");
        });
    }

    [TestCase("dispatch(button, 'pointerdown');", TestName = "The_first_tap_on_a_button_that_stops_it_unlocks_the_sounds")]
    [TestCase("dispatch(map, 'pointerdown');", TestName = "The_first_tap_on_the_map_unlocks_the_sounds")]
    [TestCase("dispatch(window, 'keydown');", TestName = "The_first_key_unlocks_the_sounds")]
    public void The_first_gesture_unlocks_the_sounds_and_the_listeners_are_taken_off(string gesture)
    {
        // Unlocked: the audio context resumed once and every sound primed (played muted), and nothing is
        // left listening on the window (a listener added with capture is taken off only by a remove with
        // capture too).
        Assert.That(Run(gesture + " report();"), Is.EqualTo("resumed=1 primed=all listening=0"));
    }

    [Test]
    public void Nothing_more_is_done_after_the_first_gesture()
    {
        Assert.That(Run("""
            dispatch(button, 'pointerdown');
            const primedOnce = log.primed;
            dispatch(button, 'pointerdown'); dispatch(map, 'pointerdown'); dispatch(window, 'keydown');
            report(); out(' again=' + (log.primed - primedOnce));
            """), Is.EqualTo("resumed=1 primed=all listening=0 again=0"));
    }

    private static string Run(string body)
    {
        var script = new StringBuilder("""
            const log = { resumed: 0, primed: 0 };
            const audios = [];
            // An event target as the DOM keeps one: a listener is one type, function and phase, a
            // capture flag given as true or as { capture: true }.
            const phase = o => typeof o === 'boolean' ? o : !!(o && o.capture);
            function target(parent) {
              return {
                parent, listeners: [],
                addEventListener(type, fn, o) {
                  const capture = phase(o);
                  if (!this.listeners.some(l => l.type === type && l.fn === fn && l.capture === capture))
                    this.listeners.push({ type, fn, capture });
                },
                removeEventListener(type, fn, o) {
                  const capture = phase(o);
                  this.listeners = this.listeners.filter(l => !(l.type === type && l.fn === fn && l.capture === capture));
                },
              };
            }
            // An event passed as a browser passes it: down from the window to the target (capture), at the
            // target, then back up (bubble); stopPropagation ends it after the listeners of the node it is on.
            function dispatch(t, type) {
              const path = [];
              for (let n = t; n; n = n.parent) path.unshift(n);
              let stopped = false;
              const ev = { type, stopPropagation() { stopped = true; } };
              const fire = (n, which) => { for (const l of n.listeners.slice()) if (l.type === type && which(l)) l.fn(ev); };
              const above = path.slice(0, -1);
              for (const n of above) { fire(n, l => l.capture); if (stopped) return; }
              fire(t, () => true); if (stopped) return;
              for (const n of above.reverse()) { fire(n, l => !l.capture); if (stopped) return; }
            }
            globalThis.window = target(null);
            window.AudioContext = class {
              constructor() { this.state = 'suspended'; }
              resume() { log.resumed++; this.state = 'running'; return Promise.resolve(); }
              decodeAudioData() { return new Promise(() => {}); }
            };
            globalThis.fetch = () => new Promise(() => {});
            globalThis.Audio = class {
              constructor(src) { this.src = src; this.muted = false; audios.push(this); }
              play() { if (this.muted) log.primed++; return new Promise(() => {}); }
              pause() {}
            };
            // The map lets a tap through; the AutoSteer, section and U-turn buttons stop it (rnRoot).
            const map = target(window);
            const button = target(window);
            button.addEventListener('pointerdown', e => e.stopPropagation());

            """);
        script.AppendLine(SoundsModule());
        script.AppendLine("""
            const out = v => process.stdout.write(String(v));
            const report = () => out(`resumed=${log.resumed} primed=${audios.length > 0 && log.primed === audios.length ? 'all' : log.primed} listening=${window.listeners.length}`);
            """);
        script.AppendLine(body);
        var path = Path.Combine(Path.GetTempPath(), "aow-sounds-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script.ToString());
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

    /// <summary>The <c>Sounds</c> module of <c>js/alerts.js</c>, as it is written there.</summary>
    private static string SoundsModule()
    {
        var m = Regex.Match(Js("alerts.js"), @"\nconst Sounds = \(\(\) => \{.*?\n\}\)\(\);", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, "Sounds is in js/alerts.js");
        return m.Value;
    }

    private static string Js(string file) => File.ReadAllText(Path.Combine(WwwRoot(), "js", file));

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
