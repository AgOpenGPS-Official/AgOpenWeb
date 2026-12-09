// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Smart WAS (Wheel Angle Sensor) automatic zero calibration.
/// Accumulates steer-angle samples while autosteer is engaged and the
/// vehicle is driving cleanly, then recommends a WAS offset based on
/// statistical analysis of the distribution.
///
/// Ported from upstream CSmartWAS.cs. Complementary to the manual
/// one-shot zero in WasCalibrationStepViewModel — operators may use
/// either workflow.
/// </summary>
public interface ISmartWasCalibrationService
{
    /// <summary>Begin accumulating samples (still gated by IsEngaged + speed + XTE). Publishes the snapshot; while it
    /// already collects, changes nothing.</summary>
    void Start();

    /// <summary>Pause accumulation. Existing samples and analysis are preserved; the samples still waiting for the path
    /// after them are left out. Publishes the snapshot.</summary>
    void Stop();

    /// <summary>Clear the buffer and zero all analysis results.</summary>
    void Reset();

    /// <summary>
    /// Add a steer-angle sample (degrees) with the vehicle speed (m/s) and cross-track
    /// error (m) the caller holds for the same moment. Called from
    /// AutoSteerService.ProcessSteerData on the UDP receive thread. Internally gated:
    /// rejects unless IsCollecting and the sample passes the speed/XTE/angle/engaged
    /// thresholds. A sample that passes waits until the tractor has driven 10 m on, and is
    /// kept only when the tractor's path (<see cref="AddPosition"/>) was straight 10 m before
    /// it and after it.
    /// </summary>
    void AddSample(double steerAngleDegrees, double speedMps, double crossTrackErrorMeters);

    /// <summary>
    /// The pivot's position in the field's plane (m), once a fix, from the GPS cycle's thread
    /// (AutoSteerService.ProcessSimulatedPosition): the path the samples are judged straight on. A step over 1 m, or more
    /// than a second, since the last fix is a gap: the samples waiting are left out. So is a fix not
    /// <paramref name="measuredBy"/> (turned down by the fix checks for its quality or HDOP, or the first after the Offset
    /// Fix changed; one turned down only for its corrections' age is measured by), and no sample is taken until a fix
    /// that is.
    /// </summary>
    void AddPosition(double easting, double northing, bool measuredBy);

    /// <summary>
    /// Takes the calibration to apply and starts again with no samples, in one step: true with its snapshot when it is
    /// valid and of the steering set-up in use (the vehicle and tool profiles, the WAS offset, counts per degree,
    /// Ackermann, Invert WAS), so a second Apply finds nothing and Apply is offered again only with 200 samples taken
    /// with the new zero; false with nothing taken otherwise (one of another set-up is let go). Publishes the snapshot
    /// left. AgOpenGPS shifts the samples by the offset applied instead (CSmartWAS.ApplyOffsetCorrection) and offers
    /// Apply again at once.
    /// </summary>
    bool TakeForApply(out SmartWasSnapshot taken);

    /// <summary>Atomic snapshot of the current analysis state for UI consumption.</summary>
    SmartWasSnapshot GetSnapshot();

    /// <summary>True if Start has been called and Stop hasn't.</summary>
    bool IsCollecting { get; }

    /// <summary>
    /// Fired with the whole state as it is then, on:
    /// <list type="bullet">
    /// <item>the GPS cycle's thread (<see cref="AddPosition"/>): when a sample is kept at a fix (the analysis is made
    /// again there), and when another steering set-up starts it again;</item>
    /// <item>the PGN 253 receive thread (<see cref="AddSample"/>): when another steering set-up starts it again;</item>
    /// <item>the host loop: at Start, Stop, Reset and Apply (<see cref="TakeForApply"/>);</item>
    /// <item>the thread that changes the steering set-up (a profile loaded or another file under its name, the WAS
    /// offset, counts per degree, Ackermann, Invert WAS; the host loop): the samples and the calibration of the one
    /// before let go at once.</item>
    /// </list>
    /// Each subscriber is told on its own, and one that throws is written to the log and does not reach the thread that
    /// published. Snapshots can arrive out of order (each is published outside the service's lock):
    /// <see cref="SmartWasSnapshot.Version"/> tells the newer. Subscribers MUST marshal to the UI thread (the host loop)
    /// before mutating INPC properties. See PR #320 for the canonical reference on the cross-thread INPC hazard.
    /// </summary>
    event EventHandler<SmartWasSnapshot>? SnapshotChanged;
}

/// <summary>
/// Atomic results bundle. All values reflect the buffer state at the
/// moment GetSnapshot() (or SnapshotChanged) was produced.
/// </summary>
public readonly struct SmartWasSnapshot
{
    /// <summary>Grows with every snapshot the service makes: one that arrives after a newer one is older (each is
    /// published outside the service's lock, from three threads) and is left.</summary>
    public long Version { get; init; }

    public bool IsCollecting { get; init; }
    public int SampleCount { get; init; }
    public double Mean { get; init; }
    public double Median { get; init; }
    public double StdDev { get; init; }

    /// <summary>Recommended WAS offset in degrees (sign already negated from median).</summary>
    public double RecommendedOffset { get; init; }

    /// <summary>0..100. Above 40 with |offset| &lt; 10° qualifies as a usable calibration.</summary>
    public double Confidence { get; init; }

    /// <summary>True when Confidence &gt; 40 and |RecommendedOffset| &lt; 10.</summary>
    public bool HasValidCalibration { get; init; }

    /// <summary>The counts per degree of the steering set-up the samples were taken in, 0 with none. What
    /// <see cref="ISmartWasCalibrationService.TakeForApply"/> hands over is turned into WAS counts by it: the set-up was
    /// checked to be the one in use in the same step.</summary>
    public double CountsPerDegree { get; init; }
}
