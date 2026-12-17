// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Fixed-rate host control loop. Runs at a target frequency
/// (default 100 Hz, matching the firmware autosteer cadence) on a
/// dedicated thread. Each tick raises <see cref="Ticked"/> with the
/// timestamp of the tick; subscribers (section control, autosteer,
/// guidance) do their work in response.
///
/// Production impl uses <c>PeriodicTimer</c>; test impl is driven
/// manually so unit tests can advance virtual time deterministically.
/// </summary>
public interface ISteerMachineLoopService
{
    /// <summary>
    /// Begin ticking. No-op if already running.
    /// </summary>
    void Start();

    /// <summary>
    /// Stop ticking. No-op if already stopped. Subscribers may still
    /// see one tick already in flight.
    /// </summary>
    void Stop();

    bool IsRunning { get; }

    /// <summary>
    /// Target tick frequency in Hz. 100 Hz by default.
    /// </summary>
    double FrequencyHz { get; }

    /// <summary>
    /// The rate the loop actually delivered over its last measured second, in Hz. Compared
    /// with <see cref="FrequencyHz"/> it shows a host whose timer cannot keep the period:
    /// Windows' default 15.6 ms timer granularity runs a requested 100 Hz loop at about 65 Hz,
    /// which stretches every seconds-based section delay by the same factor. 0 until a full
    /// second has been measured, always 0 for a hand-driven loop, and 0 again while the loop is
    /// running but has stopped ticking (a subscriber that blocks or throws).
    /// </summary>
    double MeasuredHz { get; }

    /// <summary>
    /// The longest gap between two ticks in the last measured second, in milliseconds.
    /// 0 before the first second, for a hand-driven loop, and while the loop is stalled.
    /// </summary>
    double WorstTickMs { get; }

    /// <summary>
    /// True while the loop says it is running but has stopped ticking — a subscriber that blocks
    /// or throws leaves it so, and nothing behind it is being steered or switched. Time counts
    /// from <see cref="Start"/>, so a loop whose task never got scheduled reads stalled too,
    /// rather than as healthy with no rate yet. This is also what tells "reports no rate because
    /// it is stuck" apart from "reports no rate because its first second has not passed":
    /// <see cref="MeasuredHz"/> is 0 in both, and only this says which.
    /// </summary>
    bool IsStalled { get; }

    /// <summary>
    /// Manually fire a tick. Test hook only — production timer drives
    /// this internally.
    /// </summary>
    /// <param name="timestampTicks">
    /// Timestamp to publish with the tick. Production passes
    /// <c>Clock.Current.GetTimestamp()</c>.
    /// </param>
    void Tick(long timestampTicks);

    /// <summary>
    /// Raised on every tick. The argument is the tick timestamp from
    /// <c>Clock.Current</c>. Subscribers run synchronously on the
    /// loop thread.
    /// </summary>
    event Action<long>? Ticked;
}
