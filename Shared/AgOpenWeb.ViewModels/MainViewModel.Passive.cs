// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.DraftCompensation;
using System;
using System.Globalization;

namespace AgOpenWeb.ViewModels;

public partial class MainViewModel
{
    // RemoteServerWiring posts commands to the host before dispatching here.
    public void ApplyDrillCommand(string cmd, string arg)
    {
        AssertHostLoop();
        if (!IsSimulatorEnabled || IsSimulatorDrivingSteering) return;
        var sim = ConfigStore.Simulator;
        switch (cmd)
        {
            case "sim.receiver":
                if (sim.Preview is { Seconds: < 0 }) return;
                if (Enum.TryParse<SimulatorConfig.ReceiverTest>(arg, out var mode) && Enum.IsDefined(mode))
                {
                    sim.DrillReceiver = mode;
                    if (mode == SimulatorConfig.ReceiverTest.Lost)
                    {
                        ConfigStore.Tool.ContinuousDraftEnabled = false;
                        sim.Preview = null;
                    }
                }
                break;
            case "sim.preview":
                DrillCalibration.Request(ConfigStore, arg);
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

    internal void ApplyPassiveChange(PassiveSettingsChange change)
    {
        AssertHostLoop();
        if (change.Disarm != null && ReferenceEquals(change.Disarm, ConfigStore.Tool.CapturePassiveArm()))
            ConfigStore.Tool.ContinuousDraftEnabled = false;

        // Ignore repeated results and sessions cancelled or replaced since this fix.
        if (change.Expected == null || !ReferenceEquals(change.Expected, ConfigStore.Simulator.Preview)) return;
        if (change.Next is not { Seconds: > 0, Baseline: { } baseline } completed)
        {
            ConfigStore.Simulator.Preview = change.Next;
            return;
        }
        ConfigStore.Simulator.Preview = null;
        if (baseline != SimulatorConfig.ResponseSettings.Capture(ConfigStore)
            || completed.Rig != Models.Tool.RigGeometry.Stamp(ConfigStore.Vehicle, ConfigStore.Tool)) return;
        try
        {
            Services.Profile.PassiveCalibrationStore.Save(_configurationService.ToolsDirectory, ConfigStore,
                new(completed.Seconds, baseline, completed.RightDriftSeconds, completed.LeftDriftSeconds));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
        {
            ReportFailure($"Could not save implement calibration. {ex.Message}");
        }
    }
}
