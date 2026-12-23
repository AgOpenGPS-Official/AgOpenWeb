// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Icons the page shows larger than their pixels were blurred on a screen at 150 % or 200 %, and two non-square ones
/// were squashed into square boxes (seen on a Windows screen at 150 %, 21 Dec 2026). The icons shown large are drawn
/// again 4 times larger (<c>Tools/hires-icons.py</c>), each with the original's width-to-height ratio, so every place
/// that sizes them is unchanged; the wheel pictures in square boxes are cropped, not squashed; and the icons that were
/// dark on the night theme show there. The map bars' icons are made 4 times larger with the same drawing
/// (<c>Tools/hires-bar-icons.py</c>).
/// </summary>
[TestFixture]
public class IconSharpnessTests
{
    // each icon drawn again, and the size it came with from AgOpenGPS
    private static readonly (string Name, int W, int H)[] Redrawn =
    {
        ("NavigationSettings.png", 64, 64), ("Settings48.png", 64, 64),
        ("ST_SteerTab.png", 72, 48), ("OK64.png", 64, 64), ("Cancel64.png", 64, 64), ("FileSave.png", 64, 64),
        ("SnapLeft.png", 64, 64), ("SnapRight.png", 64, 64), ("SnapLeftHalf.png", 64, 64), ("SnapRightHalf.png", 64, 64),
        ("HeadlandSectionOff.png", 64, 64), ("TramLines.png", 80, 55), ("ConDa_InvertRoll.png", 112, 72),
        ("fileMenu.png", 47, 36),
        // the AutoSteer page's four teal tabs, drawn again in colours like the tabs beside them
        ("ConS_Pins.png", 50, 50), ("ConS_ModulesSteer.png", 50, 50), ("ConS_Alarm.png", 54, 46),
        ("ConS_ImplementConfig.png", 50, 50),
    };

    [Test]
    public void The_icons_shown_large_are_four_times_their_old_size_and_keep_their_shape()
    {
        foreach (var (name, w, h) in Redrawn)
            AssertFourTimes(name, w, h);
    }

    private static void AssertFourTimes(string name, int w, int h)
    {
        using var icon = SKBitmap.Decode(Path.Combine(WwwRoot(), "icons", name));
        Assert.That(icon, Is.Not.Null, name);
        Assert.That((icon.Width, icon.Height), Is.EqualTo((w * 4, h * 4)), name);
        // not blank: something drawn, with room left round it
        int ink = 0;
        for (var y = 0; y < icon.Height; y += 2)
            for (var x = 0; x < icon.Width; x += 2)
                if (icon.GetPixel(x, y).Alpha > 128) ink++;
        int all = (icon.Width / 2) * (icon.Height / 2);
        Assert.That(ink, Is.InRange(all / 50, all * 95 / 100), name + " has a drawing in it");
    }

    // the map bars' icons (left, right and bottom), made 4 times larger with the same drawing by
    // Tools/hires-bar-icons.py (Real-ESRGAN, then corrected until a 4 x 4 average gives back the original's pixels)
    private static readonly (string Name, int W, int H)[] BarIcons =
    {
        ("FieldTools.png", 64, 64), ("JobActive.png", 64, 64), ("ST_NerdAdv.png", 72, 48), ("SpecialFunctions.png", 64, 64),
        ("ABLineCycle.png", 64, 64), ("ABLineCycleBk.png", 64, 64), ("ABDraw.png", 90, 90),
        ("ABSmooth.png", 64, 64), ("ABSnapNudgeMenuRef.png", 90, 90), ("ABTrackAB.png", 80, 80), ("ABTrackAPlus.png", 80, 80),
        ("ABTrackCurve.png", 80, 80), ("ABTracks.png", 90, 90), ("APlusMinusA.png", 72, 48), ("APlusMinusB.png", 72, 48),
        ("APlusPlusA.png", 72, 48), ("APlusPlusB.png", 72, 48), ("AutoSteerGray.png", 64, 64), ("AutoSteerOff.png", 64, 64),
        ("AutoSteerOn.png", 64, 64), ("AutoTrack.png", 64, 64), ("AutoTrackOff.png", 64, 64), ("ColorLocked.png", 64, 64),
        ("ColorUnlocked.png", 64, 64), ("ContourOff.png", 64, 64), ("ContourOn.png", 64, 64), ("FlagRed.png", 64, 64),
        ("HeadlandOff.png", 60, 60), ("HeadlandOn.png", 60, 60), ("HeadlandSectionOn.png", 64, 64),
        ("IsobusSectionControlOff.png", 64, 64), ("IsobusSectionControlOn.png", 64, 64), ("ManualOff.png", 64, 64),
        ("ManualOn.png", 64, 64), ("ResetTool.png", 64, 55), ("SectionMapping.png", 64, 55), ("SectionMasterOff.png", 64, 64),
        ("SectionMasterOn.png", 64, 64), ("SnapToPivot.png", 64, 64), ("TrackOn.png", 64, 64), ("TramAll.png", 80, 55),
        ("TramOff.png", 80, 55), ("TramOuter.png", 80, 55), ("TrashContourRef.png", 64, 64), ("YouSkipOff.png", 64, 64),
        ("YouSkipOn.png", 64, 64), ("YouSkipWorkedTracks.png", 64, 64), ("YouTurnNo.png", 64, 64), ("YouTurnYes.png", 64, 64),
        // the AutoSteer page's gauge tab, shown larger since its tabs are cropped to the square
        ("ST_GainTab.png", 72, 48),
    };

    [Test]
    public void The_map_bars_icons_are_four_times_their_old_size_and_keep_their_shape()
    {
        foreach (var (name, w, h) in BarIcons)
            AssertFourTimes(name, w, h);
        // its letters are pixels on or off, and came out beaded: left as it was
        using var idle = SKBitmap.Decode(Path.Combine(WwwRoot(), "icons", "IsobusSectionControlIdle.png"));
        Assert.That((idle.Width, idle.Height), Is.EqualTo((64, 64)));
    }

    [Test]
    public void The_tool_that_made_the_bar_icons_lists_the_same_icons()
    {
        var dir = new DirectoryInfo(WwwRoot()).Parent!.Parent!.Parent!;
        var tool = File.ReadAllText(Path.Combine(dir.FullName, "Tools", "hires-bar-icons.py"));
        foreach (var (name, w, h) in BarIcons)
            Assert.That(tool, Does.Contain($"\"{name}\": ({w}, {h})"), name);
    }

    [Test]
    public void The_wheel_pictures_in_square_boxes_are_cropped_not_squashed()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var css = File.ReadAllText(Path.Combine(WwwRoot(), "css", "tool-panels.css"));
        // the Steer Wizard button's 72 x 48 picture in a 30 px square
        Assert.That(html, Does.Contain("src=\"/icons/ST_NerdAdv.png\" alt=\"\" style=\"width:30px;height:30px;object-fit:cover\""));
        // Drive round field's 72 x 48 wheel in the boundary menu's 32 px square
        Assert.That(html, Does.Contain("id=\"bm-drivearound\" class=\"bm-tbtn\""));
        Assert.That(css, Does.Contain("#bm-drivearound img { object-fit: cover; }"));
        // the AutoSteer page's tabs: the 72 x 48 pictures fill the 38 px square at their height
        var panels = File.ReadAllText(Path.Combine(WwwRoot(), "css", "panels.css"));
        Assert.That(panels, Does.Contain(".as-tabrow .cfg-tab img { width: 38px; height: 38px; object-fit: cover; }"));
    }

    [Test]
    public void The_dark_icons_show_on_the_night_theme()
    {
        // drawn for AgOpenGPS's light buttons, dark teal and black on the night theme's dark buttons (the AutoSteer
        // page's tabs, 21 Dec 2026). The tabs are drawn again in colours; the others are lit up at night only.
        foreach (var name in new[] { "ConS_Pins.png", "ConS_ModulesSteer.png", "ConS_Alarm.png", "ConS_ImplementConfig.png" })
        {
            using var icon = SKBitmap.Decode(Path.Combine(WwwRoot(), "icons", name));
            int warm = 0, cool = 0;
            for (var y = 0; y < icon.Height; y++)
                for (var x = 0; x < icon.Width; x++)
                {
                    var c = icon.GetPixel(x, y);
                    if (c.Alpha < 200) continue;
                    if (c.Red > 180 && c.Red > c.Blue + 60) warm++;             // orange, gold
                    if (c.Blue > 150 || (c.Green > 120 && c.Red < 90)) cool++;  // blue, green
                }
            Assert.That(warm + cool, Is.GreaterThan(icon.Width * icon.Height / 20), name + " is in colours, not one dark teal");
        }
        var css = File.ReadAllText(Path.Combine(WwwRoot(), "css", "base.css"));
        foreach (var name in new[] { "Con_UTurnMenu", "ConD_HeadlandDistance", "ConD_Grid", "BoundaryRecord", "RecPathRecord",
                     "YouSkipOff" })
            Assert.That(css, Does.Contain("img[src$=\"/" + name + ".png\"]"), name);
        Assert.That(css, Does.Contain(":root:not([data-theme=\"day\"])"), "at night only");
    }

    [Test]
    public void The_bars_dark_icons_are_brighter_on_the_night_theme_and_as_drawn_by_day()
    {
        // dark greens, reds and blues and Contour off's greys, hard to see on the night theme's dark buttons
        // (21 Dec 2026): brighter at night only, with no halo, so their edges stay sharp
        var css = File.ReadAllText(Path.Combine(WwwRoot(), "css", "base.css"));
        var start = css.IndexOf("img[src$=\"/SectionMasterOff.png\"]", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0), "the rule is there");
        var head = css.LastIndexOf('}', start);
        var rule = css.Substring(head + 1, css.IndexOf('}', start) - head);
        Assert.That(rule, Does.Contain(":root:not([data-theme=\"day\"])"), "at night only");
        Assert.That(rule, Does.Contain("filter: brightness(1.45) saturate(1.15);"));
        Assert.That(rule, Does.Not.Contain("drop-shadow"), "no halo: the edges stay sharp");
        foreach (var name in new[] { "SectionMasterOff", "SectionMasterOn", "YouTurnNo", "YouTurnYes", "ABLineCycle",
                     "ABLineCycleBk", "YouSkipOn", "TrashContourRef", "ABSmooth", "HeadlandSectionOn", "HeadlandSectionOff",
                     "IsobusSectionControlOn", "IsobusSectionControlOff", "APlusMinusB", "APlusPlusB", "ContourOn",
                     "ContourOff", "TrackOn", "SnapToPivot", "FlagRed", "ABSnapNudgeMenuRef", "AutoTrack", "ABTrackAB",
                     "ABTrackAPlus", "ABTrackCurve", "AutoSteerOn" })
        {
            Assert.That(rule, Does.Contain("img[src$=\"/" + name + ".png\"]"), name);
            Assert.That(File.Exists(Path.Combine(WwwRoot(), "icons", name + ".png")), name + " is an icon of the app");
        }
        // the grey wheel says AutoSteer can't be used: left as drawn
        Assert.That(rule, Does.Not.Contain("AutoSteerGray"));
        // the skip button's grey lines brighter still, and none of the bars' icons with a halo, which blurs them
        Assert.That(css, Does.Contain(":root:not([data-theme=\"day\"]) :is(img[src$=\"/YouSkipOff.png\"], "
            + "img[src$=\"/YouSkipWorkedTracks.png\"]) {\n  filter: brightness(1.8) saturate(1.15);\n}"));
        var halo = css.IndexOf("drop-shadow(0 0 1px", StringComparison.Ordinal);
        if (halo >= 0)
        {
            var haloRule = css.Substring(css.LastIndexOf('}', halo) + 1, halo - css.LastIndexOf('}', halo) - 1);
            foreach (var name in new[] { "YouSkipOff", "YouSkipWorkedTracks", "ABSnapNudgeMenuRef" })
                Assert.That(haloRule, Does.Not.Contain(name), name + " has no halo");
        }
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
