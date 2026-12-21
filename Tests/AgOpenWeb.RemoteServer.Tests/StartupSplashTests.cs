// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// While the app starts, every head shows the app's logo above "Starting AgOpenWeb…" (a tester, 20 Dec
/// 2026: AgOpenGPS's Android app shows its logo while it loads, AgOpenWeb only a line of text, on
/// Android, iOS and the desktop window alike). The logo is the app icon's, read from the RemoteServer
/// assembly (<see cref="StartupSplash"/>), with its pin whole: the icon's square cuts the pin's point off
/// (Renato: "usa o pino inteiro, não o cortes").
/// </summary>
[TestFixture]
public class StartupSplashTests
{
    [Test]
    public void The_logo_is_the_apps_own_logo()
    {
        var png = StartupSplash.Logo;
        Assert.That(png, Is.Not.Null, "the logo is read from the assembly");
        var onDisk = File.ReadAllBytes(Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons", "startup-logo.png"));
        Assert.That(png, Is.EqualTo(onDisk), "the start-up logo, as Tools/app-icons.py makes it");
        using var logo = SKBitmap.Decode(png);
        Assert.That(logo, Is.Not.Null, "it decodes");
        Assert.That((logo.Width, logo.Height), Is.EqualTo((512, 512)), "square, as every head shows it");
        Assert.That(logo.Width, Is.GreaterThanOrEqualTo(StartupSplash.LogoSize * 2), "sharp at 2x the size it is shown");
        Assert.That(logo.GetPixel(0, 0).Alpha, Is.EqualTo(0), "the logo cut out, so it sits on the splash's dark blue");
        AppIconTests.AssertIsTheLogo(logo, "the splash's logo");
    }

    [Test]
    public void The_splash_shows_the_whole_pin()
    {
        using var logo = SKBitmap.Decode(StartupSplash.Logo);
        var (left, top, right, bottom) = Opaque(logo);
        Assert.That(left > 0 && top > 0 && right < logo.Width - 1 && bottom < logo.Height - 1, Is.True,
            "nothing of the pin touches the picture's edge: none of it cut off");
        int width = right - left + 1, height = bottom - top + 1;
        Assert.That((double)height / width, Is.InRange(1.25, 1.55), "a pin with its point, taller than it is wide");
        // The point: just above its bottom the pin is under a tenth of its width (the app icon's square
        // cuts it where it is still half as wide as the pin).
        int tip = OpaqueWidth(logo, bottom - height / 40);
        Assert.That(tip, Is.LessThan(width / 10), "the pin ends in a point");
        Assert.That(OpaqueWidth(logo, bottom - height / 10), Is.LessThan(width / 3), "and narrows to it");

        using var icon = SKBitmap.Decode(Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "icons", "appicon-512.png"));
        var (_, _, _, iconBottom) = Opaque(icon);
        int iconCut = OpaqueWidth(icon, iconBottom);
        var (iconLeft, _, iconRight, _) = Opaque(icon);
        Assert.That(iconCut, Is.GreaterThan((iconRight - iconLeft) / 3),
            "the app icon itself still cuts the pin (its square), which is why the splash has a picture of its own");
    }

    [Test]
    public void The_desktop_splash_page_shows_the_logo_above_its_text()
    {
        var html = StartupSplash.Html(StartupSplash.StartingText);
        var img = Regex.Match(html, "<img src=\"data:image/png;base64,([A-Za-z0-9+/=]+)\" alt=\"AgOpenWeb\" width=\"" + StartupSplash.LogoSize + "\" height=\"" + StartupSplash.LogoSize + "\">");
        Assert.That(img.Success, Is.True, "the logo, inline: the page is loaded before any server is up");
        Assert.That(Convert.FromBase64String(img.Groups[1].Value), Is.EqualTo(StartupSplash.Logo), "the app's logo");
        int text = html.IndexOf("<p>" + StartupSplash.StartingText + "</p>", StringComparison.Ordinal);
        Assert.That(text, Is.GreaterThan(img.Index), "the text under the logo");
        Assert.That(html, Does.Contain("background:#0b1020"), "on the page's dark blue, as before");

        var escaped = StartupSplash.Html("<b>port 5174 in use</b>");
        Assert.That(escaped, Does.Contain("&lt;b&gt;port 5174 in use&lt;/b&gt;"), "the text is written as text, never markup");
    }

    [Test]
    public void A_start_that_failed_shows_its_reason_without_the_logo()
    {
        // The splash is centred with nothing holding it on the screen: the logo, its gap and a long reason
        // taller than the window cut off the text the operator has to read (Chris's review of #1119).
        Assert.That(StartupSplash.Html(StartupSplash.StartingText), Does.Contain("<img"), "starting: the logo");
        var failed = StartupSplash.Html("AgOpenWeb failed to start.\n\nport 5174 in use", showLogo: false);
        Assert.That(failed, Does.Not.Contain("<img"), "failed: no logo");
        Assert.That(failed, Does.Contain("<p>AgOpenWeb failed to start.\n\nport 5174 in use</p>"), "the reason, alone");

        var root = RepoRoot();
        var desktop = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Desktop", "Launcher", "WebViewLauncher.cs"));
        Assert.That(desktop, Does.Contain("LauncherEntry.SplashHtml($\"AgOpenWeb failed to start.\\n\\n{msg}\", showLogo: false)"),
            "the desktop window's page when the start failed");
        var android = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "MainActivity.cs"));
        Assert.That(ShowSplashError(android), Does.Contain("_splashLogo.Visibility = ViewStates.Gone"), "Android hides the logo");
        var ios = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.iOS", "LauncherViewController.cs"));
        Assert.That(ShowSplashError(ios), Does.Contain("_splashLogo.Hidden = true"), "iOS hides the logo");
        foreach (var head in new[] { android, ios })
            Assert.That(head, Does.Contain("_splashLogo = logo;"), "the logo the splash shows is the one hidden");
    }

    [Test]
    public void Every_head_shows_the_logo_while_it_starts()
    {
        var root = RepoRoot();
        var desktop = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Desktop", "Launcher", "LauncherEntry.cs"));
        Assert.That(desktop, Does.Contain("SplashHtml(string text, bool showLogo = true) => AgOpenWeb.RemoteServer.StartupSplash.Html(text, showLogo)"),
            "the desktop window's page");

        var android = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.Android", "MainActivity.cs"));
        Assert.That(android, Does.Contain("AgOpenWeb.RemoteServer.StartupSplash.Logo")
            .And.Contain("BitmapFactory.DecodeByteArray(png, 0, png.Length)")
            .And.Contain("splash.AddView(logo, new LinearLayout.LayoutParams(size, size)"), "Android's splash");
        Assert.That(android.IndexOf("splash.AddView(logo", StringComparison.Ordinal),
            Is.LessThan(android.IndexOf("splash.AddView(splashText", StringComparison.Ordinal)), "Android: the logo above the text");

        var ios = File.ReadAllText(Path.Combine(root, "Platforms", "AgOpenWeb.iOS", "LauncherViewController.cs"));
        Assert.That(ios, Does.Contain("AgOpenWeb.RemoteServer.StartupSplash.Logo")
            .And.Contain("UIImage.LoadFromData(NSData.FromArray(png))"), "iOS's splash");
        Assert.That(ios.IndexOf("stack.AddArrangedSubview(logo)", StringComparison.Ordinal),
            Is.LessThan(ios.IndexOf("stack.AddArrangedSubview(splashText)", StringComparison.Ordinal)).And.GreaterThan(0),
            "iOS: the logo above the text");

        foreach (var head in new[] { android, ios })
            Assert.That(head, Does.Not.Contain("Text = \"Starting AgOpenWeb…\""), "the text alone, as before, is gone");
    }

    /// <summary>A head's <c>ShowSplashError</c> method, from its signature to the next member.</summary>
    private static string ShowSplashError(string source)
    {
        int start = source.IndexOf("private void ShowSplashError(", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0), "the head has ShowSplashError");
        int end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.That(end, Is.GreaterThan(start), "its end");
        return source.Substring(start, end - start);
    }

    private static (int Left, int Top, int Right, int Bottom) Opaque(SKBitmap image)
    {
        int left = image.Width, top = image.Height, right = -1, bottom = -1;
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).Alpha > 128)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
        Assert.That(right, Is.GreaterThanOrEqualTo(0), "a picture");
        return (left, top, right, bottom);
    }

    private static int OpaqueWidth(SKBitmap image, int y)
    {
        int first = -1, last = -1;
        for (int x = 0; x < image.Width; x++)
            if (image.GetPixel(x, y).Alpha > 128) { if (first < 0) first = x; last = x; }
        return first < 0 ? 0 : last - first + 1;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
