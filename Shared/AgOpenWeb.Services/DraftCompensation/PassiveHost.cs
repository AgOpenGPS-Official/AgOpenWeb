// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using System;
using System.Globalization;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Host-loop commands and results for passive guidance. Never called by the GPS worker.</summary>
public static class PassiveHost
{
    // RemoteServerWiring posts commands to the host before dispatching here.
    public static void ApplyDrillCommand(ConfigurationStore config, bool simulatorEnabled,
        bool drivingSteering, string cmd, string arg)
    {
        if (!simulatorEnabled || drivingSteering) return;
        var sim = config.Simulator;
        switch (cmd)
        {
            case "sim.receiver":
                if (sim.Preview is { Seconds: < 0 }) return;
                if (Enum.TryParse<SimulatorConfig.ReceiverTest>(arg, out var mode) && Enum.IsDefined(mode))
                {
                    sim.DrillReceiver = mode;
                    if (mode == SimulatorConfig.ReceiverTest.Lost)
                    {
                        config.Tool.ContinuousDraftEnabled = false;
                        sim.Preview = null;
                    }
                }
                break;
            case "sim.preview":
                DrillCalibration.Request(config, arg);
                break;
            case "sim.drill":
                static bool Number(string text, out double value) =>
                    double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
                var values = arg.Split(',');
                if (values.Length == 4 && Number(values[0], out var bias)
                    && Number(values[1], out var wave) && Number(values[2], out var period)
                    && Number(values[3], out var lag) && Math.Abs(bias) <= 100
                    && wave is >= 0 and <= 100 && period is >= 10 and <= 500 && lag is >= 0 and <= 20)
                    sim.Drill = bias == 0 && wave == 0 ? null : new(bias, wave, period, lag);
                break;
        }
    }

    public static string? ApplyChange(ConfigurationStore config, IConfigurationService profiles,
        PassiveSettingsChange change)
    {
        if (change.Disarm != null && ReferenceEquals(change.Disarm, config.Tool.CapturePassiveArm()))
            config.Tool.ContinuousDraftEnabled = false;

        // Ignore repeated results and sessions cancelled or replaced since this fix.
        if (change.Expected == null || !ReferenceEquals(change.Expected, config.Simulator.Preview)) return null;
        if (change.Next is not { Seconds: > 0, Baseline: { } baseline } completed)
        {
            config.Simulator.Preview = change.Next;
            return null;
        }
        config.Simulator.Preview = null;
        if (baseline != SimulatorConfig.ResponseSettings.Capture(config)
            || completed.Rig != Models.Tool.RigGeometry.Stamp(config.Vehicle, config.Tool)) return null;
        try
        {
            Profile.PassiveCalibrationStore.Save(profiles.ToolsDirectory, config,
                new(completed.Seconds, baseline, completed.RightDriftSeconds, completed.LeftDriftSeconds));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
        {
            return $"Could not save implement calibration. {ex.Message}";
        }
        return null;
    }
}
