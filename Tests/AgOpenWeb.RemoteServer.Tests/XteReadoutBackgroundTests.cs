// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The light bar's distance from the line sits on a background, as AgOpenGPS draws it on a box (DrawLightBarText): in the
/// heading-up and 3D views the guidance line runs up the middle of the screen, through the digits, and in day mode the
/// dark digits were lost on it. The background is drawn by <c>::after</c>, so the readout's own width, which places the
/// light bar's cells (<c>updateLightbarText</c> measures <c>.lb-core</c>), stays as it was.
/// </summary>
[TestFixture]
public class XteReadoutBackgroundTests
{
    private static string Css() =>
        Regex.Replace(File.ReadAllText(Path.Combine(WwwRoot(), "css", "map-hud.css")).Replace("\r\n", "\n"),
            @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static string Rule(string css, string selector)
    {
        int at = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThanOrEqualTo(0), selector);
        return css[at..css.IndexOf('}', at)];
    }

    [Test]
    public void The_readout_gets_a_panel_coloured_background_behind_its_digits()
    {
        var css = Css();
        var bg = Rule(css, "#lb .lb-core::after");
        var core = Rule(css, "#lb .lb-core");
        Assert.Multiple(() =>
        {
            Assert.That(bg, Does.Contain("background: var(--panel);"), "the panel's colour, day and night");
            Assert.That(bg, Does.Contain("z-index: -1; pointer-events: none;"), "behind the digits, never in the way of a tap");
            Assert.That(core, Does.Contain("isolation: isolate;"), "the background stays behind the readout's own digits, not behind the map");
            Assert.That(core, Does.Contain("text-shadow: none;"));
            Assert.That(Rule(css, "#lb .lb-avg"), Does.Contain("text-shadow: 0 1px 2px #000;"), "the yellow average beside it keeps its shadow");
        });
    }

    [Test]
    public void The_readouts_width_that_places_the_light_bars_cells_is_not_changed()
    {
        // A padding or a border on .lb-core would widen what updateLightbarText measures and move the cells.
        var core = Rule(Css(), "#lb .lb-core");
        Assert.That(core, Does.Not.Contain("padding").And.Not.Contain("border").And.Not.Contain("width"), core);
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
