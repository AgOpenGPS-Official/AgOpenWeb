// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using CommunityToolkit.Mvvm.ComponentModel;

using AgOpenWeb.Models.YouTurn;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// Guidance and steering algorithm configuration.
/// Replaces: steering parts of VehicleConfiguration.cs + YouTurnConfiguration.cs
/// </summary>
public class GuidanceConfig : SettingsObject
{
    // Algorithm selection
    private bool _isPurePursuit = true;
    public bool IsPurePursuit
    {
        get => _isPurePursuit;
        set
        {
            SetProperty(ref _isPurePursuit, value);
            OnPropertyChanged(nameof(IsStanley));
        }
    }

    public bool IsStanley => !IsPurePursuit;

    /// <summary>
    /// Reset the steering-tuning values the AutoSteer panel edits (algorithm, look-ahead,
    /// integral, Stanley gains, U-turn compensation) to the new-profile defaults
    /// (VehicleProfileService). The AutoSteer panel's "Reset to defaults" calls this
    /// alongside AutoSteerConfig.ResetToDefaults (#99).
    /// </summary>
    public void ResetSteeringTuning()
    {
        IsPurePursuit = true;
        GoalPointLookAheadHold = 3.0;
        GoalPointLookAheadMult = 1.5;
        PurePursuitIntegralGain = 0.0;
        StanleyDistanceErrorGain = 1.0;
        StanleyHeadingErrorGain = 1.0;
        UTurnCompensation = 1.0;
    }

    /// <summary>
    /// U-turn compensation as the AutoSteer panel shows it: percent change from 1.0
    /// (AgOpenGPS FormSteer shows the same multiplier as ×10 − 10).
    /// </summary>
    public static double UTurnCompensationToPercent(double multiplier) => (multiplier - 1.0) * 100.0;
    public static double UTurnCompensationFromPercent(double percent) => 1.0 + percent / 100.0;

    // Look-ahead parameters (both algorithms)
    private double _goalPointLookAheadHold = 3.0; // AgOpenGPS setVehicle_goalPointLookAheadHold
    public double GoalPointLookAheadHold
    {
        get => _goalPointLookAheadHold;
        set => Set(ref _goalPointLookAheadHold, value);
    }

    private double _goalPointLookAheadMult = 1.5; // AgOpenGPS setVehicle_goalPointLookAheadMult
    public double GoalPointLookAheadMult
    {
        get => _goalPointLookAheadMult;
        set => Set(ref _goalPointLookAheadMult, value);
    }

    private double _goalPointAcquireFactor = 0.9; // AgOpenGPS setVehicle_goalPointAcquireFactor (#110)
    public double GoalPointAcquireFactor
    {
        get => _goalPointAcquireFactor;
        set => Set(ref _goalPointAcquireFactor, value);
    }

    private double _minLookAheadDistance = 2.0;
    public double MinLookAheadDistance
    {
        get => _minLookAheadDistance;
        set => Set(ref _minLookAheadDistance, value);
    }

    // Pure Pursuit specific
    private double _purePursuitIntegralGain = 0.0;
    public double PurePursuitIntegralGain
    {
        get => _purePursuitIntegralGain;
        set => Set(ref _purePursuitIntegralGain, value);
    }

    // Stanley specific
    private double _stanleyDistanceErrorGain = 1.0; // AgOpenGPS stanleyDistanceErrorGain
    public double StanleyDistanceErrorGain
    {
        get => _stanleyDistanceErrorGain;
        set => Set(ref _stanleyDistanceErrorGain, value);
    }

    private double _stanleyHeadingErrorGain = 1.0;
    public double StanleyHeadingErrorGain
    {
        get => _stanleyHeadingErrorGain;
        set => Set(ref _stanleyHeadingErrorGain, value);
    }

    private double _stanleyIntegralGainAB = 0.0;
    public double StanleyIntegralGainAB
    {
        get => _stanleyIntegralGainAB;
        set => Set(ref _stanleyIntegralGainAB, value);
    }

    private double _stanleyIntegralDistanceAwayTriggerAB = 0.3;
    public double StanleyIntegralDistanceAwayTriggerAB
    {
        get => _stanleyIntegralDistanceAwayTriggerAB;
        set => Set(ref _stanleyIntegralDistanceAwayTriggerAB, value);
    }

    // U-Turn settings (merged from YouTurnConfiguration)
    private double _uTurnRadius = 8.0;
    public double UTurnRadius
    {
        get => _uTurnRadius;
        set => Set(ref _uTurnRadius, value);
    }

    private double _uTurnExtension = 20.0;
    public double UTurnExtension
    {
        get => _uTurnExtension;
        set => Set(ref _uTurnExtension, value);
    }

    // A distance in from the fence, never out: a negative one (the settings box takes it) put the
    // turn line outside the field, and every turn with it (refused: SettingRules).
    public const double DefaultUTurnDistanceFromBoundary = 2.0;
    private double _uTurnDistanceFromBoundary = DefaultUTurnDistanceFromBoundary;
    public double UTurnDistanceFromBoundary
    {
        get => _uTurnDistanceFromBoundary;
        set => Set(ref _uTurnDistanceFromBoundary, value);
    }

    // Sagitta (offset-semicircle) by default — matches Twol, which dropped Dubins
    // for U-turns because the shortest-path solution loops ("np" shape) whenever the
    // next row is closer than 2× the turn radius. SagittaStyle == 0, so profiles
    // persisted under the old numbering (0 = Albin/Dubins) land on Sagitta with no
    // migration. Dubins survives only as the internal >2R wide-turn fallback.
    private int _uTurnStyle = (int)YouTurnType.SagittaStyle;
    public int UTurnStyle
    {
        get => _uTurnStyle;
        set => Set(ref _uTurnStyle, value);
    }

    private double _uTurnCompensation = 1.0;
    public double UTurnCompensation
    {
        get => _uTurnCompensation;
        set => Set(ref _uTurnCompensation, value);
    }

    /// <summary>The longest U-turn the search planner makes, the whole turn in metres, as the operator sees it on
    /// the map (Plans/UTURN_PLANNER_BUILD_PLAN.md: 400 m refuses nothing of the corpus's 181,000 turns; the
    /// operator lowers it). A longer turn is refused with the length it needs and this setting. Read only with the
    /// planner switched on.</summary>
    public const double DefaultMaxTurnLength = 400.0;
    private double _maxTurnLength = DefaultMaxTurnLength;
    public double MaxTurnLength
    {
        get => _maxTurnLength;
        set => Set(ref _maxTurnLength, value);
    }

    private int _uTurnSmoothing = 14;
    public int UTurnSmoothing
    {
        get => _uTurnSmoothing;
        set => Set(ref _uTurnSmoothing, value);
    }

    // Tram Lines
    private int _tramPasses = 3;
    public int TramPasses
    {
        get => _tramPasses;
        set => Set(ref _tramPasses, value);
    }

    private bool _tramDisplay = true;
    public bool TramDisplay
    {
        get => _tramDisplay;
        set => SetProperty(ref _tramDisplay, value);
    }

    private int _tramLine = 1;
    public int TramLine
    {
        get => _tramLine;
        set => Set(ref _tramLine, value);
    }
}
