// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A floating card (an implement's screens, a web page, a chart) can always be taken hold of by its header: dragged, it
/// stops under the status bar, which is drawn over the cards, and at the window's other edges. Let go under the bar, a
/// tester's sprayer screen could be neither moved nor closed. The page's own drag code, run in node with a card that is
/// where its style says.
/// </summary>
[TestFixture]
public class CardStaysInReachTests
{
    // A window of 1280 x 800, its status bar 46 px high at UI size 100 %, a card of 548 x 440 with a header of 40.
    private static string Page(double zoom = 1, double width = 548, double headerHeight = 40) => FormattableString.Invariant($$"""
        const uiZoom = {{zoom}}, hudBarBottom = 46 * uiZoom, innerWidth = 1280, innerHeight = 800;
        const heard = {}, seen = [];
        const addEventListener = (n, f) => { (heard[n] = heard[n] || []).push(f); };
        const window = { ResizeObserver: true };
        class ResizeObserver { constructor(f) { this.f = f; } observe(e) { seen.push([e, this.f]); } }
        const listeners = o => { o.on = {}; o.addEventListener = (n, f) => { o.on[n] = f; }; return o; };
        const card = listeners({ style: { left: '80px', top: '70px' }, inPane: false, shown: true,
          classList: { contains: c => c === 'in-pane' && card.inPane }, querySelector: () => hdr });
        const hdr = listeners({ setPointerCapture() {}, releasePointerCapture() {} });
        const document = { querySelectorAll: () => [card], getElementById: id => ({ id }) };
        const zoomRect = e => {
          if (!card.shown) return { left: 0, top: 0, width: 0, height: 0 };
          const left = parseFloat(card.style.left) * uiZoom, top = parseFloat(card.style.top) * uiZoom;
          return { left, top, width: {{width}} * uiZoom, height: (e === hdr ? {{headerHeight}} : 440) * uiZoom };
        };
        const at = () => { const r = zoomRect(card); return Math.round(r.left) + ',' + Math.round(r.top); };
        const press = (x, y) => hdr.on.pointerdown({ clientX: x, clientY: y, pointerId: 1, target: { closest: () => null }, stopPropagation() {} });
        const move = (x, y) => hdr.on.pointermove({ clientX: x, clientY: y });
        const letGo = () => hdr.on.pointerup({ pointerId: 1 });
        """) + "\n" + DragCode() + "\nwireCardDrag(card);\n";

    private static string DragCode()
    {
        string js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "hud-tools.js"));
        int from = js.IndexOf("function raiseCard(card)", StringComparison.Ordinal);
        int to = js.IndexOf("for (const id of ['chart-steer'", StringComparison.Ordinal);
        Assert.That(from, Is.Positive);
        Assert.That(to, Is.GreaterThan(from));
        return js[from..to];
    }

    [Test]
    public void Dragged_up_a_card_stops_under_the_status_bar()
    {
        Assert.That(Run(Page() + "press(300, 90); move(400, 5); letGo(); console.log(at());"), Is.EqualTo("180,46"));
    }

    [TestCase(1.15)]
    [TestCase(1.3)]
    [TestCase(1.5)]
    public void At_a_bigger_UI_size_it_stops_under_the_bigger_bar(double zoom)
    {
        // The card stands at 80 and 70 of its own pixels; the finger moves 100 px right and off the top.
        string expected = FormattableString.Invariant($"{Math.Round(80 * zoom + 100)},{Math.Round(46 * zoom)}");
        Assert.That(Run(Page(zoom) + "press(300, 120); move(400, -40); letGo(); console.log(at());"), Is.EqualTo(expected));
    }

    [Test]
    public void It_stops_with_its_header_inside_the_window_on_the_other_sides()
    {
        Assert.That(Run(Page() + "press(300, 90); move(-600, 3000); console.log(at());"), Is.EqualTo("0,760"));
        Assert.That(Run(Page() + "press(300, 90); move(3000, 200); console.log(at());"), Is.EqualTo("732,180"));
    }

    [Test]
    public void A_drag_inside_the_window_follows_the_finger()
    {
        Assert.That(Run(Page() + "press(300, 90); move(350, 190); letGo(); console.log(at());"), Is.EqualTo("130,170"));
    }

    [Test]
    public void A_card_wider_than_the_window_keeps_its_right_end_with_the_close_button()
    {
        Assert.That(Run(Page(width: 1400) + "press(300, 90); move(900, 200); console.log(at());"), Is.EqualTo("-120,180"));
    }

    [Test]
    public void A_card_put_back_out_of_reach_comes_back_as_it_opens()
    {
        // A web card is put where this browser had it, a place another window or an older build may have left.
        string opened = Page() + "card.style.left = '1500px'; card.style.top = '-12px'; seen.at(-1)[1](); console.log(at());";
        Assert.That(Run(opened), Is.EqualTo("732,46"));
    }

    [Test]
    public void The_window_made_smaller_brings_a_card_back_in_reach()
    {
        string smaller = Page().Replace("innerHeight = 800", "innerHeight = 600")
            + "card.style.top = '700px'; for (const f of heard.resize) f(); console.log(at());";
        Assert.That(Run(smaller), Is.EqualTo("80,560"));
    }

    [Test]
    public void A_card_closed_or_in_the_pane_is_left_alone()
    {
        Assert.That(Run(Page() + "card.style.top = '3px'; card.shown = false; keepCardInReach(card); console.log(card.style.top);"),
            Is.EqualTo("3px"));
        Assert.That(Run(Page() + "card.style.top = '3px'; card.inPane = true; keepCardInReach(card); console.log(card.style.top);"),
            Is.EqualTo("3px"));
    }

    private static string Run(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-card-reach-" + Guid.NewGuid().ToString("N") + ".js");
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
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result.Trim();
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
