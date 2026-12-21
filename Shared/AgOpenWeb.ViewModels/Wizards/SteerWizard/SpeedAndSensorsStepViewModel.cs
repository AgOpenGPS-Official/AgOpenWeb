// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Tasks;

using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.ViewModels.Wizards.SteerWizard;

/// <summary>
/// Combined step for speed limits and optional sensor configuration.
/// </summary>
public class SpeedAndSensorsStepViewModel : WizardStepViewModel
{
    private readonly IConfigurationService _configService;

    public override string Title => "Speed and Sensors";

    public override string Description =>
        "Set the steering speed range and enable optional sensors. " +
        "Min speed prevents engagement while stationary, max speed is a safety cutoff.";

    public override bool CanSkip => true;

    // --- Speed Limits ---

    private double _minSteerSpeed;
    [SettingOf(typeof(AutoSteerConfig), nameof(AutoSteerConfig.MinSteerSpeed))]
    public double MinSteerSpeed
    {
        get => _minSteerSpeed;
        set => SetProperty(ref _minSteerSpeed, value);
    }

    private double _maxSteerSpeed;
    [SettingOf(typeof(AutoSteerConfig), nameof(AutoSteerConfig.MaxSteerSpeed))]
    public double MaxSteerSpeed
    {
        get => _maxSteerSpeed;
        set => SetProperty(ref _maxSteerSpeed, value);
    }

    // --- Sensors ---

    private bool _turnSensorEnabled;
    public bool TurnSensorEnabled
    {
        get => _turnSensorEnabled;
        set => SetProperty(ref _turnSensorEnabled, value);
    }

    private bool _pressureSensorEnabled;
    public bool PressureSensorEnabled
    {
        get => _pressureSensorEnabled;
        set => SetProperty(ref _pressureSensorEnabled, value);
    }

    private bool _currentSensorEnabled;
    public bool CurrentSensorEnabled
    {
        get => _currentSensorEnabled;
        set => SetProperty(ref _currentSensorEnabled, value);
    }

    // --- Safety ---

    private bool _steerInReverse;
    public bool SteerInReverse
    {
        get => _steerInReverse;
        set => SetProperty(ref _steerInReverse, value);
    }

    private double _deadzoneHeading;
    [SettingOf(typeof(AutoSteerConfig), nameof(AutoSteerConfig.DeadzoneHeading))]
    public double DeadzoneHeading
    {
        get => _deadzoneHeading;
        set => SetProperty(ref _deadzoneHeading, value);
    }

    private bool _manualTurnsEnabled;
    public bool ManualTurnsEnabled
    {
        get => _manualTurnsEnabled;
        set => SetProperty(ref _manualTurnsEnabled, value);
    }

    public SpeedAndSensorsStepViewModel(IConfigurationService configService)
    {
        _configService = configService;
    }

    protected override void OnEntering()
    {
        var autoSteer = _configService.Store.AutoSteer;
        MinSteerSpeed = autoSteer.MinSteerSpeed;
        MaxSteerSpeed = autoSteer.MaxSteerSpeed;
        TurnSensorEnabled = autoSteer.TurnSensorEnabled;
        PressureSensorEnabled = autoSteer.PressureSensorEnabled;
        CurrentSensorEnabled = autoSteer.CurrentSensorEnabled;
        SteerInReverse = autoSteer.SteerInReverse;
        DeadzoneHeading = autoSteer.DeadzoneHeading;
        ManualTurnsEnabled = autoSteer.ManualTurnsEnabled;
    }

    protected override void OnLeaving()
    {
        var autoSteer = _configService.Store.AutoSteer;
        if (Touched(nameof(MinSteerSpeed))) autoSteer.MinSteerSpeed = MinSteerSpeed;
        if (Touched(nameof(MaxSteerSpeed))) autoSteer.MaxSteerSpeed = MaxSteerSpeed;
        if (Touched(nameof(TurnSensorEnabled))) autoSteer.TurnSensorEnabled = TurnSensorEnabled;
        if (Touched(nameof(PressureSensorEnabled))) autoSteer.PressureSensorEnabled = PressureSensorEnabled;
        if (Touched(nameof(CurrentSensorEnabled))) autoSteer.CurrentSensorEnabled = CurrentSensorEnabled;
        if (Touched(nameof(SteerInReverse))) autoSteer.SteerInReverse = SteerInReverse;
        if (Touched(nameof(DeadzoneHeading))) autoSteer.DeadzoneHeading = DeadzoneHeading;
        if (Touched(nameof(ManualTurnsEnabled))) autoSteer.ManualTurnsEnabled = ManualTurnsEnabled;
    }

    protected override void ReloadFromStore()
    {
        var autoSteer = _configService.Store.AutoSteer;
        if (!Touched(nameof(MinSteerSpeed))) MinSteerSpeed = autoSteer.MinSteerSpeed;
        if (!Touched(nameof(MaxSteerSpeed))) MaxSteerSpeed = autoSteer.MaxSteerSpeed;
    }

    public override Task<bool> ValidateAsync()
    {
        if (MinSteerSpeed < 0)
        {
            SetValidationError("Min Steer Speed must be 0 or greater");
            return Task.FromResult(false);
        }

        if (MaxSteerSpeed <= 0)
        {
            SetValidationError("Max Steer Speed must be greater than 0");
            return Task.FromResult(false);
        }

        if (MaxSteerSpeed <= MinSteerSpeed)
        {
            SetValidationError("Max Steer Speed must be greater than Min Steer Speed");
            return Task.FromResult(false);
        }

        ClearValidation();
        return Task.FromResult(true);
    }
}
