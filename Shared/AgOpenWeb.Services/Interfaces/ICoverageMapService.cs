// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Coverage;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Service for tracking and managing coverage (worked area) as the tool moves across the field.
/// Coverage is stored as triangle strips for efficient rendering.
/// </summary>
public interface ICoverageMapService
{
    /// <summary>
    /// Total worked area in square meters
    /// </summary>
    double TotalWorkedArea { get; }

    /// <summary>
    /// User-resettable worked area counter in square meters
    /// </summary>
    double TotalWorkedAreaUser { get; }

    /// <summary>
    /// Ground covered at least once, in square meters: overlap counts once (#321).
    /// </summary>
    double ActualAreaCovered { get; }

    /// <summary>
    /// Number of coverage patches
    /// </summary>
    int PatchCount { get; }

    /// <summary>
    /// Whether any zone is currently being mapped
    /// </summary>
    bool IsAnyZoneMapping { get; }

    /// <summary>
    /// Start mapping coverage for a zone.
    /// Creates a new triangle strip patch.
    /// </summary>
    /// <param name="zoneIndex">Zone index (0-based)</param>
    /// <param name="leftEdge">Left edge position in world coordinates</param>
    /// <param name="rightEdge">Right edge position in world coordinates</param>
    /// <param name="color">Coverage color (optional, uses default if not specified)</param>
    void StartMapping(int zoneIndex, Vec2 leftEdge, Vec2 rightEdge, CoverageColor? color = null);

    /// <summary>
    /// Stop mapping coverage for a zone.
    /// Finalizes the current triangle strip patch.
    /// </summary>
    /// <param name="zoneIndex">Zone index (0-based)</param>
    void StopMapping(int zoneIndex);

    /// <summary>
    /// Add a coverage point to an active zone.
    /// Extends the current triangle strip with two new vertices.
    /// Should be called each GPS update when mapping is active.
    /// </summary>
    /// <param name="zoneIndex">Zone index (0-based)</param>
    /// <param name="leftEdge">Left edge position in world coordinates</param>
    /// <param name="rightEdge">Right edge position in world coordinates</param>
    void AddCoveragePoint(int zoneIndex, Vec2 leftEdge, Vec2 rightEdge);

    /// <summary>
    /// Fire the CoverageUpdated event if coverage has changed since last flush.
    /// Call this once per GPS update cycle to avoid firing many events for multiple sections.
    /// </summary>
    void FlushCoverageUpdate();

    /// <summary>
    /// Check if a zone is currently mapping
    /// </summary>
    /// <param name="zoneIndex">Zone index (0-based)</param>
    /// <returns>True if the zone is actively mapping coverage</returns>
    bool IsZoneMapping(int zoneIndex);

    /// <summary>
    /// Check if a point is covered by any existing coverage
    /// </summary>
    /// <param name="easting">Point easting coordinate</param>
    /// <param name="northing">Point northing coordinate</param>
    /// <returns>True if the point is within a coverage area</returns>
    bool IsPointCovered(double easting, double northing);

    /// <summary>
    /// Calculate coverage for a section segment using coordinate transform method.
    /// More accurate than point-based check as it detects partial overlaps and gaps.
    /// </summary>
    /// <param name="sectionCenter">Center point of section in world coords.</param>
    /// <param name="heading">Section heading in radians.</param>
    /// <param name="halfWidth">Half the section width in meters.</param>
    /// <param name="lookAheadDistance">Distance ahead to check (0 = current position).</param>
    /// <returns>Coverage result with percentage and overlap info.</returns>
    CoverageResult GetSegmentCoverage(
        Vec2 sectionCenter,
        double heading,
        double halfWidth,
        double lookAheadDistance = 0);

    /// <summary>
    /// Check coverage at multiple look-ahead distances with single transform pass.
    /// More efficient than calling GetSegmentCoverage multiple times.
    /// </summary>
    /// <param name="sectionCenter">Center point of section in world coords.</param>
    /// <param name="heading">Section heading in radians.</param>
    /// <param name="halfWidth">Half the section width in meters.</param>
    /// <param name="lookOnDistance">Look-ahead distance for section on check.</param>
    /// <param name="lookOffDistance">Look-ahead distance for section off check.</param>
    /// <returns>Tuple of (Current, LookOn, LookOff) coverage results.</returns>
    (CoverageResult Current, CoverageResult LookOn, CoverageResult LookOff) GetSegmentCoverageMulti(
        Vec2 sectionCenter,
        double heading,
        double halfWidth,
        double lookOnDistance,
        double lookOffDistance);

    /// <summary>
    /// Get all coverage patches for rendering (detailed geometry for accurate display)
    /// </summary>
    /// <returns>Read-only list of coverage patches</returns>
    IReadOnlyList<CoveragePatch> GetPatches();

    /// <summary>
    /// Get coverage bitmap bounds in world coordinates.
    /// Returns null if no coverage exists.
    /// </summary>
    (double MinE, double MaxE, double MinN, double MaxN)? GetCoverageBounds();

    /// <summary>
    /// Get coverage cells within viewport bounds for bitmap rendering.
    /// Only returns cells within the specified world coordinate bounds.
    /// Time complexity: O(viewport area), not O(total coverage).
    /// </summary>
    /// <param name="cellSize">Size of each output cell in meters</param>
    /// <param name="viewMinE">Viewport minimum easting</param>
    /// <param name="viewMaxE">Viewport maximum easting</param>
    /// <param name="viewMinN">Viewport minimum northing</param>
    /// <param name="viewMaxN">Viewport maximum northing</param>
    IEnumerable<(int CellX, int CellY, CoverageColor Color)> GetCoverageBitmapCells(
        double cellSize, double viewMinE, double viewMaxE, double viewMinN, double viewMaxN);

    /// <summary>
    /// The full-coverage snapshot for a server re-init / new-client seed: ONLY the painted
    /// display cells (display-cell coords) with their coverage alpha (0..255, as
    /// <see cref="GetDisplayCellAlpha255"/>: the client cuts the painted area where it says half
    /// painted; a screen that draws on the CPU feathers it). Walks just the
    /// tracked painted bounding box of the RGB565 display buffer, so cost is O(painted area) — it
    /// never scans the empty field the way <see cref="GetCoverageBitmapCells"/> does. The coverage
    /// lock is held only to copy a short band of pixels at a time (the 100 Hz control tick paints
    /// under it); the cells are made outside it, and a grid change, clear or reload during the
    /// walk starts it again, so it never returns a mid-expansion (half-resampled) buffer.
    /// </summary>
    IReadOnlyList<(int X, int Y, CoverageColor Color, int Alpha)> GetPaintedDisplayCells();

    /// <summary>
    /// Incremental drain for the remote/web server's coverage projector: newly-covered cells
    /// since the last call, at <paramref name="cellSize"/>. Clears its pending list. It has
    /// exactly one consumer; a second one needs its own queue AND its own drain.
    /// </summary>
    IEnumerable<(int CellX, int CellY, CoverageColor Color)> GetNewCoverageBitmapCellsServer(double cellSize);

    /// <summary>
    /// Coverage fraction (0..255) of a DISPLAY cell — the share of its underlying 0.1 m
    /// detection cells that are covered. 255 = fully covered (interior); a partial value
    /// marks an edge cell: the client samples the cells bilinearly and cuts the painted area
    /// where that alpha says half painted (COV_HALF in js/map-layers.js), so the worked-area
    /// boundary is sharp instead of stair-stepped (a screen that draws on the CPU feathers it).
    /// Coords are display-cell coords (same space as GetCoverageBitmapCells output).
    /// </summary>
    int GetDisplayCellAlpha255(int displayX, int displayY);

    /// <summary>
    /// Worked-area perimeter as polylines (field-local metres) for the crisp vector edge:
    /// the swept tool-edge segments whose outward side is unworked, so interior pass-to-pass
    /// seams are excluded and the result is bounded by perimeter length, not worked area.
    /// Live-driven coverage only (a reloaded field has no ribbons).
    /// </summary>
    IReadOnlyList<IReadOnlyList<Vec2>> GetCoveragePerimeter();

    /// <summary>
    /// The direction markers of the worked area (#1304) from index <paramref name="from"/> on, a
    /// copy. Marks are only added, until the worked area is cleared or a job's is loaded:
    /// <paramref name="generation"/> changes then, and a reader that holds marks of another
    /// generation asks again from 0. Any thread.
    /// </summary>
    DirectionMark[] GetDirectionMarks(int from, out int generation);

    /// <summary>
    /// Get patches for a specific zone
    /// </summary>
    /// <param name="zoneIndex">Zone index (0-based)</param>
    /// <returns>Read-only list of coverage patches for the zone</returns>
    IReadOnlyList<CoveragePatch> GetPatchesForZone(int zoneIndex);

    /// <summary>
    /// Mark a rectangular area as covered without driving through it.
    /// Useful for tests and pre-seeding coverage.
    /// </summary>
    int MarkRectangleCovered(double minE, double maxE, double minN, double maxN, int zone = 0);

    /// <summary>
    /// Set fixed field bounds for bitmap coordinate calculations.
    /// This establishes a stable coordinate system that doesn't change as coverage expands.
    /// Should be called when a field/boundary is loaded.
    /// </summary>
    /// <param name="minE">Minimum easting (with padding)</param>
    /// <param name="maxE">Maximum easting (with padding)</param>
    /// <param name="minN">Minimum northing (with padding)</param>
    /// <param name="maxN">Maximum northing (with padding)</param>
    void SetFieldBounds(double minE, double maxE, double minN, double maxN);

    /// <summary>
    /// Whether field bounds have been set (coverage can be tracked).
    /// </summary>
    bool IsFieldBoundsSet { get; }

    /// <summary>
    /// Initialize coverage bounds centered on a position.
    /// Used when no boundary exists to enable coverage tracking.
    /// </summary>
    void SetFieldBoundsFromPosition(double easting, double northing, double halfSize = 250.0);

    /// <summary>
    /// Clear field bounds (when field is closed)
    /// </summary>
    void ClearFieldBounds();

    /// <summary>
    /// Clear all coverage data
    /// </summary>
    void ClearAll();

    /// <summary>How many times all the coverage has been cleared (<see cref="ClearAll"/>). Read from any thread:
    /// what keeps a record of its own of the ground worked (the U-turn planner's worked stretches) starts
    /// again when it changes.</summary>
    int TimesCleared { get; }

    /// <summary>
    /// Reset user area counter (total area remains)
    /// </summary>
    void ResetUserArea();

    /// <summary>
    /// Save coverage to the field root (legacy / pre-#349 layout). New
    /// callers should pass a task name so coverage lives under the
    /// owning job; this overload is kept until <c>MainViewModel</c> is
    /// wired through <c>IJobService</c>.
    /// </summary>
    /// <param name="fieldDirectory">Field directory path</param>
    void SaveToFile(string fieldDirectory);

    /// <summary>
    /// Load coverage from the field root (legacy / pre-#349 layout).
    /// </summary>
    /// <param name="fieldDirectory">Field directory path</param>
    void LoadFromFile(string fieldDirectory);

    /// <summary>
    /// Save the current coverage under the owning job's folder
    /// (<c>&lt;fieldDirectory&gt;/jobs/&lt;taskName&gt;/</c>). Two jobs
    /// against the same field write to separate folders, keeping their
    /// painted coverage isolated.
    /// </summary>
    void SaveToFile(string fieldDirectory, string taskName);

    /// <summary>
    /// Load coverage from the owning job's folder.
    /// </summary>
    void LoadFromFile(string fieldDirectory, string taskName);

    /// <summary>
    /// Event fired when coverage is updated
    /// </summary>
    event EventHandler<CoverageUpdatedEventArgs>? CoverageUpdated;

    /// <summary>
    /// Event fired when bounds are dynamically expanded.
    /// Listeners (e.g., map control) should reinitialize their bitmap.
    /// </summary>
    event EventHandler<BoundsExpandedEventArgs>? BoundsExpanded;

    /// <summary>
    /// Detection-layer dimensions for coordinate calculations (cells at 0.1m).
    /// Returns (width, height, originE, originN) or null if not set.
    /// </summary>
    (int Width, int Height, int OriginE, int OriginN)? BitmapDimensions { get; }

    /// <summary>
    /// Display-layer pixel buffer (RGB565, row-major). Owned by the service.
    /// The GL renderer uses this for first-frame texture upload; incremental
    /// updates go through <see cref="ConsumeDirtyRect"/>. Null if no field
    /// bounds are set.
    /// </summary>
    ushort[]? GetDisplayPixels();

    /// <summary>
    /// Display-layer dimensions (variable per field size + user
    /// DisplayResolutionMultiplier). Always coarser-or-equal to detection.
    /// Returns null if no field bounds are set.
    /// </summary>
    (int Width, int Height, double CellSize)? DisplayDimensions { get; }

    /// <summary>
    /// World-space bounds of the display-layer pixel grid. The texture's
    /// (0,0) texel center lies at (MinE + CellSize/2, MinN + CellSize/2) in
    /// world coords; the full quad spans [MinE, MaxE] × [MinN, MaxN] where
    /// MaxE = MinE + Width × CellSize. Returns null if bounds aren't set.
    /// </summary>
    (double MinE, double MinN, double MaxE, double MaxN)? DisplayBoundsWorld { get; }

    /// <summary>
    /// Consume the dirty rect (in display pixel coords) accumulated since
    /// the last call. Returns null if nothing changed. Resets the rect so
    /// the next call only sees newer writes.
    /// </summary>
    (int X, int Y, int Width, int Height)? ConsumeDirtyRect();

    /// <summary>
    /// Recompute + repaint the display layer after a live DisplayResolutionMultiplier
    /// ("quality") change, at the current field bounds and without reopening the field.
    /// Updates <see cref="DisplayDimensions"/> so the remote/web coverage feed re-snapshots
    /// at the new cell size. No-op if no field is open or the resolution is unchanged.
    /// </summary>
    void RebuildDisplayForResolutionChange();

    /// <summary>
    /// Keep both sides of the display grid at or below <paramref name="maxSide"/> pixels: the
    /// largest texture a web client reported. Only ever tightens; an open field is regridded.
    /// </summary>
    void LimitDisplaySide(int maxSide);
}

/// <summary>
/// Event arguments for coverage updates
/// </summary>
public class CoverageUpdatedEventArgs : EventArgs
{
    /// <summary>
    /// Total worked area in square meters
    /// </summary>
    public double TotalArea { get; init; }

    /// <summary>
    /// Number of coverage patches
    /// </summary>
    public int PatchCount { get; init; }

    /// <summary>
    /// Area added in this update (square meters)
    /// </summary>
    public double AreaAdded { get; init; }

    /// <summary>
    /// True if this is a full reload (field load from file, or clear on close),
    /// requiring the map control to drop and fully rebuild its coverage bitmap.
    /// </summary>
    public bool IsFullReload { get; init; }
}

/// <summary>
/// Event arguments when coverage bounds are dynamically expanded.
/// </summary>
public class BoundsExpandedEventArgs : EventArgs
{
    public double MinE { get; init; }
    public double MaxE { get; init; }
    public double MinN { get; init; }
    public double MaxN { get; init; }
}
