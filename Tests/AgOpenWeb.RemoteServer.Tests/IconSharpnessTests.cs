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
/// dark on the night theme show there.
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
    }

    [Test]
    public void The_wheel_pictures_in_square_boxes_are_cropped_not_squashed()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var css = File.ReadAllText(Path.Combine(WwwRoot(), "css", "tool-panels.css"));
        // the Steer Wizard button's 72 x 48 picture in a 22 px square
        Assert.That(html, Does.Contain("src=\"/icons/ST_NerdAdv.png\" alt=\"\" style=\"width:22px;height:22px;object-fit:cover\""));
        // Drive round field's 72 x 48 wheel in the boundary menu's 32 px square
        Assert.That(html, Does.Contain("id=\"bm-drivearound\" class=\"bm-tbtn\""));
        Assert.That(css, Does.Contain("#bm-drivearound img { object-fit: cover; }"));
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
