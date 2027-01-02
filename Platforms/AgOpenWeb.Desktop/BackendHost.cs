// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using AgOpenWeb.Desktop.DependencyInjection;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgOpenWeb.Desktop;

/// <summary>
/// The display-less guidance backend — DI + control loops + the embedded browser server —
/// factored out of <see cref="HeadlessHost"/> so BOTH the systemd/console daemon
/// (HeadlessHost) and the in-process Windows launcher (<see cref="Launcher.LauncherWindow"/>)
/// drive the same lifecycle. There is exactly one of these alive at a time.
///
/// Reproduces the non-UI half of <see cref="App.OnFrameworkInitializationCompleted"/>: build
/// DI (UI-thread role played by a single <see cref="HostLoopDispatcher"/>), load
/// settings/config/state, construct the single <c>MainViewModel</c> (which starts the 100 Hz
/// control loop + render-pull/status timers on the host loop), start the RemoteServer, and
/// wire its command handler + projectors to the VM via <see cref="App.WireRemoteServer"/>.
///
/// The daemon awaits <see cref="WaitForShutdownAsync"/> (SIGTERM/Ctrl-C via the generic host
/// lifetime); the launcher calls <see cref="StopAsync"/> from a button. Both routes fire the
/// ApplicationStopping save (config + state) BEFORE the provider is disposed.
/// </summary>
internal sealed class BackendHost
{
    private HostLoopDispatcher? _hostLoop;
    private IHost? _host;
    private AgOpenWeb.RemoteServer.RemoteServerHost? _remoteServer;

    /// <summary>Done when a stop has saved everything; an app that closes waits for it.</summary>
    public AgOpenWeb.RemoteWiring.ExitSave ExitSave { get; } = new();

    /// <summary>True once <see cref="StartAsync"/> has completed and before <see cref="StopAsync"/>.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>The embedded server (status readouts: <c>Port</c>, <c>ClientCount</c>). Null until started.</summary>
    public AgOpenWeb.RemoteServer.RemoteServerHost? Server => _remoteServer;

    /// <summary>Build DI, load persisted state, construct the VM, start + wire the RemoteServer,
    /// then start the generic host. Returns once the backend is live and serving.</summary>
    public async Task StartAsync(string[] args)
    {
        if (IsRunning) return;

        // The single host-loop thread that stands in for the Avalonia UI thread.
        var hostLoop = new HostLoopDispatcher();

        var host = Host.CreateDefaultBuilder(args)
            // Under a systemd Type=notify service: SystemdLifetime (SIGTERM + READY=1) +
            // journald log format. No-op off systemd (so the console daemon keeps
            // ConsoleLifetime, and the Windows launcher just gets the default lifetime,
            // which it never waits on — it drives stop from a button).
            .UseSystemd()
            // Windows counterpart: when launched by the Service Control Manager (the
            // deploy/windows install-service.ps1 registers the exe with --headless),
            // WindowsServiceLifetime handles SCM start/stop + logs to the Event Log.
            // No-op when not run as a service (console daemon / launcher / macOS / Linux).
            .UseWindowsService()
            .ConfigureServices(services =>
            {
                services.AddAgOpenWebServices();

                // Headless overrides (last registration wins). The Avalonia-backed
                // dispatcher/timer and SkiaMapControl MapService from AddAgOpenWebServices
                // are never resolved on this path.
                services.AddSingleton(hostLoop);
                services.AddSingleton<IUiDispatcher>(hostLoop);
                services.AddSingleton<IUiTimerFactory>(hostLoop);
                services.AddSingleton<IMapService, NullMapService>();

                // Pets the systemd hardware watchdog (WatchdogSec) via sd_notify; no-op
                // when not under a watchdog-enabled systemd service.
                services.AddHostedService<SystemdWatchdogService>();
            })
            .Build();

        var sp = host.Services;

        // Load state, build the VM, start + wire the embedded server — the shared,
        // platform-agnostic sequence (identical on the daemon, the WebView launcher,
        // and the mobile heads). hostLoop is registered as IUiDispatcher, so WebBackend
        // posts the wiring onto it just like the old windowed Avalonia UI thread.
        var backend = await AgOpenWeb.RemoteWiring.WebBackend.StartAsync(sp, new DesktopImageryCapture());
        var remoteServer = backend.Server;

        var configService = sp.GetRequiredService<IConfigurationService>();
        var persistentState = sp.GetRequiredService<IPersistentStateService>();
        var settingsService = sp.GetRequiredService<ISettingsService>();
        var virtualTerminal = sp.GetService<IVirtualTerminalService>() as IDisposable;

        // Persist config + state and stop the embedded server during ApplicationStopping,
        // which fires WHILE the provider is still alive (a save after the provider is
        // disposed throws). Registered first so it completes before the host tears down.
        // Uses captured locals only.
        var lifetime = sp.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Register(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Step(string what, Action act)
            {
                try { act(); } catch (Exception ex) { Console.WriteLine($"[backend] {what} failed: {ex.Message}"); }
                Console.WriteLine($"[backend]   {what}: {clock.ElapsedMilliseconds} ms");
            }
            Console.WriteLine("[backend] shutting down — saving config + state…");
            // The VT stack first: its native thread steps AgIsoStack, and if the process exits
            // with it still running (macOS quits once the window is gone), it locks a mutex
            // the C++ static destructors have already torn down and the app aborts.
            Step("VT stack stop", () => virtualTerminal?.Dispose());
            // The open field first, as a close would save it (coverage to its job; worked with
            // no job, to a new one), while the host loop is still running.
            Step("save profiles + field", () => backend.ViewModel.SaveOpenFieldForExit(AgOpenWeb.RemoteWiring.ExitSave.FieldLimit));
            Step("save config", configService.SaveAppSettings);
            Step("save state", () => persistentState.Save());
            Step("settings written", () => settingsService.FlushWrites(AgOpenWeb.RemoteWiring.ExitSave.SettingsLimit)); // saved off the host loop (#1245)
            ExitSave.Done();
            Step("web server stop", () => remoteServer.StopAsync().GetAwaiter().GetResult());
            Console.WriteLine("[backend] stopped.");
        });

        await host.StartAsync();

        _hostLoop = hostLoop;
        _host = host;
        _remoteServer = remoteServer;
        IsRunning = true;
    }

    /// <summary>Blocks until the generic host lifetime signals shutdown (SIGTERM / Ctrl-C /
    /// systemd stop). Used by the console/systemd daemon; the launcher never calls this.</summary>
    public Task WaitForShutdownAsync() =>
        _host?.WaitForShutdownAsync() ?? Task.CompletedTask;

    /// <summary>Stop the host (fires ApplicationStopping → save) and release everything.
    /// Idempotent. After this the backend can be started again with a fresh instance.</summary>
    public async Task StopAsync()
    {
        if (_host is { } host)
        {
            try { await host.StopAsync(); } catch { /* a stop fault must not wedge the caller */ }
            host.Dispose();
        }
        _hostLoop?.Dispose();
        _host = null;
        _hostLoop = null;
        _remoteServer = null;
        IsRunning = false;
    }
}
