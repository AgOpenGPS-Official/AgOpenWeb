// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Configuration;
using System.Diagnostics;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Opposing simulated disturbances on a settled AB pass. Time the tractor from the
/// first Twol correction to 63% of that lateral step, excluding the feedback wait.</summary>
public sealed class DrillCalibration
{
    public static void Request(ConfigurationStore config, string command)
    {
        var sim = config.Simulator;
        if (command == "off") sim.Preview = null;
        else if (command == "calibrate" && sim.DrillReceiver != SimulatorConfig.ReceiverTest.Normal)
            sim.Preview = new(0, 0, "Select Normal GPS first");
        else if (command == "calibrate" && sim.Drill == null)
            sim.Preview = new(-1, Models.Tool.RigGeometry.Stamp(config.Vehicle, config.Tool),
                "Waiting for straight pass", ToolConfig.ResponseSettings.Capture(config));
    }

    internal void QueueCompletion(ConfigurationStore config, Interfaces.IUiDispatcher? dispatcher,
        Interfaces.IConfigurationService? profiles)
    {
        if (dispatcher == null || profiles == null ||
            config.Simulator.Preview is not { Seconds: > 0, Baseline: { } baseline } completed) return;
        dispatcher.Post(() =>
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref config.Simulator.Preview, null, completed), completed)
                || baseline != ToolConfig.ResponseSettings.Capture(config)
                || completed.Rig != Models.Tool.RigGeometry.Stamp(config.Vehicle, config.Tool)) return;
            config.Tool.SimulatorCalibration = new(completed.Seconds, baseline,
                completed.RightDriftSeconds, completed.LeftDriftSeconds);
            profiles.SaveProfiles(config.ActiveVehicleProfileName, config.ActiveToolProfileName);
        });
    }

    private SimulatorConfig.PreviewSetting? _session;
    private double _settledAt = -1, _right;
    private double _start, _commandAt, _heading, _speed, _east, _north, _step, _initial;

    public void Step(SimulatorConfig sim, SimulatorConfig.PreviewSetting state, bool valid,
        double error, double offset, double east, double north, double heading, double speed,
        double? time = null)
    {
        double now = time ?? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        void Finish(string message, double seconds = 0) =>
            Interlocked.CompareExchange(ref sim.Preview, state with { Seconds = seconds, Status = message }, state);

        if (!double.IsFinite(error + offset + east + north + heading) || !valid || sim.Drill != null || !double.IsFinite(speed) || speed < .7)
        {
            Finish("Use Level on an engaged straight drawbar pass");
            return;
        }
        if (!ReferenceEquals(state, _session))
        {
            if (Math.Abs(error) > .025 || Math.Abs(offset) > .025)
            {
                Finish("Center the drill first");
                return;
            }
            _right = 0;
            _start = now;
            _commandAt = -1;
            _initial = offset;
            _heading = heading;
            _speed = speed;
            _session = state with { Seconds = SimulatorConfig.TestRight, Status = "1/2 · Testing right drift" };
            Interlocked.CompareExchange(ref sim.Preview, _session, state);
            return;
        }
        if (now - _start > 15 || Math.Abs(speed - _speed) > .2 * _speed || Math.Cos(heading - _heading) < .97)
        {
            Finish("Test interrupted or timed out");
            return;
        }
        if (state.Seconds == SimulatorConfig.Recentering)
        {
            if (Math.Abs(error) > .025 || Math.Abs(offset) > .025 || Math.Cos(heading - _heading) < .99996)
            {
                _settledAt = -1;
                return;
            }
            if (_settledAt < 0) _settledAt = now;
            if (now - _settledAt < 2) return;
            _start = now;
            _initial = offset;
            _commandAt = -1;
            _heading = heading;
            _session = state with { Seconds = SimulatorConfig.TestLeft, Status = "2/2 · Testing left drift" };
            Interlocked.CompareExchange(ref sim.Preview, _session, state);
            return;
        }
        if (_commandAt < 0)
        {
            if (Math.Abs(offset - _initial) < .02) return;
            _step = Math.Abs(offset - _initial);
            _east = east;
            _north = north;
            _commandAt = now;
            return;
        }
        double left = (north-_north)*Math.Sin(_heading) - (east-_east)*Math.Cos(_heading);
        if ((state.Seconds == SimulatorConfig.TestRight ? left : -left) < .632 * _step) return;
        double delay = now - _commandAt;
        if (delay is < .1 or > 5)
        {
            Finish("Response out of range");
            return;
        }
        if (state.Seconds == SimulatorConfig.TestRight)
        {
            _right = delay;
            _start = now;
            _settledAt = -1;
            _session = state with { Seconds = SimulatorConfig.Recentering, Status = "Centering before left test" };
            Interlocked.CompareExchange(ref sim.Preview, _session, state);
            return;
        }
        Interlocked.CompareExchange(ref sim.Preview, state with {
            Seconds = (_right + delay) / 2, RightDriftSeconds = _right,
            LeftDriftSeconds = delay, Status = "Calibrated"
        }, state);
    }
}
