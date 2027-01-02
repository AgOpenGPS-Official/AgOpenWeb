// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Tram;

/// <summary>
/// Service for managing tram lines for controlled traffic farming (CTF).
/// Tram lines are permanent wheel tracks that reduce soil compaction by
/// concentrating wheel traffic to the same paths.
/// </summary>
public class TramLineService(
    ITramLineOffsetService offsetService,
    ILogger<TramLineService> logger,
    ConfigurationStore configStore) : ITramLineService
{
    // The lines are read on the GPS thread (DetectTramWheels, for AutoSteer's tram byte)
    // while the host loop rebuilds them, so a published list is never changed: a rebuild
    // makes new lists and swaps the references, and a reader walks the list it took. A list
    // changed under a reader throws "Collection was modified" or reads past its end.
    private volatile List<Vec2> _outerBoundaryTrack = new();
    private volatile List<Vec2> _innerBoundaryTrack = new();
    private volatile List<List<Vec2>> _parallelTramLines = new();
    private volatile List<List<Vec2>> _boundaryExtraLines = new();
    private List<Vec3>? _boundaryFence;
    // The inner wheel track of the innermost boundary (headland) tram pass, once it is made: the
    // field's tram lines end there, where the sprayer meets the headland tram line, not on at the
    // fence across the headland lane (#1262). Null without a boundary tram system.
    private List<Vec3>? _headlandTramEdge;

    // What the field's tram lines are clipped to: the headland tram line's inner track, else the fence.
    private List<Vec3>? TramLineClip => _headlandTramEdge ?? _boundaryFence;

    private bool _isLeftManualOn;
    private bool _isRightManualOn;

    public IReadOnlyList<Vec2> OuterBoundaryTrack => _outerBoundaryTrack;
    public IReadOnlyList<Vec2> InnerBoundaryTrack => _innerBoundaryTrack;
    public IReadOnlyList<IReadOnlyList<Vec2>> ParallelTramLines => _parallelTramLines;
    public IReadOnlyList<IReadOnlyList<Vec2>> BoundaryExtraLines => _boundaryExtraLines;

    public bool HasTramLines =>
        _outerBoundaryTrack.Count > 0 ||
        _innerBoundaryTrack.Count > 0 ||
        _parallelTramLines.Count > 0 ||
        _boundaryExtraLines.Count > 0;

    public bool IsLeftManualOn
    {
        get => _isLeftManualOn;
        set => _isLeftManualOn = value;
    }

    public bool IsRightManualOn
    {
        get => _isRightManualOn;
        set => _isRightManualOn = value;
    }

    public event EventHandler? TramLinesUpdated;

    /// <summary>
    /// Set boundary fence for clipping parallel tram lines.
    /// Points outside the fence are excluded.
    /// </summary>
    public void SetBoundaryFence(IReadOnlyList<Vec3>? fence)
    {
        _boundaryFence = fence?.ToList();
    }

    /// <summary>
    /// Generate boundary tram tracks from a fence line (headland or outer boundary).
    /// Track mode: first pass outer wheel at boundary, inner wheel inward.
    /// Edge mode: first pass centered at tramWidth/2 from boundary.
    /// </summary>
    public void GenerateBoundaryTramTracks(IReadOnlyList<Vec3> fenceLine, int passCount = 1,
        Models.Tram.TramSystemMode mode = Models.Tram.TramSystemMode.Edge,
        double tramWidthOverride = 0)
    {
        if (fenceLine == null || fenceLine.Count < 3)
            return;

        var config = configStore;
        double tramWidth = tramWidthOverride > 0 ? tramWidthOverride : config.Tram.TramWidth;
        double halfWheelTrack = config.Vehicle.TrackWidth / 2.0;

        // Ensure fence line is closed (last point = first point)
        var fenceLineList = fenceLine.ToList();
        double closeDist = Math.Pow(fenceLineList[0].Easting - fenceLineList[^1].Easting, 2) +
                           Math.Pow(fenceLineList[0].Northing - fenceLineList[^1].Northing, 2);
        if (closeDist > 1.0)
            fenceLineList.Add(fenceLineList[0]);

        if (passCount < 1) passCount = 1;
        var extraLines = new List<List<Vec2>>(_boundaryExtraLines);

        for (int pass = 0; pass < passCount; pass++)
        {
            // Track mode: vehicle center at boundary, wheels straddle it
            // Edge mode: pass center at tramWidth/2 + tramWidth*pass
            double passCenter = mode == Models.Tram.TramSystemMode.TrackLine
                ? tramWidth * pass
                : tramWidth * 0.5 + tramWidth * pass;

            double outerOffset = passCenter - halfWheelTrack;
            double innerOffset = passCenter + halfWheelTrack;

            // If outer offset is at or outside boundary, use boundary polygon directly
            var outerPoints = outerOffset > 0.1
                ? offsetService.GenerateClipperOffsetPublic(fenceLineList, outerOffset)
                : fenceLineList.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
            if (outerPoints.Count > 2)
                outerPoints.Add(outerPoints[0]);

            var innerPoints = offsetService.GenerateClipperOffsetPublic(fenceLineList, innerOffset);
            if (innerPoints.Count > 2)
                innerPoints.Add(innerPoints[0]);
            if (pass == passCount - 1 && innerPoints.Count > 3)
                _headlandTramEdge = innerPoints.Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList();

            if (pass == 0)
            {
                _outerBoundaryTrack = outerPoints;
                _innerBoundaryTrack = innerPoints;
            }
            else
            {
                // Extra boundary passes separate from track parallel lines
                if (outerPoints.Count > 1) extraLines.Add(outerPoints);
                if (innerPoints.Count > 1) extraLines.Add(innerPoints);
            }
        }
        _boundaryExtraLines = extraLines;

        TramLinesUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Generate tram lines for a TramSystem with full options:
    /// direction (left/right/symmetric), mode (track line/edge), pass count.
    /// </summary>
    public List<List<Vec2>> GenerateForSystem(
        Models.Tram.TramSystem system,
        Models.Track.Track referenceTrack,
        double fieldWidth)
    {
        if (referenceTrack == null || referenceTrack.Points.Count < 2)
            return new List<List<Vec2>>();

        var config = configStore;
        double tramWidth = system.TramWidth;
        double halfWheelTrack = config.Vehicle.TrackWidth / 2.0;
        double systemOffset = system.Offset;
        var result = new List<List<Vec2>>();

        int numLines = system.PassCount > 0
            ? system.PassCount
            : (int)(fieldWidth / tramWidth) + 2;

        List<Vec3>? fenceLine = TramLineClip; // generate the boundary tram first (#1262)
        var curve = referenceTrack.Points.Count > 2 && !referenceTrack.IsPivot ? new CurveOffsets(referenceTrack, fenceLine) : null;

        for (int i = 0; i < numLines; i++)
        {
            // Track mode: vehicle drives on reference, so pass 0 is at offset 0
            // Edge mode: reference is between passes, so pass 0 is at tramWidth/2
            double baseOffset = system.Mode == Models.Tram.TramSystemMode.TrackLine
                ? (tramWidth * i) + systemOffset
                : (tramWidth * 0.5) + (tramWidth * i) + systemOffset;

            // Generate based on direction
            bool doPositive = system.Direction is Models.Tram.TramDirection.Symmetric
                or Models.Tram.TramDirection.Right;
            bool doNegative = system.Direction is Models.Tram.TramDirection.Symmetric
                or Models.Tram.TramDirection.Left;

            if (doPositive)
                AddPassLines(result, referenceTrack, baseOffset, halfWheelTrack, fenceLine, curve);
            // Skip negative i=0 only for Symmetric Track mode (would duplicate at 0/-0)
            bool skipNegZero = i == 0
                && system.Mode == Models.Tram.TramSystemMode.TrackLine
                && system.Direction == Models.Tram.TramDirection.Symmetric;
            if (doNegative && !skipNegZero)
                AddPassLines(result, referenceTrack, -baseOffset, halfWheelTrack, fenceLine, curve);
        }

        return result;
    }

    private void AddPassLines(
        List<List<Vec2>> result,
        Models.Track.Track track,
        double centerOffset,
        double halfWheelTrack,
        List<Vec3>? fence,
        CurveOffsets? curve)
    {
        // Both Track and Edge modes generate two wheel tracks per pass
        foreach (var seg in OffsetTrackLaterallySegmented(track, centerOffset - halfWheelTrack, fence, curve))
            if (seg.Count > 1) result.Add(seg);
        foreach (var seg in OffsetTrackLaterallySegmented(track, centerOffset + halfWheelTrack, fence, curve))
            if (seg.Count > 1) result.Add(seg);
    }

    /// <summary>
    /// Generate controlled-traffic tram lanes as clean concentric offsets of the
    /// field boundary, spaced at the tram (sprayer/CTF) width, each lane a pair of
    /// wheel tracks. Uses Clipper inward offsetting, which is concave-safe and removes
    /// the self-intersections that the per-point lateral offset produced on curved
    /// fields (the "web"). Offsets march inward until the field is consumed.
    /// See Plans/Completed/BOUNDARY_RESOLUTION_NORMALIZATION.md (Phase 2).
    /// </summary>
    public void GenerateConcentricTramLanes(double tramWidthOverride = 0)
    {
        var fence = _boundaryFence;
        if (fence == null || fence.Count < 3)
            return;

        var config = configStore;
        double tramWidth = tramWidthOverride > 0 ? tramWidthOverride : config.Tram.TramWidth;
        if (tramWidth <= 0.1) return;
        double halfWheelTrack = config.Vehicle.TrackWidth / 2.0;

        var lines = new List<List<Vec2>>();

        // Cap iterations so a misconfigured tiny tram width can't spin; inward
        // offsetting converges to the field's medial axis well before this.
        const int maxPasses = 500;
        for (int k = 1; k <= maxPasses; k++)
        {
            // The boundary tram track is the first lane, half a width in (GenerateBoundaryTramTracks): these follow
            // it a width apart. At whole widths they lay on the seam between two sprayer passes (#1346).
            double laneCenter = tramWidth * (k + 0.5);

            var outer = offsetService.GenerateClipperOffsetPublic(fence, laneCenter - halfWheelTrack);
            var inner = offsetService.GenerateClipperOffsetPublic(fence, laneCenter + halfWheelTrack);

            bool anyThisPass = false;
            if (outer.Count > 2) { outer.Add(outer[0]); lines.Add(outer); anyThisPass = true; }
            if (inner.Count > 2) { inner.Add(inner[0]); lines.Add(inner); anyThisPass = true; }

            // Once an inward pass yields nothing the field interior is consumed.
            if (!anyThisPass)
                break;
        }
        _parallelTramLines = lines;

        TramLinesUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Generate parallel tram lines from a guidance track.
    /// Each tram pass produces two lines: inner and outer wheel tracks.
    /// Lines are clipped to the boundary fence.
    /// </summary>
    public void GenerateParallelTramLines(Models.Track.Track referenceTrack, double fieldWidth)
    {
        if (referenceTrack == null || referenceTrack.Points.Count < 2)
            return;

        var config = configStore;
        double tramWidth = config.Tram.TramWidth;
        int passes = config.Tram.Passes;
        double halfWheelTrack = config.Vehicle.TrackWidth / 2.0;

        var lines = new List<List<Vec2>>();

        // Tram line pairs spaced by tramWidth (sprayer boom width)
        // Each pair offset: (tramWidth * 0.5) +/- halfWheelTrack + (tramWidth * i)
        // First pair is near the reference line (at tramWidth/2 on each side)
        int numLines = (int)(fieldWidth / tramWidth) + 2;
        int startPass = config.Tram.StartPass;
        List<Vec3>? fenceLine = TramLineClip; // generate the boundary tram first (#1262)
        var curve = referenceTrack.Points.Count > 2 && !referenceTrack.IsPivot ? new CurveOffsets(referenceTrack, fenceLine) : null;

        for (int i = startPass; i < numLines + startPass; i++)
        {
            double baseOffset = (tramWidth * 0.5) + (tramWidth * i);

            // Positive side: outer and inner wheel tracks (split at boundary crossings)
            foreach (var seg in OffsetTrackLaterallySegmented(referenceTrack, baseOffset - halfWheelTrack, fenceLine, curve))
                if (seg.Count > 1) lines.Add(seg);
            foreach (var seg in OffsetTrackLaterallySegmented(referenceTrack, baseOffset + halfWheelTrack, fenceLine, curve))
                if (seg.Count > 1) lines.Add(seg);

            // Negative side (mirror)
            foreach (var seg in OffsetTrackLaterallySegmented(referenceTrack, -(baseOffset - halfWheelTrack), fenceLine, curve))
                if (seg.Count > 1) lines.Add(seg);
            foreach (var seg in OffsetTrackLaterallySegmented(referenceTrack, -(baseOffset + halfWheelTrack), fenceLine, curve))
                if (seg.Count > 1) lines.Add(seg);
        }
        _parallelTramLines = lines;

        TramLinesUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Offset a track laterally by a given distance, clipping to boundary.
    /// AB lines (2 points) are densified to 2m spacing before offsetting.
    /// Returns multiple segments when the line exits and re-enters the boundary.
    /// </summary>
    internal static List<List<Vec2>> OffsetTrackLaterallySegmented(Models.Track.Track track, double offset, List<Vec3>? fence, CurveOffsets? curve = null)
    {
        // An AB line's offset is straight: clip it against the fence where it crosses the
        // edges. Testing each of its 2 m points against the fence instead cost a field's
        // worth of polygon tests per line, and seconds per track select on a slow tablet.
        if (track.Points.Count == 2 && fence is { Count: >= 3 })
        {
            var clipped = ClipOffsetABLine(track.Points[0], track.Points[1], offset, fence, 2.0);
            if (clipped != null) return clipped;
        }
        return OffsetPointsSegmented(track, offset, fence, curve);
    }

    /// <summary>
    /// The parts of an AB line's lateral offset inside the fence, as <see cref="OffsetPointsSegmented"/>
    /// gives them (points every <paramref name="spacing"/> m on the line densified 500 m past A and B,
    /// plus the fence crossings), from the line's crossings with the fence edges. Null for a line too
    /// short to have a heading.
    /// </summary>
    private static List<List<Vec2>>? ClipOffsetABLine(Vec3 a, Vec3 b, double offset, List<Vec3> fence, double spacing)
    {
        double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.01) return null;

        // Same frame as DensifyLine: along u from 500 m before A; the offset goes to the right of u.
        double heading = Math.Atan2(dx, dy);
        double ux = Math.Sin(heading), uy = Math.Cos(heading);
        double rx = Math.Sin(heading + Math.PI / 2.0), ry = Math.Cos(heading + Math.PI / 2.0);
        const double ext = 500;
        int numPts = (int)((len + 2 * ext) / spacing) + 1;
        double startE = a.Easting - ux * ext, startN = a.Northing - uy * ext;
        double oE = startE + rx * offset, oN = startN + ry * offset; // the offset line's first point
        double tLast = (numPts - 1) * spacing;

        // Where the line crosses each fence edge, as distances along it. An edge counts when its
        // ends lie on opposite sides (half-open, so a line through a vertex crosses once).
        var crossings = new List<double>();
        for (int i = 0, j = fence.Count - 1; i < fence.Count; j = i++)
        {
            double si = (fence[i].Easting - oE) * rx + (fence[i].Northing - oN) * ry;
            double sj = (fence[j].Easting - oE) * rx + (fence[j].Northing - oN) * ry;
            if ((si > 0) == (sj > 0)) continue;
            double f = sj / (sj - si);
            double xE = fence[j].Easting + (fence[i].Easting - fence[j].Easting) * f;
            double xN = fence[j].Northing + (fence[i].Northing - fence[j].Northing) * f;
            crossings.Add((xE - oE) * ux + (xN - oN) * uy);
        }
        crossings.Sort();

        Vec2 At(double t) => new(oE + ux * t, oN + uy * t);
        var segments = new List<List<Vec2>>();
        // Inside between each pair of crossings, kept to the densified line's extent.
        for (int c = 0; c + 1 < crossings.Count; c += 2)
        {
            double t0 = crossings[c], t1 = crossings[c + 1];
            if (t1 < 0 || t0 > tLast) continue;
            var seg = new List<Vec2>();
            if (t0 >= 0) seg.Add(At(t0));
            int inside = 0;
            for (int k = Math.Max(0, (int)Math.Floor(t0 / spacing)); k < numPts; k++)
            {
                double t = k * spacing;
                if (t <= t0) continue;
                if (t >= t1) break;
                seg.Add(At(t));
                inside++;
            }
            if (t1 <= tLast) seg.Add(At(t1));
            // A piece with none of the 2 m points inside (a corner cut short of one step) is left
            // out, as the point test leaves it out.
            if (inside > 0 && seg.Count > 1) segments.Add(seg);
        }
        return segments;
    }

    /// <summary>The track's lateral offset (an AB line densified first), the runs of it inside the fence.</summary>
    internal static List<List<Vec2>> OffsetPointsSegmented(Models.Track.Track track, double offset, List<Vec3>? fence, CurveOffsets? curve = null)
    {
        var segments = new List<List<Vec2>>();
        foreach (var line in OffsetLines(track, offset, fence, curve))
            AddInside(segments, line, fence);
        return segments;
    }

    private static List<List<Vec2>> OffsetLines(Models.Track.Track track, double offset, List<Vec3>? fence, CurveOffsets? curve)
    {
        if (track.IsPivot)
        {
            var (center, radius) = track.PivotCircle();
            return new() { CurveProcessing.PivotPass(center, radius, offset).ConvertAll(p => new Vec2(p.Easting, p.Northing)) };
        }
        if (track.Points.Count > 2)
            return (curve ?? new CurveOffsets(track, fence)).At(offset);

        return new()
        {
            DensifyLine(track.Points[0], track.Points[1], 2.0).ConvertAll(p => new Vec2(
                p.Easting + Math.Sin(p.Heading + Math.PI / 2.0) * offset,
                p.Northing + Math.Cos(p.Heading + Math.PI / 2.0) * offset))
        };
    }

    // The runs of a line inside the fence, each ending on it.
    private static void AddInside(List<List<Vec2>> segments, List<Vec2> line, List<Vec3>? fence)
    {
        double minE = double.MinValue, maxE = double.MaxValue, minN = double.MinValue, maxN = double.MaxValue;
        if (fence is { Count: > 0 })
        {
            minE = fence.Min(f => f.Easting); maxE = fence.Max(f => f.Easting);
            minN = fence.Min(f => f.Northing); maxN = fence.Max(f => f.Northing);
        }
        var allPoints = new List<(Vec2 point, bool inside)>(line.Count);
        foreach (var p in line)
            allPoints.Add((p, fence == null
                || (p.Easting >= minE && p.Easting <= maxE && p.Northing >= minN && p.Northing <= maxN
                    && GeometryMath.IsPointInPolygon(fence, p))));

        // Split into segments at boundary crossings
        var current = new List<Vec2>();
        for (int i = 0; i < allPoints.Count; i++)
        {
            var (pt, inside) = allPoints[i];

            if (inside)
            {
                // Add boundary intersection when entering from outside
                if (current.Count == 0 && i > 0 && !allPoints[i - 1].inside && fence != null)
                {
                    var crossing = FindBoundaryCrossing(allPoints[i - 1].point, pt, fence);
                    if (crossing.HasValue) current.Add(crossing.Value);
                }
                current.Add(pt);
            }
            else
            {
                // Add boundary intersection when exiting to outside
                if (current.Count > 0 && fence != null)
                {
                    var crossing = FindBoundaryCrossing(current[^1], pt, fence);
                    if (crossing.HasValue) current.Add(crossing.Value);

                    if (current.Count > 1)
                        segments.Add(current);
                    current = new List<Vec2>();
                }
            }
        }

        if (current.Count > 1)
            segments.Add(current);
    }

    /// <summary>
    /// Find where a line segment crosses the boundary polygon.
    /// Returns the intersection point closest to 'from'.
    /// </summary>
    private static Vec2? FindBoundaryCrossing(Vec2 from, Vec2 to, List<Vec3> fence)
    {
        double bestT = double.MaxValue;
        Vec2? best = null;

        double dx = to.Easting - from.Easting;
        double dy = to.Northing - from.Northing;

        for (int i = 0, j = fence.Count - 1; i < fence.Count; j = i++)
        {
            double ex = fence[i].Easting - fence[j].Easting;
            double ey = fence[i].Northing - fence[j].Northing;
            double fx = fence[j].Easting - from.Easting;
            double fy = fence[j].Northing - from.Northing;

            double denom = dx * ey - dy * ex;
            if (Math.Abs(denom) < 1e-12) continue;

            double t = (fx * ey - fy * ex) / denom;
            double u = (fx * dy - fy * dx) / denom;

            if (t >= 0 && t <= 1 && u >= 0 && u <= 1 && t < bestT)
            {
                bestT = t;
                best = new Vec2(from.Easting + dx * t, from.Northing + dy * t);
            }
        }

        return best;
    }

    /// <summary>
    /// Convert a 2-point AB line to dense points at the given spacing.
    /// Extends the line well past both ends to cover the full field.
    /// </summary>
    private static List<Vec3> DensifyLine(Vec3 a, Vec3 b, double spacing)
    {
        double dx = b.Easting - a.Easting;
        double dy = b.Northing - a.Northing;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.01) return new List<Vec3> { a, b };

        double heading = Math.Atan2(dx, dy);
        double sinH = Math.Sin(heading);
        double cosH = Math.Cos(heading);

        // Extend line 500m past each end
        double ext = 500;
        double totalLen = len + 2 * ext;
        int numPts = (int)(totalLen / spacing) + 1;

        var result = new List<Vec3>(numPts);
        double startE = a.Easting - sinH * ext;
        double startN = a.Northing - cosH * ext;

        for (int i = 0; i < numPts; i++)
        {
            double d = i * spacing;
            result.Add(new Vec3(startE + sinH * d, startN + cosH * d, heading));
        }

        return result;
    }

    /// <summary>
    /// Add a tram line at the current position (for manual recording)
    /// </summary>
    public void AddTramLine(IReadOnlyList<Vec2> points)
    {
        if (points == null || points.Count < 2)
            return;

        _parallelTramLines = Appended(_parallelTramLines, points.ToList());
        TramLinesUpdated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A copy of <paramref name="lines"/> with <paramref name="line"/> at the end;
    /// the published list itself is never changed (see the fields).</summary>
    private static List<List<Vec2>> Appended(List<List<Vec2>> lines, List<Vec2> line)
    {
        var next = new List<List<Vec2>>(lines.Count + 1);
        next.AddRange(lines);
        next.Add(line);
        return next;
    }

    /// <summary>
    /// Check if a position is on or near a tram line
    /// </summary>
    public bool IsOnTramLine(Vec3 position, double tolerance)
        => IsOnTramLine(position, tolerance, TramDisplayMode.All);

    /// <summary>
    /// As <see cref="IsOnTramLine(Vec3, double)"/>, counting only the lines the display mode
    /// shows: Lines only has no boundary tracks, Outer only no parallel lines (AgOpenGPS reads
    /// its tram control byte off the drawn lines, so a hidden line never lights a wheel; #541).
    /// Off counts nothing.
    /// </summary>
    public bool IsOnTramLine(Vec3 position, double tolerance, TramDisplayMode mode)
    {
        if (mode == TramDisplayMode.Off) return false;
        double distSq = tolerance * tolerance;

        // Take each list once: the host loop may swap in new ones meanwhile.
        if (mode != TramDisplayMode.LinesOnly)
        {
            if (IsOnPolyline(_outerBoundaryTrack, position, distSq))
                return true;

            if (IsOnPolyline(_innerBoundaryTrack, position, distSq))
                return true;

            var extraLines = _boundaryExtraLines;
            foreach (var tramLine in extraLines)
            {
                if (IsOnPolyline(tramLine, position, distSq))
                    return true;
            }
        }

        if (mode != TramDisplayMode.OuterOnly)
        {
            var parallelLines = _parallelTramLines;
            foreach (var tramLine in parallelLines)
            {
                if (IsOnPolyline(tramLine, position, distSq))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Check if a point is near a polyline
    /// </summary>
    private bool IsOnPolyline(List<Vec2> polyline, Vec3 position, double toleranceSquared)
    {
        if (polyline.Count < 2)
            return false;

        for (int i = 0; i < polyline.Count - 1; i++)
        {
            double distSq = DistanceToSegmentSquared(
                position.Easting, position.Northing,
                polyline[i].Easting, polyline[i].Northing,
                polyline[i + 1].Easting, polyline[i + 1].Northing);

            if (distSq <= toleranceSquared)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Get distance to the nearest tram line
    /// </summary>
    public double DistanceToNearestTramLine(Vec3 position)
    {
        double minDistSq = double.MaxValue;

        // Check boundary tracks
        double distSq = DistanceToPolylineSquared(_outerBoundaryTrack, position);
        if (distSq < minDistSq) minDistSq = distSq;

        distSq = DistanceToPolylineSquared(_innerBoundaryTrack, position);
        if (distSq < minDistSq) minDistSq = distSq;

        // Check parallel tram lines (each list taken once, see the fields)
        var parallelLines = _parallelTramLines;
        foreach (var tramLine in parallelLines)
        {
            distSq = DistanceToPolylineSquared(tramLine, position);
            if (distSq < minDistSq) minDistSq = distSq;
        }

        // Check boundary extra passes
        var extraLines = _boundaryExtraLines;
        foreach (var tramLine in extraLines)
        {
            distSq = DistanceToPolylineSquared(tramLine, position);
            if (distSq < minDistSq) minDistSq = distSq;
        }

        return minDistSq < double.MaxValue ? Math.Sqrt(minDistSq) : double.MaxValue;
    }

    /// <summary>
    /// Whether the tram wheel tracks are at the tool's edges (outer) or about its centre
    /// (inner), as AgOpenGPS decides it (CTram.IsTramOuterOrInner): outer when the tram
    /// width is an even number of tool widths, swapped by <see cref="TramConfig.IsOuterInverted"/>.
    /// </summary>
    public static bool IsOuter(double tramWidth, double toolWidth, bool inverted)
    {
        bool outer = toolWidth > 0 && ((int)(tramWidth / toolWidth + 0.5)) % 2 == 0;
        return inverted ? !outer : outer;
    }

    /// <summary>
    /// Detect which wheels are on tram lines, checked where the tram wheel tracks run under
    /// the tool (AgOpenGPS): ± half the wheel track about the tool's centre, or that far in
    /// from its edges when the trams are outer (<see cref="IsOuter"/>). Only a tool wider
    /// than the wheel track has tram control, and only the lines the display mode shows count
    /// (<see cref="IsOnTramLine(Vec3, double, TramDisplayMode)"/>). Returns a byte: bit 0 =
    /// right, bit 1 = left.
    /// </summary>
    public byte DetectTramWheels(Vec3 toolPosition, double toolHeading, double tolerance)
    {
        var config = configStore;
        var mode = config.Tram.DisplayMode;
        double halfTrack = config.Vehicle.TrackWidth / 2.0;
        double toolWidth = config.ActualToolWidth;
        if (toolWidth <= config.Vehicle.TrackWidth) return 0;

        double fromCentre = IsOuter(config.Tram.TramWidth, toolWidth, config.Tram.IsOuterInverted)
            ? toolWidth / 2.0 - halfTrack
            : halfTrack;
        double centre = config.Tool.Offset; // + = right of the tractor

        // Calculate left and right wheel positions
        double perpHeading = toolHeading + Math.PI / 2.0;
        double sinPerp = Math.Sin(perpHeading);
        double cosPerp = Math.Cos(perpHeading);

        var rightWheel = new Vec3(
            toolPosition.Easting + sinPerp * (centre + fromCentre),
            toolPosition.Northing + cosPerp * (centre + fromCentre),
            toolHeading);
        var leftWheel = new Vec3(
            toolPosition.Easting + sinPerp * (centre - fromCentre),
            toolPosition.Northing + cosPerp * (centre - fromCentre),
            toolHeading);

        byte result = 0;

        bool rightOn = IsOnTramLine(rightWheel, tolerance, mode) || _isRightManualOn;
        bool leftOn = IsOnTramLine(leftWheel, tolerance, mode) || _isLeftManualOn;

        if (rightOn) result |= 1;
        if (leftOn) result |= 2;

        return result;
    }

    /// <summary>
    /// Get squared distance from point to polyline
    /// </summary>
    private double DistanceToPolylineSquared(List<Vec2> polyline, Vec3 position)
    {
        if (polyline.Count < 2)
            return double.MaxValue;

        double minDistSq = double.MaxValue;

        for (int i = 0; i < polyline.Count - 1; i++)
        {
            double distSq = DistanceToSegmentSquared(
                position.Easting, position.Northing,
                polyline[i].Easting, polyline[i].Northing,
                polyline[i + 1].Easting, polyline[i + 1].Northing);

            if (distSq < minDistSq)
                minDistSq = distSq;
        }

        return minDistSq;
    }

    /// <summary>
    /// Calculate squared distance from point to line segment
    /// </summary>
    private double DistanceToSegmentSquared(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax;
        double dy = by - ay;
        double lengthSq = dx * dx + dy * dy;

        if (lengthSq < 0.0001)
        {
            // Segment is a point
            return (px - ax) * (px - ax) + (py - ay) * (py - ay);
        }

        // Project point onto line, clamped to segment
        double t = Math.Max(0, Math.Min(1, ((px - ax) * dx + (py - ay) * dy) / lengthSq));

        double projX = ax + t * dx;
        double projY = ay + t * dy;

        return (px - projX) * (px - projX) + (py - projY) * (py - projY);
    }

    /// <summary>
    /// Add a single tram line to the parallel lines collection.
    /// Used when generating per-system lines.
    /// </summary>
    public void AddTramLine(List<Vec2> points)
    {
        if (points != null && points.Count > 1)
            _parallelTramLines = Appended(_parallelTramLines, points);
    }

    /// <summary>
    /// Clear all tram lines
    /// </summary>
    public void Clear()
    {
        _outerBoundaryTrack = new List<Vec2>();
        _innerBoundaryTrack = new List<Vec2>();
        _parallelTramLines = new List<List<Vec2>>();
        _boundaryExtraLines = new List<List<Vec2>>();
        _headlandTramEdge = null;
        _isLeftManualOn = false;
        _isRightManualOn = false;

        TramLinesUpdated?.Invoke(this, EventArgs.Empty);
    }

}
