// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using Foundation;
using Microsoft.Extensions.DependencyInjection;
using UIKit;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.iOS;

/// <summary>
/// The iOS head is an all-in-one thin launcher: it boots the platform-agnostic guidance
/// backend (<see cref="AgOpenWeb.RemoteWiring.WebBackend"/>) in-process and fills the screen
/// with a <c>WKWebView</c> pointed at the local web UI (<see cref="LauncherViewController"/>).
/// There is no native UI. The host also binds 0.0.0.0, so other devices on the LAN can connect.
/// The window is the scene's (<see cref="SceneDelegate"/>): apps built with the iOS 27 SDK must use
/// the scene lifecycle.
/// </summary>
[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate
{
    /// <summary>The DI provider — read to save config + state when the app is backgrounded
    /// or terminated. Set by <see cref="LauncherViewController"/> before the backend starts.</summary>
    public static IServiceProvider? Services { get; internal set; }

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;

    // Landscape only: a guidance screen is used sideways in the cab.
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations(UIApplication application, UIWindow? forWindow)
        => UIInterfaceOrientationMask.Landscape;

    // Going to the background is the scene's event (SceneDelegate.DidEnterBackground); termination
    // is still the app's.
    public override void WillTerminate(UIApplication application) => SaveAppState();

    internal static void SaveAppState()
    {
        try
        {
            var services = Services;
            if (services == null) return;

            services.GetRequiredService<IConfigurationService>().SaveAppSettings();
            services.GetRequiredService<IPersistentStateService>().Save();
            services.GetRequiredService<ISettingsService>().FlushWrites(TimeSpan.FromSeconds(4)); // saved off the host loop (#1245)
            Console.WriteLine("[AppDelegate] Saved configuration on app background/terminate");

            // The open field, as a close would save it: coverage to its job's folder (worked with
            // no job, to a new job), tracks, tram, field.geojson. This used to write the coverage
            // to the field's root folder, which the job loader never reads.
            var vm = services.GetService<AgOpenWeb.ViewModels.MainViewModel>();
            if (vm != null && vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(4)))
                Console.WriteLine("[AppDelegate] Saved the open field on app background/terminate");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AppDelegate] Error saving app state: {ex.Message}");
        }
    }
}
