// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Simulation;

/// <summary>The host starts and retires a drill model with each simulator session.
/// Live positioning sees no model, even if a previous sample is still in the tool snapshot.</summary>
public sealed class DrillMotionSource : IToolMotionSource, IDisposable
{
    private readonly SimulatorConfig _sim;
    private volatile DrillMotion? _current;
    public IToolMotion? Current => _current;

    public DrillMotionSource(ConfigurationStore store)
    {
        _sim = store.Simulator;
        _sim.PropertyChanged += OnChanged;
        if (_sim.Enabled) _current = new DrillMotion(_sim);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SimulatorConfig.Enabled))
            _current = _sim.Enabled ? new DrillMotion(_sim) : null;
    }

    public void Dispose()
    {
        _sim.PropertyChanged -= OnChanged;
        _current = null;
    }
}

/// <summary>Move the working point without feeding slip back into the drawbar integrator.</summary>
internal sealed class DrillMotion(SimulatorConfig sim) : IToolMotion
{
    private static readonly SimulatorConfig.DrillScenario Left = new(-25, 0, 80, 0);
    private static readonly SimulatorConfig.DrillScenario Right = new(25, 0, 80, 0);
    private double _slip, _distance;
    private long _lastSample;
    private Vec3 _previousHitch;

    public Vec2 Sample(Vec3 hitch, double heading, bool reset) =>
        SampleAt(hitch, heading, reset, System.Diagnostics.Stopwatch.GetTimestamp());

    internal Vec2 SampleAt(Vec3 hitch, double heading, bool reset, long now)
    {
        var scenario = sim.Preview?.Seconds switch
        {
            SimulatorConfig.TestRight => Right,
            SimulatorConfig.TestLeft => Left,
            _ => sim.Drill
        };
        if (scenario == null)
        {
            _lastSample = 0;
            _distance = _slip = 0;
            return default;
        }

        bool first = reset || _lastSample == 0;
        double dt = first ? 0 : Math.Min(.25, System.Diagnostics.Stopwatch.GetElapsedTime(_lastSample, now).TotalSeconds);
        double de = hitch.Easting - _previousHitch.Easting;
        double dn = hitch.Northing - _previousHitch.Northing;
        double travel = Math.Sqrt(de * de + dn * dn);
        if (first || travel > 20) _distance = _slip = 0;
        else _distance += travel;
        _lastSample = now;
        _previousHitch = hitch;
        var target = (scenario.BiasCm + scenario.WaveCm * Math.Sin(Math.Tau * _distance / scenario.PeriodMeters)) / 100;
        _slip += (target - _slip) * (scenario.ResponseSeconds == 0 ? 1 : 1 - Math.Exp(-dt / scenario.ResponseSeconds));
        return new Vec2(_slip * Math.Cos(heading), -_slip * Math.Sin(heading));
    }
}
