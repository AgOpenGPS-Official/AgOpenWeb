// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using AgOpenWeb.ViewModels.Wizards;
using AgOpenWeb.ViewModels.Wizards.SteerWizard;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The steer wizard's tests that move the wheels go by what the module says of them: its last answer (PGN 253) read again
/// while it is silent is no wheels standing still, and a silence of a second ends the test with nothing kept (#1365).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class WizardModuleSilentTests
{
    private ConfigurationStore _store = null!;
    private IConfigurationService _config = null!;
    private IAutoSteerService _autoSteer = null!;
    private bool _freeDrive;
    private double _asked;

    // What the service holds of the module: its last answer and when it came.
    private SteerModuleData _answer;
    private DateTime _answeredAt;

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        (_store.AutoSteer.ProportionalGain, _store.AutoSteer.MinPwm, _store.AutoSteer.MaxPwm) = (17, 40, 180);
        _store.Vehicle.MaxSteerAngle = 33;
        _config = Substitute.For<IConfigurationService>();
        _config.Store.Returns(_store);

        _freeDrive = false;
        _asked = 0;
        _autoSteer = Substitute.For<IAutoSteerService>();
        _autoSteer.When(a => a.EnableFreeDrive()).Do(_ => _freeDrive = true);
        _autoSteer.When(a => a.DisableFreeDrive()).Do(_ => _freeDrive = false);
        _autoSteer.When(a => a.SetFreeDriveAngle(Arg.Any<double>())).Do(c => _asked = c.Arg<double>());
        _autoSteer.LastSteerData.Returns(_ => _answer);
        _autoSteer.LastSteerDataUtc.Returns(_ => _answeredAt);
        Answer(0, 0);
    }

    private void Answer(double angle, int pwm)
    {
        _answer = SteerModuleData.Empty with { ActualSteerAngle = angle, PwmDisplay = (byte)pwm };
        var now = DateTime.UtcNow;
        _answeredAt = now > _answeredAt ? now : _answeredAt.AddTicks(1); // each answer a time of its own
    }

    /// <summary>The module has been silent for this long: nothing waits here, so the time is taken off its last answer.</summary>
    private void SilentFor(int ms) => _answeredAt = DateTime.UtcNow.AddMilliseconds(-ms);

    private static void SetActive(WizardStepViewModel step, bool active) =>
        typeof(WizardStepViewModel).GetProperty(nameof(WizardStepViewModel.IsActive))!.SetValue(step, active);

    /// <summary>
    /// The maximum angle test on wheels that turn 3° a tenth of a second to their locks at 36°, the module silent for
    /// <paramref name="silentMs"/> from when they pass 21° on the way right.
    /// </summary>
    private MaxSteeringAngleStepViewModel MaxAngleTest(int silentMs)
    {
        double wheels = 0;
        int silent = 0;
        var step = new MaxSteeringAngleStepViewModel(_config, new InlineUiDispatcher(), _autoSteer);
        step.DelayFunc = (ms, _) =>
        {
            for (int t = 0; t < ms; t += 100)
            {
                if (_freeDrive)
                    wheels = Math.Clamp(wheels + Math.Clamp(_asked - wheels, -3, 3), -36, 36);
                if ((wheels > 21 || silent > 0) && silent < silentMs)
                {
                    silent += 100;
                    if (silent > 1000)
                        SilentFor(silent);
                }
                else
                    Answer(wheels, 100);
            }
            return Task.CompletedTask;
        };
        return step;
    }

    [Test]
    public async Task Answers_missing_on_the_way_to_the_lock_are_no_lock()
    {
        // 0.9 s with no answer, the wheels at 21° of their 36° (#1365): read five times, 21° was the lock, and 18° was kept.
        var step = MaxAngleTest(silentMs: 900);
        SetActive(step, true);

        await step.RunMaxAngleMeasurementAsync();

        Assert.That((step.DetectedMaxAngleRight, step.DetectedMaxAngleLeft), Is.EqualTo((36.0, 36.0)), step.PhaseResult);
        SetActive(step, false);
        Assert.That(_store.Vehicle.MaxSteerAngle, Is.EqualTo(32));
    }

    [Test]
    public async Task A_module_gone_silent_ends_the_maximum_angle_test_and_the_angle_stays()
    {
        var step = MaxAngleTest(silentMs: 60_000);
        SetActive(step, true);

        await step.RunMaxAngleMeasurementAsync();

        Assert.That(step.PhaseResult, Does.Contain("stopped answering").And.EndWith("Max steer angle not changed."));
        Assert.That(step.Phase, Is.EqualTo(MaxSteeringAnglePhase.WaitingToStart));
        Assert.That(_freeDrive, Is.False, "the module is let go");
        SetActive(step, false);
        Assert.That(_store.Vehicle.MaxSteerAngle, Is.EqualTo(33));
    }

    [Test]
    public async Task A_module_gone_silent_ends_the_motor_test_with_the_gain_no_higher()
    {
        int most = 0;
        var step = new AutoMotorCalibrationStepViewModel(_config, new InlineUiDispatcher(), _autoSteer);
        step.DelayFunc = (_, _) =>
        {
            most = Math.Max(most, _store.AutoSteer.ProportionalGain);
            if (most < 30) Answer(0, most); // the wheels still
            else SilentFor(1500);
            return Task.CompletedTask;
        };
        SetActive(step, true);

        await step.RunKpRampAsync();

        Assert.That(most, Is.LessThan(40), "the gain went on up with nothing answering");
        Assert.That(step.PhaseResult, Does.Contain("stopped answering"));
        Assert.That((_store.AutoSteer.ProportionalGain, _store.AutoSteer.MinPwm), Is.EqualTo((17, 40)), "the operator's own");
        Assert.That(_freeDrive, Is.False, "the module is let go");
    }

    [Test]
    public async Task Answers_missing_while_the_wheels_come_to_rest_are_no_minimum()
    {
        // Moving at PWM 44, the wheels come to rest at 28. Three answers are missing as they move: read again, 44 was kept.
        int moving = 0;
        var step = new AutoMotorCalibrationStepViewModel(_config, new InlineUiDispatcher(), _autoSteer);
        step.DelayFunc = (_, _) =>
        {
            if (_store.AutoSteer.ProportionalGain < 30) { Answer(0, 20); return Task.CompletedTask; }
            switch (++moving)
            {
                case 1: Answer(2.0, 44); break;
                case <= 4: break; // none
                case 5: Answer(3.5, 33); break;
                default: Answer(4.0, 28); break;
            }
            return Task.CompletedTask;
        };
        SetActive(step, true);

        await step.RunKpRampAsync();

        Assert.That(_store.AutoSteer.MinPwm, Is.EqualTo(28), step.PhaseResult);
    }
}
