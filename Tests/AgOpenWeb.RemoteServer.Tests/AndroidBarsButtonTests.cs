// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The status bar's full screen button (⛶) in the Android app. The app is full screen from the start, Android's bars
/// hidden, and its web view ignores the browser's Fullscreen API, so the button did nothing there. It now shows and
/// hides Android's bars through the app's <c>window.agscreen</c> (<c>WebScreenBridge</c>); in a browser and the desktop
/// window it is as before. In the app its icons are drawn (Android's fonts have no 🗗, an empty box on a tablet) and,
/// with the bars shown, the page's own safe-area insets are none: the app pads the page by the bars already. The page's
/// own code from <c>js/overlays.js</c> runs in node over stand-in elements.
/// </summary>
[TestFixture]
public class AndroidBarsButtonTests
{
    [Test]
    public void In_the_Android_app_the_button_shows_and_hides_Androids_bars_and_its_icon_follows()
    {
        var r = RunButton(android: true, """
            const lines = [];
            const state = () => icon() + ' bars=' + bars + ' asked=' + asked.join(',') + ' fs=' + fsRequests + ' html=' + htmlClass();
            lines.push('start ' + state());
            document.fire('click');                               // the first tap anywhere: no Start Fullscreen here
            lines.push('first tap ' + state());
            fs.fire('click'); lines.push('press ' + state());
            fs.fire('click'); lines.push('again ' + state());
            out(lines.join('|'));
            """);
        Assert.That(r.Split('|'), Is.EqualTo(new[]
        {
            "start drawn:exit bars=false asked= fs=0 html=",       // full screen as the app opens: the icon to leave it
            "first tap drawn:exit bars=false asked= fs=0 html=",
            "press drawn:enter bars=true asked=true fs=0 html=android-bars", // the bars shown, the page between them
            "again drawn:exit bars=false asked=true,false fs=0 html=",
        }));
    }

    [Test]
    public void In_a_browser_the_button_asks_for_full_screen_as_before()
    {
        var r = RunButton(android: false, """
            const lines = [];
            lines.push('start ' + icon());
            document.fire('click');                               // Start Fullscreen on the first tap
            lines.push('first tap fs=' + fsRequests);
            fs.fire('click');
            lines.push('press fs=' + fsRequests + ' ' + icon() + ' html=' + htmlClass());
            out(lines.join('|'));
            """);
        Assert.That(r.Split('|'), Is.EqualTo(new[] { "start ⛶", "first tap fs=1", "press fs=2 ⛶ html=" }));
    }

    [Test]
    public void The_Android_app_offers_the_bridge_from_Android_11_and_keeps_the_bars_hidden_unless_asked()
    {
        var root = RepoRoot();
        var activity = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "MainActivity.cs")).Replace("\r\n", "\n");
        var bridge = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "WebScreenBridge.cs"));
        Assert.Multiple(() =>
        {
            Assert.That(activity, Does.Contain("""
                        if (OperatingSystem.IsAndroidVersionAtLeast(30))
                            web.AddJavascriptInterface(new WebScreenBridge(), "agscreen");
                """), "before Android 11 the app does not hide the bars, so the button asks the web view, as before");
            Assert.That(activity, Does.Contain("_barsShown = false; // each start of the window opens full screen"));
            Assert.That(activity, Does.Contain("root.SetOnApplyWindowInsetsListener(new BarsInsetsListener());"),
                "the page between the bars while they are shown (edge to edge from Android 15)");
            Assert.That(activity, Does.Contain("""
                                v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
                                return WindowInsets.Consumed;
                """), "the padding uses the bars' insets up: handed on, the web view gave them to the page again");
            Assert.That(bridge, Does.Contain("[Export(\"barsShown\")]").And.Contain("[Export(\"showBars\")]"));
        });
    }

    [Test]
    public void In_the_app_the_icons_need_no_font_and_the_pages_insets_are_none_while_the_bars_show()
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "overlays.js")).Replace("\r\n", "\n");
        int from = js.IndexOf("const ANDROID_FS_ICONS", StringComparison.Ordinal);
        int to = js.IndexOf("if (inAndroidApp) androidBarsIcon();", from, StringComparison.Ordinal);
        var baseCss = File.ReadAllText(Path.Combine(WwwRoot(), "css", "base.css"));
        var hud = File.ReadAllText(Path.Combine(WwwRoot(), "css", "map-hud.css"));
        Assert.Multiple(() =>
        {
            Assert.That(from, Is.GreaterThan(0).And.LessThan(to), "the Android app's icons");
            Assert.That(js[from..to], Does.Not.Contain("🗗"), "Android's fonts have no 🗗: it showed as an empty box");
            Assert.That(baseCss, Does.Contain("html.android-bars { --sat: 0px; --sab: 0px; --win-sal: 0px; --win-sar: 0px; }"),
                "the app pads the page by the bars: the page's own insets would take their room again");
            Assert.That(hud, Does.Contain("#sb-fs svg { display: block; margin: auto; }"));
        });
    }

    /// <summary>Runs the full screen button's code from <c>js/overlays.js</c> (from its comment to the mode button's
    /// code after it) over stand-in elements, then <paramref name="body"/>. <c>android</c> gives the page the app's
    /// <c>window.agscreen</c>; <c>bars</c> is what it was told, <c>asked</c> each <c>showBars</c>, <c>fsRequests</c>
    /// the Fullscreen API's requests. Start Fullscreen is on.</summary>
    private static string RunButton(bool android, string body)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "overlays.js")).Replace("\r\n", "\n");
        int from = js.IndexOf("// Fullscreen toggle", StringComparison.Ordinal);
        const string end = "SB.modBtn.addEventListener";
        int to = js.IndexOf(end, from, StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThan(0), "the full screen button's code");
        Assert.That(to, Is.GreaterThan(from), "the code after the full screen button's");
        var script = new StringBuilder($$"""
            class El {
              constructor() { this.on = {}; this.textContent = ''; this.innerHTML = ''; this.classList = { toggle() {} }; }
              addEventListener(type, f, capture) { (this.on[type] = this.on[type] || []).push(f); }
              removeEventListener(type, f) { this.on[type] = (this.on[type] || []).filter(g => g !== f); }
              fire(type) { for (const f of [...(this.on[type] || [])]) f({ type, stopPropagation() {} }); }
            }
            let fsRequests = 0, bars = false;
            const asked = [];
            const fs = new El();
            fs.textContent = '⛶';
            const document = new El();
            document.getElementById = id => id === 'sb-fs' ? fs : null;
            const htmlClasses = new Set();
            document.documentElement = {
              requestFullscreen() { fsRequests++; return Promise.resolve(); },
              classList: { toggle(c, on) { if (on) htmlClasses.add(c); else htmlClasses.delete(c); } },
            };
            const htmlClass = () => [...htmlClasses].join(',');
            // A drawn icon by its name (the four corners in or out), else the button's text.
            const icon = () => !fs.innerHTML.startsWith('<svg') ? fs.textContent
              : 'drawn:' + (fs.innerHTML.includes('M9 4v5H4') ? 'exit' : 'enter');
            document.body = new El();
            const window = { external: undefined };
            if ({{(android ? "true" : "false")}}) window.agscreen = { barsShown: () => bars, showBars: b => { asked.push(b); bars = b; } };
            let config = { display: { startFullscreen: true } };
            const out = v => process.stdout.write(String(v));

            """);
        script.AppendLine(js[from..to]);
        script.AppendLine(body);
        return Node(script.ToString());
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-androidbars-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }

    private static string WwwRoot() => Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
}
