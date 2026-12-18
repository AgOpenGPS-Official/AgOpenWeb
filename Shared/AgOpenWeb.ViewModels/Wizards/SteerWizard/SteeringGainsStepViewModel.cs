// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;

using AgOpenWeb.Services.Interfaces;

using CommunityToolkit.Mvvm.ComponentModel;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.ViewModels.Wizards.SteerWizard;

/// <summary>
/// Step for configuring steering PID gains with live angle feedback.
/// </summary>
public class SteeringGainsStepViewModel : WizardStepViewModel
{
    private readonly IConfigurationService _configService;
    private readonly IAutoSteerService? _autoSteerService;
    private HardwareInstalledStepViewModel? _hardwareStep;

    public override string Title => "Steering Gains";

    public override bool ShouldSkip => _hardwareStep?.HardwareLevel == 0;

    public void SetHardwareStep(HardwareInstalledStepViewModel step) => _hardwareStep = step;

    public override string Description =>
        "Choose your guidance algorithm and configure steering gains. Pure Pursuit is a good " +
        "default; Stanley is more responsive at low speeds. Proportional Gain (P) controls " +
        "correction aggressiveness. Integral Gain (I) corrects persistent drift.";

    private bool _isStanleyMode;
    public bool IsStanleyMode
    {
        get => _isStanleyMode;
        set => SetProperty(ref _isStanleyMode, value);
    }

    private double _steerResponseHold;
    [SettingOf(typeof(GuidanceConfig), nameof(GuidanceConfig.GoalPointLookAheadHold))]
    public double SteerResponseHold
    {
        get => _steerResponseHold;
        set => SetProperty(ref _steerResponseHold, value);
    }

    private double _stanleyAggressiveness;
    [SettingOf(typeof(GuidanceConfig), nameof(GuidanceConfig.StanleyDistanceErrorGain))]
    public double StanleyAggressiveness
    {
        get => _stanleyAggressiveness;
        set => SetProperty(ref _stanleyAggressiveness, value);
    }

    private int _proportionalGain;
    [SettingOf(typeof(AutoSteerConfig), nameof(AutoSteerConfig.ProportionalGain))]
    public int ProportionalGain
    {
        get => _proportionalGain;
        set => SetProperty(ref _proportionalGain, value);
    }

    private double _integralGain;
    [SettingOf(typeof(GuidanceConfig), nameof(GuidanceConfig.PurePursuitIntegralGain))]
    public double IntegralGain
    {
        get => _integralGain;
        set => SetProperty(ref _integralGain, value);
    }

    private double _sideHillCompensation;
    /// <summary>Degrees per degree of roll (0-1.0).</summary>
    [SettingOf(typeof(AutoSteerConfig), nameof(AutoSteerConfig.SideHillCompensation))]
    public double SideHillCompensation
    {
        get => _sideHillCompensation;
        set => SetProperty(ref _sideHillCompensation, value);
    }

    private double _liveSteerAngle;
    /// <summary>Live actual steer angle from PGN 253.</summary>
    public double LiveSteerAngle
    {
        get => _liveSteerAngle;
        set => SetProperty(ref _liveSteerAngle, value);
    }

    private double _liveSteerError;
    /// <summary>Difference between commanded and actual angle.</summary>
    public double LiveSteerError
    {
        get => _liveSteerError;
        set => SetProperty(ref _liveSteerError, value);
    }

    public SteeringGainsStepViewModel(IConfigurationService configService,
        IAutoSteerService? autoSteerService = null)
    {
        _configService = configService;
        _autoSteerService = autoSteerService;
    }

    protected override void OnEntering()
    {
        // Algorithm / look-ahead / integral / Stanley gain are the guidance values the
        // pipeline steers with (GuidanceConfig, #99); P gain + side-hill are module settings.
        var autoSteer = _configService.Store.AutoSteer;
        var guidance = _configService.Store.Guidance;
        IsStanleyMode = guidance.IsStanley;
        SteerResponseHold = guidance.GoalPointLookAheadHold;
        StanleyAggressiveness = guidance.StanleyDistanceErrorGain;
        ProportionalGain = autoSteer.ProportionalGain;
        IntegralGain = guidance.PurePursuitIntegralGain;
        SideHillCompensation = autoSteer.SideHillCompensation;

        if (_autoSteerService != null)
            _autoSteerService.StateUpdated += OnAutoSteerStateUpdated;
    }

    protected override void OnLeaving()
    {
        if (_autoSteerService != null)
            _autoSteerService.StateUpdated -= OnAutoSteerStateUpdated;

        var autoSteer = _configService.Store.AutoSteer;
        var guidance = _configService.Store.Guidance;
        if (Touched(nameof(IsStanleyMode))) guidance.IsPurePursuit = !IsStanleyMode;
        if (Touched(nameof(SteerResponseHold))) guidance.GoalPointLookAheadHold = SteerResponseHold;
        if (Touched(nameof(StanleyAggressiveness))) guidance.StanleyDistanceErrorGain = StanleyAggressiveness;
        if (Touched(nameof(ProportionalGain))) autoSteer.ProportionalGain = ProportionalGain;
        if (Touched(nameof(IntegralGain))) guidance.PurePursuitIntegralGain = IntegralGain;
        if (Touched(nameof(SideHillCompensation))) autoSteer.SideHillCompensation = SideHillCompensation;
    }

    private void OnAutoSteerStateUpdated(object? sender, VehicleStateSnapshot snapshot)
    {
        double actual = _autoSteerService!.LastSteerData.ActualSteerAngle;
        LiveSteerAngle = Math.Round(actual, 1);
        LiveSteerError = Math.Round(Math.Abs(snapshot.SteerAngle - actual), 1);
    }

    protected override void ReloadFromStore()
    {
        var autoSteer = _configService.Store.AutoSteer;
        var guidance = _configService.Store.Guidance;
        if (!Touched(nameof(SteerResponseHold))) SteerResponseHold = guidance.GoalPointLookAheadHold;
        if (!Touched(nameof(StanleyAggressiveness))) StanleyAggressiveness = guidance.StanleyDistanceErrorGain;
        if (!Touched(nameof(ProportionalGain))) ProportionalGain = autoSteer.ProportionalGain;
        if (!Touched(nameof(IntegralGain))) IntegralGain = guidance.PurePursuitIntegralGain;
        if (!Touched(nameof(SideHillCompensation))) SideHillCompensation = autoSteer.SideHillCompensation;
    }

    public override Task<bool> ValidateAsync()
    {
        if (ProportionalGain < 1 || ProportionalGain > 200)
        {
            SetValidationError("Proportional Gain must be between 1 and 200");
            return Task.FromResult(false);
        }

        if (IntegralGain < 0 || IntegralGain > 1.0)
        {
            SetValidationError("Integral Gain must be between 0 and 1.0");
            return Task.FromResult(false);
        }

        if (SteerResponseHold < 1 || SteerResponseHold > 10)
        {
            SetValidationError("Steer Response Hold must be between 1 and 10");
            return Task.FromResult(false);
        }

        if (StanleyAggressiveness < 0 || StanleyAggressiveness > 10)
        {
            SetValidationError("Stanley Aggressiveness must be between 0 and 10");
            return Task.FromResult(false);
        }

        if (SideHillCompensation < 0 || SideHillCompensation > 1.0)
        {
            SetValidationError("Side Hill Compensation must be between 0 and 1.0");
            return Task.FromResult(false);
        }

        ClearValidation();
        return Task.FromResult(true);
    }
}
