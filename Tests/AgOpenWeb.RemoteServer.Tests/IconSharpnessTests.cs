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
/// that sizes them is unchanged; the wheel pictures in square boxes are cropped, not squashed.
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
