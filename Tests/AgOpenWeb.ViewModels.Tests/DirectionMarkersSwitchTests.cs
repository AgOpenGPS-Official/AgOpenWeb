// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Direction Markers switch of Screen &amp; Alerts (#1304): the setting was saved and loaded, but no
/// command set it.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class DirectionMarkersSwitchTests
{
    [Test]
    public void The_switch_sets_the_setting_and_saves_it()
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var cfg = Substitute.For<IConfigurationService>();
        cfg.Store.Returns(store);
        Assert.That(store.Display.DirectionMarkersVisible, Is.False, "off until the operator turns it on, as AgOpenGPS");

        Assert.That(RemoteServerWiring.ApplyCheckedConfigSet(store, cfg, "display.directionMarkersVisible", "1"), Is.Null);
        Assert.That(store.Display.DirectionMarkersVisible, Is.True);
        cfg.Received(1).SaveAppSettings();

        Assert.That(RemoteServerWiring.ApplyCheckedConfigSet(store, cfg, "display.directionMarkersVisible", "0"), Is.Null);
        Assert.That(store.Display.DirectionMarkersVisible, Is.False);
    }
}
