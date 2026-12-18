// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using AgOpenWeb.ViewModels.Wizards;
using AgOpenWeb.ViewModels.Wizards.SteerWizard;
using CommunityToolkit.Mvvm.Input;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The web wizard types into the live settings (config.set), not into the step. Each step
/// checked the copy it took when it opened: a careless-operator scenario got past the
/// Dimensions step with a wheelbase of 0, the Gains step with Kp 0 and the Speed step with
/// the minimum above the maximum, and the right wheelbase typed after the wrong one was
/// refused with "Wheelbase must be at least 0.5 meters" until Back and Next again.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class SteerWizardLiveValuesTests
{
    [SetUp]
    public void SetUp() => ConfigurationStore.SetInstance(new ConfigurationStore());

    private static ConfigurationStore Store => ConfigurationStore.Instance;

    private static SteerWizardViewModel Wizard()
    {
        var c = Substitute.For<IConfigurationService>();
        c.Store.Returns(ConfigurationStore.Instance);
        return new SteerWizardViewModel(c, new InlineUiDispatcher(), Substitute.For<IAutoSteerService>());
    }

    private static T GoTo<T>(SteerWizardViewModel w) where T : WizardStepViewModel
    {
        var step = w.Steps.OfType<T>().Single();
        w.GoToStep(w.Steps.IndexOf(step));
        return step;
    }

    private static Task NextAsync(SteerWizardViewModel w) => ((IAsyncRelayCommand)w.NextCommand).ExecuteAsync(null);

    // config.set as the web sends it: the store refuses a value no setting takes (#1098), whatever the step checks.
    private static string? ConfigSet(Action write)
    {
        using var sent = SettingSource.Command(Store, "config.set");
        write();
        return sent.Refused.SingleOrDefault()?.Reason;
    }

    [Test]
    public void A_wheelbase_typed_in_as_0_is_refused()
    {
        var w = Wizard();
        GoTo<VehicleDimensionsStepViewModel>(w);

        Assert.That(ConfigSet(() => Store.Vehicle.Wheelbase = 0), Is.EqualTo("Wheelbase must be 0.5 to 20 m (not 0 m)"));
        Assert.That(Store.Vehicle.Wheelbase, Is.EqualTo(2.5), "the one before is kept");
    }

    [Test]
    public async Task The_right_wheelbase_typed_after_a_wrong_one_goes_on()
    {
        var w = Wizard();
        var dims = GoTo<VehicleDimensionsStepViewModel>(w);

        ConfigSet(() => Store.Vehicle.Wheelbase = 0);
        Store.Vehicle.Wheelbase = 2.88;
        await NextAsync(w);

        Assert.That(w.CurrentStep, Is.Not.SameAs(dims), dims.ValidationMessage);
        Assert.That(Store.Vehicle.Wheelbase, Is.EqualTo(2.88));
    }

    [Test]
    public void A_proportional_gain_typed_in_as_0_is_refused()
    {
        var w = Wizard();
        GoTo<SteeringGainsStepViewModel>(w);

        Assert.That(ConfigSet(() => Store.AutoSteer.ProportionalGain = 0), Is.EqualTo("Proportional gain must be 1 to 200 (not 0)"));
        Assert.That(Store.AutoSteer.ProportionalGain, Is.EqualTo(50));
    }

    [Test]
    public async Task A_minimum_speed_above_the_maximum_is_refused()
    {
        var w = Wizard();
        var speed = GoTo<SpeedAndSensorsStepViewModel>(w);

        Store.AutoSteer.MinSteerSpeed = 10;
        Store.AutoSteer.MaxSteerSpeed = 5;
        await NextAsync(w);

        Assert.That(w.CurrentStep, Is.SameAs(speed));
        Assert.That(speed.ValidationMessage, Does.Contain("Max Steer Speed"));
    }

    [Test]
    public void An_antenna_height_typed_in_as_minus_1_is_refused()
    {
        var w = Wizard();
        GoTo<AntennaSetupStepViewModel>(w);

        Assert.That(ConfigSet(() => Store.Vehicle.AntennaHeight = -1), Is.EqualTo("Antenna height must be 0 to 10 m (not -1 m)"));
        Assert.That(Store.Vehicle.AntennaHeight, Is.EqualTo(3.0));
    }
}
