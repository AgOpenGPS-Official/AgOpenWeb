// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.ViewModels;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>#106 / #112: free-drive steering is limited by the vehicle max steer angle, not a fixed ±40°.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class FreeDriveLimitTests
{
    [TestCase(25, 40, 25)]
    [TestCase(25, -40, -25)]
    [TestCase(50, 45, 45)] // above the old ±40 cap, within the vehicle limit
    public void FreeDriveAngle_IsClampedToVehicleMaxSteerAngle(double max, double requested, double expected)
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        store.Vehicle.MaxSteerAngle = max;
        var cfg = Substitute.For<IConfigurationService>();
        cfg.Store.Returns(store);
        var vm = new AutoSteerConfigViewModel(cfg);

        vm.FreeDriveSteerAngle = requested;

        Assert.That(vm.FreeDriveSteerAngle, Is.EqualTo(expected));
    }

    /// <summary>On with AutoSteer, Free Drive went on turning the wheels when a runaway or a sensor took AutoSteer off.</summary>
    [Test]
    public void Free_Drive_is_not_put_on_with_AutoSteer_on_and_can_always_be_put_off()
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var cfg = Substitute.For<IConfigurationService>();
        cfg.Store.Returns(store);
        var autoSteer = Substitute.For<IAutoSteerService>();
        var vm = new AutoSteerConfigViewModel(cfg, null, autoSteer);

        autoSteer.IsEngaged.Returns(true);
        Assert.That(vm.ToggleFreeDriveCommand.CanExecute(null), Is.False);

        autoSteer.IsEngaged.Returns(false);
        Assert.That(vm.ToggleFreeDriveCommand.CanExecute(null), Is.True);
        vm.ToggleFreeDriveCommand.Execute(null);
        autoSteer.IsEngaged.Returns(true);
        Assert.That(vm.ToggleFreeDriveCommand.CanExecute(null), Is.True, "off again");
    }

    /// <summary>The module's last answer to Free Drive is read after its end, and was taken for the operator's press.</summary>
    [Test]
    public void The_module_may_still_be_answering_Free_Drive_for_a_second_after_its_end()
    {
        long now = Stopwatch.Frequency;
        var udp = Substitute.For<IUdpCommunicationService>();
        var steer = new AutoSteerService(Substitute.For<ITrackGuidanceService>(), udp, Substitute.For<IGpsService>(), new ConfigurationStore())
            { FreeDriveTicks = () => now };

        steer.DisableFreeDrive(); // as the steer wizard's end does, on or not
        Assert.That(steer.IsAnsweringFreeDrive, Is.False, "none was on");

        steer.EnableFreeDrive();
        now += 60 * Stopwatch.Frequency;
        Assert.That(steer.IsAnsweringFreeDrive, Is.True);
        steer.DisableFreeDrive();
        now += Stopwatch.Frequency * 9 / 10;
        Assert.That((steer.IsInFreeDriveMode, steer.IsAnsweringFreeDrive), Is.EqualTo((false, true)));
        now += Stopwatch.Frequency / 5;
        Assert.That(steer.IsAnsweringFreeDrive, Is.False);
    }
}
