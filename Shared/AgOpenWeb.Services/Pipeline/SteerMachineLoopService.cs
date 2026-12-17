// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;

namespace AgOpenWeb.Services.Pipeline;

/// <summary>
/// Production control loop. Runs a <see cref="PeriodicTimer"/> at the
/// configured frequency on a dedicated background task. Each tick
/// raises <see cref="Ticked"/> synchronously on the loop thread.
///
/// 100 Hz is the default and matches the firmware autosteer cadence so
/// PGN 254 sends never starve the firmware loop.
///
/// The loop holds the OS's finest timer resolution while it runs
/// (<see cref="HighResolutionTimers"/>): without it Windows' ~15.6 ms timer
/// granularity delivers ~65 ticks a second for a requested 100, which stretches
/// every seconds-based section phase by the same factor.
/// </summary>
public sealed class SteerMachineLoopService : ISteerMachineLoopService, IDisposable, IAsyncDisposable
{
    private readonly object _lifecycleLock = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    // Holds the OS's 1 ms timer resolution while the loop runs (see HighResolutionTimers).
    private IDisposable? _timerResolution;

    // Delivered-rate measurement (see MeasuredHz). Written by the loop thread only; read by the
    // dev overlay and the bug report dump on the server's threads.
    private bool _haveWindow;
    private long _windowStartTs;
    private long _lastTs;
    private long _lastTickTs;
    private int _windowTicks;
    private double _windowWorstMs;
    private double _measuredHz;
    private double _worstTickMs;

    public SteerMachineLoopService(double frequencyHz = 100.0)
    {
        if (frequencyHz <= 0)
            throw new ArgumentOutOfRangeException(nameof(frequencyHz),
                "FrequencyHz must be positive");
        FrequencyHz = frequencyHz;
    }

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
                return _cts is not null && !_cts.IsCancellationRequested;
        }
    }

    public double FrequencyHz { get; }

    public double MeasuredHz => IsStalled ? 0 : Volatile.Read(ref _measuredHz);

    public double WorstTickMs => IsStalled ? 0 : Volatile.Read(ref _worstTickMs);

    /// <summary>
    /// True while the loop claims to be running but no tick has arrived for several periods. A
    /// subscriber that blocks or throws leaves it exactly so, and a loop whose task was never
    /// scheduled looks the same — both must not go on being reported as healthy. The last healthy
    /// rate must not then be shown as the current one either: a readout that says 100 Hz while
    /// nothing is being steered is worse than no readout. False when the loop is stopped: the rate
    /// it did deliver is still the truth, for a dump taken after shutdown.
    /// </summary>
    public bool IsStalled
    {
        get
        {
            if (!IsRunning) return false;
            // The watchdog is stamped by Start, so time counts from the start rather than from a
            // first tick that may never come (a starved thread pool). 0 means it never started.
            long last = Volatile.Read(ref _lastTickTs);
            if (last == 0) return false;
            // Three missed periods, and never less than two seconds (a deliberately slow loop).
            double silence = Math.Max(2.0, 3.0 / FrequencyHz);
            return Clock.Current.ElapsedSeconds(last, Clock.Current.GetTimestamp()) > silence;
        }
    }

    public event Action<long>? Ticked;

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_cts is not null && !_cts.IsCancellationRequested)
                return;
            ResetMeasurement();
            // Windows' default ~15.6 ms timer granularity cannot wake a 10 ms PeriodicTimer: the
            // loop would deliver ~65 Hz, and section phases (seconds counted at the requested
            // 100 Hz) would run ~1.55x long. Ask for 1 ms for as long as the loop runs.
            _timerResolution ??= HighResolutionTimers.Acquire();
            // Stamp the watchdog here, before the task is scheduled: a loop that never gets to
            // tick (a starved thread pool, a machine that will not give it a thread) is silent
            // from the start, and must read as stalled rather than as healthy with no rate yet.
            // A timestamp of 0 is what tells "never started" apart from "silent too long".
            Volatile.Write(ref _lastTickTs, Clock.Current.GetTimestamp());
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? task;
        IDisposable? timerResolution;
        lock (_lifecycleLock)
        {
            cts = _cts;
            task = _loopTask;
            timerResolution = _timerResolution;
            _cts = null;
            _loopTask = null;
            _timerResolution = null;
        }
        if (cts is null) return;
        cts.Cancel();
        try { task?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { /* expected on cancellation */ }
        cts.Dispose();
        timerResolution?.Dispose();
    }

    public void Tick(long timestampTicks)
    {
        // Production timer drives ticks internally, but allow manual fire
        // so callers can synthesize a tick at startup or for diagnostics.
        Ticked?.Invoke(timestampTicks);
    }

    public void Dispose() => Stop();

    public async ValueTask DisposeAsync()
    {
        Stop();
        await Task.CompletedTask;
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        var period = TimeSpan.FromSeconds(1.0 / FrequencyHz);
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var timestamp = Clock.Current.GetTimestamp();
                Measure(timestamp);
                Ticked?.Invoke(timestamp);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
    }

    /// <summary>
    /// Counts the ticks of a one-second window and publishes the rate and the worst gap in it.
    /// The elapsed time comes from the same <see cref="Clock"/> timestamps the ticks are stamped
    /// with, so a host whose timer cannot keep the period (Windows: 15.6 ms, ~65 Hz for 100 Hz)
    /// reports what it delivered, not what <see cref="FrequencyHz"/> asks for.
    /// </summary>
    private void Measure(long timestamp)
    {
        Volatile.Write(ref _lastTickTs, timestamp);

        if (!_haveWindow)
        {
            // The first tick only marks where the window starts; it covers no interval yet. Counting
            // it would report 101 Hz for a steady 100 Hz loop, and 2 Hz for a 1 Hz one — the same
            // off-by-one the closure below avoids by starting the next window at zero.
            _haveWindow = true;
            _windowStartTs = timestamp;
            _lastTs = timestamp;
            _windowTicks = 0;
            return;
        }

        double gapMs = Clock.Current.ElapsedMs(_lastTs, timestamp);
        if (gapMs > _windowWorstMs) _windowWorstMs = gapMs;
        _lastTs = timestamp;
        _windowTicks++;

        double windowSeconds = Clock.Current.ElapsedSeconds(_windowStartTs, timestamp);
        if (windowSeconds < 1.0) return;

        Volatile.Write(ref _measuredHz, _windowTicks / windowSeconds);
        Volatile.Write(ref _worstTickMs, _windowWorstMs);
        _windowStartTs = timestamp;
        _windowTicks = 0;
        _windowWorstMs = 0;
    }

    private void ResetMeasurement()
    {
        _haveWindow = false;
        _windowStartTs = 0;
        _lastTs = 0;
        Volatile.Write(ref _lastTickTs, 0);
        _windowTicks = 0;
        _windowWorstMs = 0;
        Volatile.Write(ref _measuredHz, 0);
        Volatile.Write(ref _worstTickMs, 0);
    }
}
