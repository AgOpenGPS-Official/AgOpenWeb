// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using Android.Webkit;
using Java.Interop;

namespace AgOpenWeb.Android;

/// <summary>
/// A JS→native bridge added to the launcher's WebView as <c>window.agscreen</c>.
/// The app is full screen from the start (<see cref="MainActivity"/> hides Android's bars) and the WebView ignores the
/// browser's Fullscreen API, so the status bar's full screen button did nothing; it calls these instead. Called on the
/// WebView's bridge thread: <see cref="MainActivity.ShowSystemBars"/> posts the change to the UI thread.
/// </summary>
public sealed class WebScreenBridge : Java.Lang.Object
{
    /// <summary>Whether Android's bars are shown by the operator.</summary>
    [JavascriptInterface]
    [Export("barsShown")]
    public bool BarsShown() => MainActivity.SystemBarsShown;

    /// <summary>Show Android's bars, or hide them again (full screen).</summary>
    [JavascriptInterface]
    [Export("showBars")]
    public void ShowBars(bool show) => MainActivity.ShowSystemBars(show);
}
