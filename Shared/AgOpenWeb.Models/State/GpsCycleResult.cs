// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Pipeline;

namespace AgOpenWeb.Models.State;

/// <summary>
/// Immutable snapshot of one GPS processing cycle's results.
/// Produced by the service pipeline on a background thread.
/// Consumed by the ViewModel on the UI thread to update bound properties.
/// </summary>
public record GpsCycleResult
{
    public PassiveSettingsChange PassiveChange { get; init; }

    // GPS position
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double Altitude { get; init; }
    public double Easting { get; init; }
    public double Northing { get; init; }
    public double Heading { get; init; }
    public double Speed { get; init; }
    public double RollDegrees { get; init; }
    public int SatelliteCount { get; init; }
    public double Hdop { get; init; }
    public double DifferentialAge { get; init; }
    public int FixQuality { get; init; }

    // Heading inputs, for the bug-report GPS log (#157): which sentence the fix came from,
    // the heading it carried before fusion, and what the fusion made of it.
    public GpsSentenceType SentenceType { get; init; }
    /// <summary>Heading field of the sentence, degrees: the dual-antenna heading on
    /// $PAOGI, the IMU heading (0 when invalid) on $PANDA.</summary>
    public double SentenceHeading { get; init; }
    public bool ImuValid { get; init; }
    public bool IsReverse { get; init; }
    public bool IsDualHeadingMissing { get; init; }
    /// <summary>The dual heading runs across the direction of travel (its offset doesn't match
    /// how the antennas are mounted): AutoSteer won't engage, and disengages.</summary>
    public bool IsDualHeadingOffTravel { get; init; }
    /// <summary>How far the dual heading was from the direction of travel at the last check,
    /// degrees 0–90; NaN until measured, and while the heading isn't from the dual antenna.</summary>
    public double DualHeadingOffTravelDeg { get; init; } = double.NaN;
    public bool GpsValid { get; init; }

    /// <summary>Implement GPS distance from the selected pass (m; + right).</summary>
    public double ImplementCrossTrackError { get; init; }
    /// <summary>True when a fresh, valid implement GPS fix is available.</summary>
    public bool ImplementGpsErrorValid { get; init; }
    public bool ImplementDualAttitudeUnavailable { get; init; }

    // Tool position
    public double ToolEasting { get; init; }
    public double ToolNorthing { get; init; }
    public double ToolHeadingRadians { get; init; }
    public double ToolWidth { get; init; }
    public double HitchEasting { get; init; }
    public double HitchNorthing { get; init; }
    public bool IsToolPositionReady { get; init; }

    // Autosteer
    public bool IsAutoSteerEngaged { get; init; }
    public bool AutoSteerDisengagedThisCycle { get; init; }
    /// <summary>PGN 239 hydraulic lift: 0 off, 1 down (working), 2 up (headland).</summary>
    public byte HydLiftState { get; init; }
    /// <summary>The pivot is outside the field (#494): the boundary is drawn red, PGN 239 geoStop.</summary>
    public bool IsOutOfBounds { get; init; }

    /// <summary>Contour (#110): the reference strip being followed (AgOpenGPS draws its
    /// points), null when none. Same instance while unchanged.</summary>
    public IReadOnlyList<Models.Base.Vec3>? ContourRef { get; init; }
    /// <summary>Contour lock state (lock button image).</summary>
    public bool IsContourLocked { get; init; }
    /// <summary>A contour strip finished this cycle: the VM saves it with the field.</summary>
    public bool HasContoursToSave { get; init; }
    public string? DisengageReason { get; init; }

    // Per-cycle snapshots emitted by the cycle worker. Consumed on the UI
    // thread by ApplyGpsCycleResult to mirror onto State.* (PropertyChanged
    // boundary). YouTurn is non-null every cycle; Guidance is only emitted
    // when the YouTurn tick ran (otherwise the cycle's HowManyPathsAway
    // seed would fight the UI's NearestPassNumber auto-detect writer).
    public YouTurnSnapshot? YouTurn { get; init; }
    public GuidanceSnapshot? Guidance { get; init; }

    // Section states (compact — individual section properties updated from this)
    public bool[]? SectionStates { get; init; }
    public int[]? SectionColorCodes { get; init; }

    // Headland proximity
    public double? HeadlandProximityDistance { get; init; }
    public bool HeadlandProximityWarning { get; init; }

    /// <summary>Contour: what the line ahead holds (AgOpenWeb.Services.Contour.ContourAhead:
    /// 0 clear, 1 turns back, 2 runs over sprayed ground, 3 ends), and how far ahead along the line (m).</summary>
    public byte ContourAhead { get; init; }
    public double ContourAheadM { get; init; }

    /// <summary>
    /// Phase E: non-null on the single cycle where the cycle worker auto-creates
    /// a <see cref="LocalPlane"/> from the first GPS fix (no field open yet).
    /// <see cref="MainViewModel.ApplyGpsCycleResult"/> mirrors it onto
    /// <c>State.Field.LocalPlane</c> on the UI thread — the cycle keeps its own
    /// reference for coord conversion in the meantime. Null on every other cycle.
    /// </summary>
    public LocalPlane? FirstFixLocalPlane { get; init; }

    /// <summary>
    /// Non-null on the single cycle where the cycle worker re-anchors the
    /// temporary local plane because the live GPS source has moved beyond
    /// the configured threshold from the existing origin (no field loaded).
    /// The UI thread overwrites <c>State.Field.LocalPlane</c> and surfaces
    /// a status toast describing how far the source jumped.
    /// </summary>
    public LocalPlane? ReplacementLocalPlane { get; init; }

    /// <summary>
    /// Distance in kilometres between the previous origin and the live GPS
    /// position on the cycle that triggered <see cref="ReplacementLocalPlane"/>.
    /// </summary>
    public double ReplacementDistanceKm { get; init; }

    /// <summary>
    /// Non-null on the single cycle where the cycle worker first detects
    /// that the live GPS position is far from the loaded field origin.
    /// The UI thread disables autosteer and prompts the operator.
    /// </summary>
    public FarFromFieldWarning? FarFromFieldWarning { get; init; }

    // Status
    public string? StatusMessage { get; init; }

    /// <summary>
    /// Non-null on the cycle where a manual U-turn was refused, or a turn could not be made or
    /// was missed (once, with its sound): why, shown to the operator. And with the approach alarm, when
    /// the tractor comes to the turn faster than it is comfortable to sit through: the speed to slow to.
    /// </summary>
    public string? YouTurnNotice { get; init; }
}

/// <summary>
/// Payload for the "GPS far from field" warning: how far the live position
/// is from the loaded field's local-plane origin, plus the offending lat/lon.
/// </summary>
public sealed record FarFromFieldWarning(
    double DistanceMeters, double Latitude, double Longitude);

/// <summary>Host requests scoped to the engagement and calibration observed on this fix.</summary>
public readonly record struct PassiveSettingsChange(
    object? Disarm,
    Configuration.SimulatorConfig.PreviewSetting? Expected,
    Configuration.SimulatorConfig.PreviewSetting? Next);
