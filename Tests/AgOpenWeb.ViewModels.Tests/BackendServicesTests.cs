// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The container the heads build: <see cref="BackendServices.AddBackendServices"/> with what a
/// head adds of its own (here stand-ins), the real graph that every other view model test
/// replaces with a builder of stand-ins. Each registration resolves, the view model is built
/// from it once, and <see cref="WebBackend.WireCrossServices"/> runs on it. Nothing is started
/// (that opens the UDP port).
/// </summary>
[TestFixture]
[NonParallelizable] // the backend's state lease sets the statics (ConfigurationStore.Instance)
public class BackendServicesTests
{
    private string _dataRoot = null!;
    private string? _dataRootBefore;

    [SetUp]
    public void SetUp()
    {
        _dataRootBefore = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        _dataRoot = Path.Combine(Path.GetTempPath(), "aow-backend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRoot); // not the developer's own settings
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRootBefore);
        try { Directory.Delete(_dataRoot, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    private static ServiceProvider Build(Action<IServiceCollection>? standIns = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackendServices();
        // What each head registers of its own.
        services.AddSingleton<ILocalNetworkInfoProvider, SystemLocalNetworkInfoProvider>();
        services.AddSingleton<AgOpenWeb.Services.Network.INetworkWatcher, AgOpenWeb.Services.Network.NetworkWatcher>();
        services.AddSingleton<IBatteryService, AgOpenWeb.Services.Battery.NullBatteryService>();
        standIns?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Test]
    public void Every_shared_registration_resolves()
    {
        var shared = new ServiceCollection().AddBackendServices();
        using var sp = Build();
        foreach (var d in shared.Where(d => !d.ServiceType.ContainsGenericParameters))
            Assert.That(sp.GetService(d.ServiceType), Is.Not.Null, d.ServiceType.FullName);
    }

    [Test]
    public void The_view_model_is_built_once_from_the_real_services()
    {
        using var sp = Build();
        sp.GetRequiredService<ISettingsService>().Load();
        sp.GetRequiredService<IConfigurationService>().LoadAppSettings();
        sp.GetRequiredService<IPersistentStateService>().Load();
        WebBackend.WireCrossServices(sp);

        var vm = sp.GetRequiredService<MainViewModel>();
        Assert.That(sp.GetRequiredService<MainViewModel>(), Is.SameAs(vm), "one view model per backend");
        Assert.That(vm.State, Is.SameAs(sp.GetRequiredService<AgOpenWeb.Models.State.ApplicationState>()),
            "the view model shows the backend's state");
    }

    // #1098: the reporter hears only what the store refuses after it is made. StartAsync has to
    // make it before appsettings.json is read; made later (WireCrossServices), the bad values are
    // still kept out, but neither the log nor the operator is told.
    [Test]
    public void A_bad_value_in_appsettings_json_is_told_to_the_first_screen()
    {
        // The start ends at the persistent state, the step after the settings: no port is opened.
        var persistent = Substitute.For<IPersistentStateService>();
        persistent.Load().Returns(_ => throw new StartEndsHere());
        using var sp = Build(services => services.AddSingleton(persistent));
        string file = sp.GetRequiredService<ISettingsService>().GetSettingsFilePath();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{ "nightStartHour": 99, "dayStartHour": 5 }""");

        Assert.ThrowsAsync<StartEndsHere>(() => WebBackend.StartAsync(sp, Substitute.For<IBoundaryImageryCapture>()));

        var display = sp.GetRequiredService<ConfigurationStore>().Display;
        Assert.That(display.DayStartHour, Is.EqualTo(5), "the file was read");
        Assert.That(display.NightStartHour, Is.EqualTo(new ConfigurationStore().Display.NightStartHour), "the bad value is kept out");

        var told = new List<string>();
        sp.GetRequiredService<SettingRefusalReporter>().Tell(told.Add); // as the web server does, once it is up
        Assert.That(told, Has.Count.EqualTo(1), "one notice for the file");
        Assert.That(told[0], Does.Contain("appsettings.json").And.Contain("Night starts").And.Contain("99"));
    }

    private sealed class StartEndsHere : Exception;
}
