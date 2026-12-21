// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using CoreGraphics;
using Foundation;
using Microsoft.Extensions.DependencyInjection;
using UIKit;
using WebKit;
using AgOpenWeb.iOS.DependencyInjection;

namespace AgOpenWeb.iOS;

/// <summary>
/// The only view: a full-screen <see cref="WKWebView"/> on the local web UI, with a splash on
/// top until the page has loaded. Starts the in-process backend, then navigates; a failed load
/// (the host not up yet, a transient error) is retried.
/// </summary>
public sealed class LauncherViewController : UIViewController
{
    private const int MaxAttempts = 10;
    private const int RetryDelayMs = 1000;

    private WKWebView? _web;
    private UIView? _splash;
    private UIView? _splashLogo;
    private UILabel? _splashText;
    private AgOpenWeb.RemoteWiring.WebBackend? _backend;
    private int _port;
    private int _attempts;
    private bool _loaded;
    private NSObject? _becameActiveObserver;

    public override bool PrefersStatusBarHidden() => true;
    public override bool PrefersHomeIndicatorAutoHidden => true;
    // Edge swipes reach the map first; the system gesture needs a second swipe.
    public override UIRectEdge PreferredScreenEdgesDeferringSystemGestures => UIRectEdge.All;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        view.BackgroundColor = Splash;

        var config = new WKWebViewConfiguration
        {
            AllowsInlineMediaPlayback = true,
            // Alarms must sound before the first tap.
            MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.None,
        };
        // The page opens links and downloads on pointerdown, which WebKit does not count as a
        // user gesture for touch: without this, window.open never reaches the UI delegate.
        config.Preferences.JavaScriptCanOpenWindowsAutomatically = true;
        var web = new WKWebView(view.Bounds, config)
        {
            AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
            Opaque = false,
            BackgroundColor = Splash,
            NavigationDelegate = new NavigationDelegate(this),
            UIDelegate = new UiDelegate(this),
        };
        // The page is an app, not a document: no rubber-banding, no safe-area insets added
        // (the page reads env(safe-area-inset-*) itself).
        web.ScrollView.Bounces = false;
        web.ScrollView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
#if DEBUG
        if (OperatingSystem.IsIOSVersionAtLeast(16, 4)) web.Inspectable = true; // Safari → Develop
#endif
        view.AddSubview(web);

        // The app's logo above the text, as on Android and the desktop window (StartupSplash).
        var splash = new UIView(view.Bounds)
        {
            AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
            BackgroundColor = Splash,
        };
        var splashText = new UILabel
        {
            TextColor = UIColor.White,
            Font = UIFont.SystemFontOfSize(16)!,
            TextAlignment = UITextAlignment.Center,
            Lines = 0,
            Text = AgOpenWeb.RemoteServer.StartupSplash.StartingText,
        };
        var stack = new UIStackView
        {
            Axis = UILayoutConstraintAxis.Vertical,
            Alignment = UIStackViewAlignment.Center,
            Spacing = AgOpenWeb.RemoteServer.StartupSplash.LogoGap,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };
        var logo = SplashLogo();
        if (logo != null) stack.AddArrangedSubview(logo);
        stack.AddArrangedSubview(splashText);
        splash.AddSubview(stack);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            stack.CenterXAnchor.ConstraintEqualTo(splash.CenterXAnchor),
            stack.CenterYAnchor.ConstraintEqualTo(splash.CenterYAnchor),
            stack.LeadingAnchor.ConstraintGreaterThanOrEqualTo(splash.LeadingAnchor, 24),
            stack.TrailingAnchor.ConstraintLessThanOrEqualTo(splash.TrailingAnchor, -24),
        });
        view.AddSubview(splash);

        _web = web;
        _splash = splash;
        _splashLogo = logo;
        _splashText = splashText;

        _ = StartBackendThenNavigateAsync();
    }

    private static UIColor Splash => UIColor.FromRGB(0x0b, 0x10, 0x20); // StartupSplash.Background

    /// <summary>The app's logo for the splash (StartupSplash.Logo), or null when it can't be read or
    /// decoded: the splash then shows its text alone, and the app starts as before.</summary>
    private static UIImageView? SplashLogo()
    {
        try
        {
            var png = AgOpenWeb.RemoteServer.StartupSplash.Logo;
            if (png == null) return null;
            var image = UIImage.LoadFromData(NSData.FromArray(png));
            if (image == null) return null;
            var logo = new UIImageView(image)
            {
                ContentMode = UIViewContentMode.ScaleAspectFit,
                TranslatesAutoresizingMaskIntoConstraints = false,
                AccessibilityLabel = "AgOpenWeb",
            };
            logo.WidthAnchor.ConstraintEqualTo(AgOpenWeb.RemoteServer.StartupSplash.LogoSize).Active = true;
            logo.HeightAnchor.ConstraintEqualTo(AgOpenWeb.RemoteServer.StartupSplash.LogoSize).Active = true;
            return logo;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[App] Splash logo not shown: {ex.Message}");
            return null;
        }
    }

    private async Task StartBackendThenNavigateAsync()
    {
        try
        {
            // Build DI. The platform extension registers a HostLoopDispatcher as the UI-thread
            // stand-in and NullMapService (the browser/CanvasKit client renders the map).
            var services = new ServiceCollection();
            services.AddAgOpenWebServices();
            var provider = services.BuildServiceProvider();
            AppDelegate.Services = provider;

            // Start the backend off the UI thread; point the WebView at it once it's bound.
            _backend = await Task.Run(() =>
                AgOpenWeb.RemoteWiring.WebBackend.StartAsync(provider, new IosImageryCapture()));
            _port = _backend.Server.Port;
            Console.WriteLine($"[App] Backend up; WebView -> http://localhost:{_port}/ (all-in-one).");
            BeginInvokeOnMainThread(Navigate);
        }
        catch (Exception ex)
        {
            // Console (not Debug) so it shows in a Release device console (devicectl --console).
            Console.WriteLine($"[App] Backend start FAILED: {ex}");
            BeginInvokeOnMainThread(() => ShowSplashError(ex.GetBaseException().Message));
        }
    }

    // Main thread.
    private void Navigate()
    {
        if (_web == null || _loaded) return;
        _attempts++;
        Console.WriteLine($"[App] navigate attempt {_attempts} → http://localhost:{_port}/");
        _web.LoadRequest(new NSUrlRequest(new NSUrl($"http://localhost:{_port}/")));
    }

    private void OnLoadFinished()
    {
        _loaded = true;
        if (_splash != null) _splash.Hidden = true;
        KeepScreenOn();
    }

    private void OnLoadFailed(string reason)
    {
        Console.WriteLine($"[App] load failed (attempt {_attempts}): {reason}");
        if (_attempts >= MaxAttempts)
        {
            ShowSplashError($"the web UI did not load after {MaxAttempts} attempts ({reason})");
            return;
        }
        Task.Delay(RetryDelayMs).ContinueWith(_ => BeginInvokeOnMainThread(Navigate));
    }

    // Replace the splash text with a real message, so a startup failure tells the user (and a
    // bug report) something actionable instead of a frozen "Starting…".
    private void ShowSplashError(string? reason)
    {
        if (_splash == null || _splashText == null) return;
        _splashText.Text = $"AgOpenWeb could not start.\n\n{reason}\n\nClose the app and open it again.";
        // The reason without the logo: the stack is centred with nothing holding it on the screen, and the
        // logo above a long reason pushed the text off it (StartupSplash). A hidden arranged view leaves
        // the stack, so the text alone is centred.
        if (_splashLogo != null) _splashLogo.Hidden = true;
        _splash.Hidden = false;
    }

    // A guidance screen must never sleep mid-pass, so hold it awake once the web UI is up. iOS
    // only honours this in the foreground and can drop it across a background/foreground cycle,
    // so re-assert it each time the app becomes active.
    private void KeepScreenOn()
    {
        UIApplication.SharedApplication.IdleTimerDisabled = true;
        _becameActiveObserver ??= UIApplication.Notifications.ObserveDidBecomeActive(
            (_, _) => UIApplication.SharedApplication.IdleTimerDisabled = true);
    }

    private static bool IsLocalApp(NSUrl? url, int port) =>
        url != null && (url.Host == "localhost" || url.Host == "127.0.0.1") && url.Port == port;

    private static void OpenExternally(NSUrl url)
    {
        UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), null);
    }

    /// <summary>Keeps the local app in the view, sends other links to the system browser, and
    /// reports main-frame load results for the retry loop.</summary>
    private sealed class NavigationDelegate : WKNavigationDelegate
    {
        private readonly LauncherViewController _owner;
        public NavigationDelegate(LauncherViewController owner) => _owner = owner;

        public override void DecidePolicy(WKWebView webView, WKNavigationAction navigationAction, Action<WKNavigationActionPolicy> decisionHandler)
        {
            var url = navigationAction.Request.Url;
            if (navigationAction.TargetFrame?.MainFrame == true && !IsLocalApp(url, _owner._port) && url != null)
            {
                OpenExternally(url);
                decisionHandler(WKNavigationActionPolicy.Cancel);
                return;
            }
            decisionHandler(WKNavigationActionPolicy.Allow);
        }

        public override void DidFinishNavigation(WKWebView webView, WKNavigation navigation) => _owner.OnLoadFinished();

        public override void DidFailProvisionalNavigation(WKWebView webView, WKNavigation navigation, NSError error)
            => _owner.OnLoadFailed(error.LocalizedDescription);

        public override void DidFailNavigation(WKWebView webView, WKNavigation navigation, NSError error)
            => _owner.OnLoadFailed(error.LocalizedDescription);

        // The web content process died (memory pressure): reload rather than show a blank view.
        public override void ContentProcessDidTerminate(WKWebView webView)
        {
            Console.WriteLine("[App] web content process terminated — reloading");
            webView.Reload();
        }
    }

    // A bug report download (/bugreports/<file>.zip on the local app). Safari can't be handed
    // this: iOS suspends the app, and its web server, once Safari comes to the front. The zip
    // is on this device already, so offer it in the share sheet (Save to Files, AirDrop, Mail).
    private bool TryShareBugReport(NSUrl url)
    {
        const string prefix = "/bugreports/";
        var path = url.Path;
        if (!IsLocalApp(url, _port) || path == null || !path.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var name = System.IO.Path.GetFileName(path[prefix.Length..]);
        var file = System.IO.Path.Combine(AgOpenWeb.Services.AppDataRoot.Documents, "BugReports", name);
        if (name.Length == 0 || !System.IO.File.Exists(file)) return true; // ours, but nothing to share

        var sheet = new UIActivityViewController(new NSObject[] { NSUrl.FromFilename(file) }, null);
        // An iPad shows the sheet as a popover, which must be anchored.
        if (sheet.PopoverPresentationController is { } pop && View is { } view)
        {
            pop.SourceView = view;
            pop.SourceRect = new CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 0, 0);
            pop.PermittedArrowDirections = 0;
        }
        PresentViewController(sheet, true, null);
        return true;
    }

    /// <summary><c>window.open(url, '_blank')</c> goes to the system browser; a bug report
    /// download goes to the share sheet.</summary>
    private sealed class UiDelegate : WKUIDelegate
    {
        private readonly LauncherViewController _owner;
        public UiDelegate(LauncherViewController owner) => _owner = owner;

        public override WKWebView? CreateWebView(WKWebView webView, WKWebViewConfiguration configuration, WKNavigationAction navigationAction, WKWindowFeatures windowFeatures)
        {
            var url = navigationAction.Request.Url;
            if (url != null && !_owner.TryShareBugReport(url)) OpenExternally(url);
            return null;
        }
    }
}
