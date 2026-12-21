// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// Simulator configuration - ONE place only.
/// Replaces: simulator fields previously scattered across AppSettings and profile DTOs
/// </summary>
public class SimulatorConfig : ObservableObject
{
    // Session-only, read as one immutable snapshot by the tool position writer.
    public sealed record DrillScenario(double BiasCm, double WaveCm, double PeriodMeters, double ResponseSeconds);
    public volatile DrillScenario? Drill;
    public enum ReceiverTest { Normal, Noise, Delay, Lost }
    public volatile ReceiverTest DrillReceiver;
    public const int TestRight = -2, Recentering = -3, TestLeft = -4;
    public sealed record PreviewSetting(double Seconds, int Rig, string Status, ToolConfig.ResponseSettings? Baseline = null, double RightDriftSeconds = 0, double LeftDriftSeconds = 0);
    public volatile PreviewSetting? Preview;
    public void ResetDrill()
    {
        DrillReceiver = ReceiverTest.Normal;
        Drill = null;
        Preview = null;
    }

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set { if (!value) ResetDrill(); SetProperty(ref _enabled, value); }
    }

    // NOTE: the last simulator POSITION (Latitude/Longitude/Speed/SteerAngle)
    // is persistent state → PersistentAppState. Only the Enabled preference
    // (and the transient Heading) remain here.

    private double _heading;
    public double Heading
    {
        get => _heading;
        set => SetProperty(ref _heading, value);
    }
}
