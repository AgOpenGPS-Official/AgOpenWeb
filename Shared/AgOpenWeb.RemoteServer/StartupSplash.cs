// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Net;

namespace AgOpenWeb.RemoteServer;

/// <summary>
/// What every head shows while the backend starts and the page loads: the app's logo above a line of
/// text ("Starting AgOpenWeb…", or why it could not start), on the page's dark blue. It was the line of
/// text alone, on Android, iOS and the desktop window alike, where AgOpenGPS's Android app shows its
/// logo while it loads.
/// The logo is the app icon's, with its pin whole (<c>wwwroot/icons/startup-logo.png</c>: the icon's
/// square cuts the pin's point off, and <c>Tools/app-icons.py</c> draws it on as it makes the app's
/// icons, on a transparent background), read from this assembly, so the splash shows the logo the
/// app's icon has. The desktop window shows <see cref="Html"/>; Android and iOS draw their own views with
/// <see cref="Logo"/>, <see cref="LogoSize"/> and <see cref="LogoGap"/>.
/// When the start fails every head shows the reason without the logo: the splash is centred with nothing
/// holding it on the screen, and the logo, its gap and a long reason taller than the window (a small
/// desktop window, a long exception message) cut off the text the operator has to read.
/// Thread: none of its own; everything here is immutable once read, any thread may call it.
/// </summary>
public static class StartupSplash
{
    /// <summary>The splash's background: the page's own dark blue, as before.</summary>
    public const string Background = "#0b1020";

    /// <summary>The line under the logo while the app starts.</summary>
    public const string StartingText = "Starting AgOpenWeb…";

    /// <summary>The logo's width and height on the screen: dp on Android, points on iOS, CSS px on the desktop.</summary>
    public const int LogoSize = 240;

    /// <summary>The room between the logo and the text, in the same units.</summary>
    public const int LogoGap = 24;

    /// <summary>The picture the splash shows, its path in <c>wwwroot</c>: the app icon's logo with its pin
    /// whole, the pin within a square (so every head shows it at <see cref="LogoSize"/> square). It is read
    /// from the assembly (embedded, its resource name has dots for the slashes), never from the disk.</summary>
    public const string LogoAsset = "icons/startup-logo.png";

    private static readonly Lazy<byte[]?> _logo = new(ReadLogo);
    private static readonly Lazy<string> _logoTag = new(() =>
        _logo.Value is { } png
            ? $"<img src=\"data:image/png;base64,{Convert.ToBase64String(png)}\" alt=\"AgOpenWeb\" width=\"{LogoSize}\" height=\"{LogoSize}\">"
            : "");

    private const string Css =
        "html,body{margin:0;height:100%;background:" + Background + ";color:#fff;font:16px system-ui,sans-serif}" +
        "body{display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center}" +
        "img{display:block;margin-bottom:24px}" +
        "p{margin:0 24px;max-width:560px;white-space:pre-line;line-height:1.5}";

    /// <summary>The logo as a PNG, or null when it can't be read (the splash then shows its text alone:
    /// a picture missing must never keep the app from starting).</summary>
    public static byte[]? Logo => _logo.Value;

    /// <summary>The splash as a page of its own (the desktop window, before the web UI is up): the logo
    /// above <paramref name="text"/>, which is written as text, never as markup. With
    /// <paramref name="showLogo"/> false the text alone (why the start failed: it must stay on the screen).</summary>
    public static string Html(string text, bool showLogo = true) =>
        $"<!doctype html><html><head><meta charset=\"utf-8\"><style>{Css}</style></head>" +
        $"<body>{(showLogo ? _logoTag.Value : "")}<p>{WebUtility.HtmlEncode(text)}</p></body></html>";

    private static byte[]? ReadLogo()
    {
        try
        {
            var asm = typeof(StartupSplash).Assembly;
            var res = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(".wwwroot." + LogoAsset.Replace('/', '.'), StringComparison.OrdinalIgnoreCase));
            if (res == null) return null;
            using var s = asm.GetManifestResourceStream(res);
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or NotSupportedException)
        {
            return null;
        }
    }
}
