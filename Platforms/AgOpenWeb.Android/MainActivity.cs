// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Views.InputMethods;
using Android.Webkit;
using Android.Widget;
using Android.Window;
using Microsoft.Extensions.DependencyInjection;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Android;

/// <summary>
/// The Android head is an all-in-one thin launcher: there is no native UI. The foreground
/// <see cref="BackendService"/> owns the in-process guidance host (<see cref="AndroidBackendHost"/>)
/// on its own host-loop thread so it survives this Activity backgrounding; the Activity just
/// shows a full-screen <see cref="WebView"/> pointed at the local web app once the host is bound.
/// </summary>
[Activity(
    Label = "AgOpenWeb",
    Theme = "@style/MyTheme.NoActionBar",
    // The launcher icon: the logo (mipmap-*/icon.png, and over white from Android 8: icon.xml).
    Icon = "@mipmap/icon",
    MainLauncher = true,
    // One copy, however it's started (an adb or shortcut launch, Samsung split screen or
    // pop-up): a second would load its own page and contend for control.
    LaunchMode = LaunchMode.SingleTask,
    // Handled here, so none of these restarts the Activity (and reloads the page).
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : Activity
{
    /// <summary>The live activity, so the WebView's JS→native bridge can reach the IME.</summary>
    public static MainActivity? Instance { get; private set; }

    // The in-process host binds :5174 from the foreground BackendService, which may still be
    // starting (cold start) or restarting (the Activity can outlive a stopped host, leaving the
    // static HostReady signal stale). So we don't navigate on a timer: we PROBE the port until
    // it accepts a connection, and only then navigate (issue #73).
    private const int LauncherPort = 5174;

    // How long to wait for the host to start accepting before giving up and showing an error.
    // A freshly booted device with cold caches took ~21 s to bind in the #73 repro, so this is
    // deliberately generous — waiting is always better than parking on a dead error page.
    private const int HostWaitSeconds = 120;
    private const int ProbeIntervalMs = 250;
    private const int ProbeTimeoutMs = 1000;
    // How long one navigation gets to finish before we give up on it and retry. Generous on
    // purpose: a short fixed watchdog re-navigates on top of a load that is merely slow, which on
    // a slow device thrashes (each retry restarts the load) instead of converging.
    private const int NavTimeoutMs = 15000;
    private const int RetryDelayMs = 1000;
    private const int MaxAttempts = 10;

    private WebView? _web;
    private View? _splash;
    private View? _splashLogo;
    private TextView? _splashText;
    private FrameLayout? _root;
    // Android's status and navigation bars shown by the operator (the full screen button, WebScreenBridge).
    // Written by the web view's bridge thread, read on the UI thread.
    private static volatile bool _barsShown;
    private bool _destroyed;
    private BackCallback? _backCallback;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Instance = this;
        _barsShown = false; // each start of the window opens full screen, as before

        BuildContent();

        // Start the foreground service that owns the in-process guidance host so it survives
        // this Activity backgrounding. The web app is the only UI.
        RequestNotificationPermissionIfNeeded();
        BackendService.Start(this);

        // Enable immersive full-screen mode
        EnableImmersiveMode();

        // A guidance screen must never sleep mid-pass. FLAG_KEEP_SCREEN_ON only holds while this
        // Activity's window is visible, so backgrounding the app releases it.
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        // Back asks before exiting. From Android 13 the system delivers Back through this
        // callback (OnBackPressed is no longer called once predictive back is on).
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            _backCallback = new BackCallback(ConfirmExit);
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0 /* PRIORITY_DEFAULT */, _backCallback);
        }

        _ = DriveAsync();
    }

    // A full-screen WebView with a splash on top until the page has loaded.
    private void BuildContent()
    {
#if DEBUG
        WebView.SetWebContentsDebuggingEnabled(true); // chrome://inspect
#endif
        var web = CreateWebView();

        // The app's logo above the text, as on iOS and the desktop window (StartupSplash).
        var splash = new LinearLayout(this) { Orientation = global::Android.Widget.Orientation.Vertical };
        splash.SetGravity(GravityFlags.Center);
        splash.SetBackgroundColor(global::Android.Graphics.Color.ParseColor(AgOpenWeb.RemoteServer.StartupSplash.Background));
        splash.SetPadding(48, 48, 48, 48);
        splash.Clickable = true; // taps must not fall through to the page behind
        var logo = SplashLogo();
        if (logo != null)
        {
            int size = Dp(AgOpenWeb.RemoteServer.StartupSplash.LogoSize);
            splash.AddView(logo, new LinearLayout.LayoutParams(size, size) { BottomMargin = Dp(AgOpenWeb.RemoteServer.StartupSplash.LogoGap) });
        }
        var splashText = new TextView(this)
        {
            Text = AgOpenWeb.RemoteServer.StartupSplash.StartingText,
            Gravity = GravityFlags.Center,
        };
        splashText.SetTextColor(global::Android.Graphics.Color.White);
        splashText.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 16);
        splash.AddView(splashText, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

        var match = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        var root = new FrameLayout(this);
        root.AddView(web, match);
        root.AddView(splash, match);
        // With Android's bars shown the page sits between them, not under them (WebScreenBridge).
        root.SetOnApplyWindowInsetsListener(new BarsInsetsListener());
        SetContentView(root);
        _root = root;

        _web = web;
        _splash = splash;
        _splashLogo = logo;
        _splashText = splashText;
    }

    /// <summary>The app's logo for the splash (StartupSplash.Logo), or null when it can't be read or
    /// decoded: the splash then shows its text alone, and the app starts as before.</summary>
    private ImageView? SplashLogo()
    {
        try
        {
            var png = AgOpenWeb.RemoteServer.StartupSplash.Logo;
            if (png == null) return null;
            var bitmap = global::Android.Graphics.BitmapFactory.DecodeByteArray(png, 0, png.Length);
            if (bitmap == null) return null;
            var logo = new ImageView(this) { ContentDescription = "AgOpenWeb" };
            logo.SetImageBitmap(bitmap); // ImageView fits it in its box (FIT_CENTER)
            return logo;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Launcher] splash logo not shown: {ex.Message}");
            return null;
        }
    }

    private int Dp(int dp) => (int)Math.Round(dp * (Resources?.DisplayMetrics?.Density ?? 1f));

    private WebView CreateWebView()
    {
        var web = new WebView(this);
        var s = web.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.MediaPlaybackRequiresUserGesture = false; // alarms must sound before the first tap
        s.LoadWithOverviewMode = true;
        s.UseWideViewPort = true;
        s.TextZoom = 100; // the system font-size setting must not scale the UI
        s.SetSupportMultipleWindows(true); // window.open → LauncherWebChromeClient.OnCreateWindow
        s.JavaScriptCanOpenWindowsAutomatically = true;
        web.SetBackgroundColor(global::Android.Graphics.Color.ParseColor("#0b1020"));
        web.SetWebViewClient(new LauncherWebViewClient(LauncherPort, OnLoadFinished, OnRenderProcessGone));
        _chromeClient = new LauncherWebChromeClient(this);
        web.SetWebChromeClient(_chromeClient);
        // window.agnative.hideKeyboard(). Must be added before the first load.
        web.AddJavascriptInterface(new WebKeyboardBridge(), "agnative");
        // window.agscreen: the full screen button shows and hides Android's bars. From Android 11 only, where the
        // app hides them (EnableImmersiveMode); before it the button asks the web view, as before.
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            web.AddJavascriptInterface(new WebScreenBridge(), "agscreen");
        return web;
    }

    // UI thread. The page's renderer died, and a WebView can't be used again after that: swap in
    // a new one and load the page. The guidance host lives in this process and keeps running;
    // the page coming back reconnects to it (its deadman will have turned AutoSteer and the
    // sections off, as for any lost connection).
    private void OnRenderProcessGone(WebView dead)
    {
        var root = dead.Parent as ViewGroup;
        root?.RemoveView(dead);
        dead.Destroy();
        if (_destroyed || !ReferenceEquals(dead, _web) || root == null) return;

        var web = CreateWebView();
        root.AddView(web, 0, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _web = web;
        web.LoadUrl($"http://localhost:{LauncherPort}/");
    }

    // ---- startup: wait for the host, then load the page --------------------------------------

    private bool _loaded;
    private bool _hostUp;
    private int _attempts;
    // Lets the drive loop await THIS navigation's outcome instead of guessing on a timer; swapped
    // per attempt so a late result from a superseded navigation can't satisfy the current one.
    private TaskCompletionSource<bool>? _pending;

    // UI thread (WebViewClient callback). A finished load only counts once the port probe has
    // actually seen the host accepting.
    private void OnLoadFinished(bool success)
    {
        Console.WriteLine($"[Launcher] load finished success={success} hostUp={_hostUp} attempt={_attempts}");
        if (success && _hostUp && !_loaded)
        {
            _loaded = true;
            if (_splash != null) _splash.Visibility = ViewStates.Gone;
        }
        _pending?.TrySetResult(success);
    }

    /// <summary>
    /// Ground truth for "is the guidance host serving?": can we open a TCP connection to it.
    /// Unlike <see cref="BackendService.HostReady"/> this can't be stale (that TCS is static and
    /// survives a host restart within the same process).
    /// </summary>
    private static async Task<bool> IsHostAcceptingAsync()
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = new System.Threading.CancellationTokenSource(ProbeTimeoutMs);
            await client.ConnectAsync(System.Net.IPAddress.Loopback, LauncherPort, cts.Token)
                .ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            // Connection refused (host not bound yet) / timeout / cancellation — all mean "not up".
            return false;
        }
    }

    private async Task DriveAsync()
    {
        // 1. Wait for the host to actually accept connections.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!_destroyed && sw.Elapsed < TimeSpan.FromSeconds(HostWaitSeconds))
        {
            if (await IsHostAcceptingAsync().ConfigureAwait(false)) { _hostUp = true; break; }
            if (BackendService.HostReady.Task.IsFaulted) break;   // host start blew up; report it
            await Task.Delay(ProbeIntervalMs).ConfigureAwait(false);
        }
        if (_destroyed) return;

        if (!_hostUp)
        {
            var reason = BackendService.HostReady.Task.IsFaulted
                ? BackendService.HostReady.Task.Exception?.GetBaseException().Message
                : $"the guidance host did not start within {HostWaitSeconds} s";
            Console.WriteLine($"[Launcher] host never came up: {reason}");
            RunOnUiThread(() => ShowSplashError(reason));
            return;
        }

        Console.WriteLine($"[Launcher] host accepting on :{LauncherPort} after {sw.Elapsed.TotalSeconds:F1}s");

        // 2. Navigate, retrying until a load is confirmed. Re-probe between attempts so a host
        //    that restarted under us flips _hostUp back off and we don't latch on an error page.
        var url = $"http://localhost:{LauncherPort}/";
        while (!_loaded && !_destroyed && _attempts < MaxAttempts)
        {
            _attempts++;
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = pending;

            Console.WriteLine($"[Launcher] navigate attempt {_attempts} → {url}");
            RunOnUiThread(() =>
            {
                try { _web?.LoadUrl(url); }
                catch (Exception ex) { Console.WriteLine($"[Launcher] navigate threw: {ex.Message}"); }
            });

            // Wait for this navigation to actually finish (or to stall past the timeout).
            await Task.WhenAny(pending.Task, Task.Delay(NavTimeoutMs)).ConfigureAwait(false);
            if (_loaded) return;

            // Failed or stalled: re-probe (the host may have gone away or restarted) and retry.
            _hostUp = await IsHostAcceptingAsync().ConfigureAwait(false);
            await Task.Delay(RetryDelayMs).ConfigureAwait(false);
        }

        if (!_loaded && !_destroyed)
            RunOnUiThread(() => ShowSplashError($"the web UI did not load after {MaxAttempts} attempts"));
    }

    // Replace the splash text with a real message. Without this a startup failure leaves either a
    // frozen "Starting AgOpenWeb…" or the WebView's own error page, neither of which tells the
    // user (or a bug report) anything actionable.
    private void ShowSplashError(string? reason)
    {
        if (_splash == null || _splashText == null) return;
        _splashText.Text = $"AgOpenWeb could not start.\n\n{reason}\n\nClose the app and open it again.";
        // The reason without the logo: the splash is centred with nothing holding it on the screen, and
        // the logo above a long reason pushed the text off it (StartupSplash).
        if (_splashLogo != null) _splashLogo.Visibility = ViewStates.Gone;
        _splash.Visibility = ViewStates.Visible;
    }

    // ---- Back: ask before exiting -------------------------------------------------------------

#pragma warning disable CS0672, CA1422 // OnBackPressed is the only hook before Android 13
    public override void OnBackPressed() => ConfirmExit();
#pragma warning restore CS0672, CA1422

    private void ConfirmExit()
    {
        new AlertDialog.Builder(this)
            .SetTitle("Exit AgOpenWeb?")!
            .SetMessage("Guidance stops, and other devices lose the web view.")!
            .SetPositiveButton("Exit", (_, _) => Exit())!
            .SetNegativeButton("Cancel", (_, _) => EnableImmersiveMode())!
            .SetOnCancelListener(new CancelListener(EnableImmersiveMode))!
            .Show();
    }

    // Stops the guidance host as well (BackendService.OnDestroy saves config, state and
    // coverage). Dismissing the app from Recents still leaves the host running.
    private void Exit()
    {
        SaveAppState();
        BackendService.Stop(this);
        FinishAndRemoveTask();
    }

    private sealed class BackCallback(Action onBack) : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked() => onBack();
    }

    private sealed class CancelListener(Action onCancel) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => onCancel();
    }

    // ---- keyboard, permissions, lifecycle -----------------------------------------------------

    /// <summary>Whether the operator has Android's bars shown (<see cref="WebScreenBridge"/>).</summary>
    public static bool SystemBarsShown => _barsShown;

    /// <summary>Show or hide Android's status and navigation bars, from the page's full screen button
    /// (<see cref="WebScreenBridge"/>, called on the web view's bridge thread). Shown, they stay until the
    /// button hides them again or the app's window starts again; hidden, as the app starts: full screen, a swipe from
    /// the edge showing them for a moment.</summary>
    public static void ShowSystemBars(bool show)
    {
        _barsShown = show;
        var act = Instance;
        if (act == null) return;
        act.RunOnUiThread(() =>
        {
            act.EnableImmersiveMode();
            act._root?.RequestApplyInsets();
        });
    }

    // The root's padding: Android's bars and the camera cutout while the operator has the bars shown, none while they are
    // hidden (a bar swiped in for a moment lies over the page, as before). Edge to edge is the rule from Android 15, so
    // the window no longer makes room for the bars itself. The insets the padding takes are used up there: handed on,
    // the web view gave them to the page as its safe-area insets too, and the page's bars moved in by as much again (a
    // strip of map above the page's top bar on a tablet; the page also sets them to none, html.android-bars).
    private sealed class BarsInsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            if (_barsShown && OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
                return WindowInsets.Consumed;
            }
            v.SetPadding(0, 0, 0, 0);
            return insets;
        }
    }

    /// <summary>Lower the soft keyboard via the IME. A WebView input's JS blur() does NOT
    /// dismiss the Android keyboard — only InputMethodManager can — so the web app calls
    /// <c>window.agnative.hideKeyboard()</c> (<see cref="WebKeyboardBridge"/>), which lands here.</summary>
    public static void HideSoftKeyboard()
    {
        var act = Instance;
        if (act == null) return;
        act.RunOnUiThread(() =>
        {
            try
            {
                var imm = (InputMethodManager?)act.GetSystemService(Context.InputMethodService);
                var view = act.CurrentFocus ?? act.Window?.DecorView;
                if (imm != null && view != null)
                    imm.HideSoftInputFromWindow(view.WindowToken, HideSoftInputFlags.None);
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainActivity] HideSoftKeyboard failed: {ex.Message}");
            }
        });
    }

    // Android 13+ (API 33) gates notification display behind a runtime permission; without it
    // the foreground-service notification is suppressed (the service still runs). Best-effort.
    private void RequestNotificationPermissionIfNeeded()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        try
        {
            const string perm = global::Android.Manifest.Permission.PostNotifications;
            if (CheckSelfPermission(perm) != global::Android.Content.PM.Permission.Granted)
                RequestPermissions(new[] { perm }, 1001);
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainActivity] notif permission request failed: {ex.Message}");
        }
    }

    private LauncherWebChromeClient? _chromeClient;

    // The system file picker's answer (bug report attachments) goes back to the page.
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == LauncherWebChromeClient.FileChooserRequest)
            _chromeClient?.OnFileChosen(resultCode, data);
    }

        protected override void OnResume()
    {
        base.OnResume();

        // Re-enable immersive mode when returning to the app
        EnableImmersiveMode();
    }

    protected override void OnPause()
    {
        base.OnPause();

        // Save app state when going to background
        SaveAppState();
    }

    protected override void OnStop()
    {
        base.OnStop();

        // Also save on stop in case OnPause wasn't enough
        SaveAppState();
    }

    protected override void OnDestroy()
    {
        _destroyed = true;
        if (_backCallback != null && OperatingSystem.IsAndroidVersionAtLeast(33))
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
        if (Instance == this) Instance = null;
        _web?.Destroy();
        _web = null;
        base.OnDestroy();
    }

    private static void SaveAppState()
    {
        try
        {
            // Save settings to ConfigurationStore and disk
            var services = AndroidApp.Services;
            if (services != null)
            {
                services.GetService<IConfigurationService>()?.SaveAppSettings();
                services.GetService<IPersistentStateService>()?.Save();
            }
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainActivity] Error saving app state: {ex.Message}");
        }
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);

        // Re-enable immersive mode when window gains focus
        if (hasFocus)
        {
            EnableImmersiveMode();
        }
    }

    private void EnableImmersiveMode()
    {
        if (Window == null) return;

        // Enable immersive full-screen mode (requires Android 11+ / API 30+), unless the operator has the bars shown
        // (the full screen button, WebScreenBridge).
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            Window.SetDecorFitsSystemWindows(false);
            var controller = Window.InsetsController;
            if (controller != null)
            {
                if (_barsShown)
                {
                    controller.Show(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
                    return;
                }
                controller.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
                controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            }
        }
    }
}
