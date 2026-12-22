// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The vehicles' side pictures (the steer wizard's Antenna step, the hitch pages, the combine) came from AgOpenGPS with
/// "AgOpenGPS" on a black decal on the bonnet. <c>Tools/agopenweb-decals.py</c> writes AgOpenWeb there: each picture is
/// no longer the one from AgOpenGPS, and its decal still has white letters on black.
/// </summary>
[TestFixture]
public class VehicleDecalTests
{
    // each picture, the SHA-256 of the file as it came from AgOpenGPS, and the box round its decal's word
    private static readonly (string Name, string AgOpenGpsSha256, (int X0, int Y0, int X1, int Y1) Box)[] Pictures =
    {
        ("AntennaTractorTop.png", "4e699f9be4185f6dd9f2339844cf4b99b49ec151f9afffb9ba62ab0ed1d99556", (210,106,290,132)),
        ("AntennaHarvesterTop.png", "2fccaeda61ade7537f3e87e6a67b07395bf3d3ee4b0cc7f136db9c18f1f10330", (88,80,172,99)),
        ("ToolHitch3ptFront.png", "f7268239fe37acbd030a2427cbd241cbbb108c57cbaa35f982673fd0d653ad62", (328,148,440,186)),
        ("ToolHitch3ptRear.png", "98b1e057e50cc13f03e5e8e9003fbb881fd8834868a78f3fe887950cc37ff1ac", (546,153,658,190)),
        ("VehicleHitch3ptFront.png", "b385c56c773af6bdba70914c9a0b5563f98623c9765ae0012689957311dea5b8", (328,148,440,186)),
        ("VehicleHitch3ptRear.png", "ea2de925afe306fd244849d3b0348aa48640ee025f8f7aa2297fe21b7d6581e4", (546,153,658,190)),
    };

    [Test]
    public void The_side_pictures_say_AgOpenWeb_not_AgOpenGPS()
    {
        foreach (var (name, oldSha, box) in Pictures)
        {
            var path = Path.Combine(WwwRoot(), "icons", name);
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            Assert.That(sha, Is.Not.EqualTo(oldSha), name + " is still the picture from AgOpenGPS");
            using var bmp = SKBitmap.Decode(path);
            int white = 0, black = 0;
            for (var y = box.Y0; y < box.Y1; y++)
                for (var x = box.X0; x < box.X1; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.Alpha < 200) continue;
                    int lum = (c.Red + c.Green + c.Blue) / 3;
                    if (lum > 200) white++;
                    else if (lum < 70) black++;
                }
            Assert.That(white, Is.GreaterThan(40), name + ": the decal has its word in white");
            Assert.That(black, Is.GreaterThan(white), name + ": on its black");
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
