// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// MainViewModel partial: web/remote-client entry points for Field Builder stage 4 —
/// on-map point editing. The browser captures the dragged point positions and ships them;
/// the host rebuilds the track (heading recompute) or headland segment (snap to boundary,
/// re-extract arc, re-offset, rebuild) and persists, mirroring the native edit-session save.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Replace a track's geometry with dragged points (2 = AB line, more = curve),
    /// recomputing per-point heading. Mirrors native CreateABLineFromPoints / curve create.</summary>
    public void RemoteSaveTrackEdit(int index, List<(double e, double n)> pts)
    {
        if (index < 0 || index >= SavedTracks.Count || pts.Count < 2 || HasUnsavedChange(SavedTracks[index])) return;
        var track = SavedTracks[index];
        // A point that isn't a number would be saved and break guidance on this track; A and B on
        // one spot give it no heading (the same rule as Drive AB / Draw AB, #627).
        if (pts.Any(p => !double.IsFinite(p.e) || !double.IsFinite(p.n)))
        {
            ReportFailure($"'{track.Name}' not changed: a point has no position");
            return;
        }
        if (pts.Count == 2 && GeometryMath.Distance(pts[0].e, pts[0].n, pts[1].e, pts[1].n) < 1.0)
        {
            ReportFailure("A and B must be at least 1 m apart");
            return;
        }

        var newPts = new List<Vec3>(pts.Count);
        if (pts.Count == 2)
        {
            double h = Math.Atan2(pts[1].e - pts[0].e, pts[1].n - pts[0].n);
            newPts.Add(new Vec3(pts[0].e, pts[0].n, h));
            newPts.Add(new Vec3(pts[1].e, pts[1].n, h));
            track.Type = TrackType.ABLine;
        }
        else
        {
            for (int i = 0; i < pts.Count; i++)
            {
                double h = i < pts.Count - 1
                    ? Math.Atan2(pts[i + 1].e - pts[i].e, pts[i + 1].n - pts[i].n)
                    : (newPts.Count > 0 ? newPts[^1].Heading : 0);
                newPts.Add(new Vec3(pts[i].e, pts[i].n, h));
            }
            track.Type = TrackType.Curve;
        }

        (track.Points, track.Placed) = (newPts, track.Placed?.Reshaped(track.Points, newPts));
        // Refresh guidance only if this is the active track; editing another track must
        // not make it the active one (#111).
        if (track == SelectedTrack) OnSelectedTrackGeometryChanged();
        else SaveTracksToFile();
        OnTrackVisibilityChanged();
    }

    /// <summary>Re-point a Line/Curve headland segment from two dragged endpoints (snapped to
    /// the boundary), re-extracting the boundary arc for curves, then re-offset + rebuild.
    /// Whole-boundary segments aren't point-edited.</summary>
    public void RemoteSaveHeadlandEdit(int index, double e1, double n1, double e2, double n2)
    {
        if (index < 0 || index >= HeadlandSegments.Count) return;
        var seg = HeadlandSegments[index];
        if (seg.Type == HeadlandSegmentType.Boundary) return;

        var boundary = State.Field.CurrentBoundary?.OuterBoundary;
        if (boundary?.Points == null || boundary.Points.Count < 3) return;

        int idx1 = HeadlandGeometry.FindNearestBoundaryVertex(boundary.Points, e1, n1);
        int idx2 = HeadlandGeometry.FindNearestBoundaryVertex(boundary.Points, e2, n2);
        if (idx1 < 0 || idx2 < 0 || idx1 == idx2) return;

        var before = _sessionData.Headland.Copy();
        if (seg.Type == HeadlandSegmentType.Curve)
        {
            var ring = HeadlandGeometry.ExtractBoundaryRing(boundary.Points, idx1, idx2);
            if (ring.Count < 2) return;
            seg.BoundaryPoints = ring;
        }
        else
        {
            var p1 = boundary.Points[idx1];
            var p2 = boundary.Points[idx2];
            seg.BoundaryPoints = new List<Vec3>
            {
                new(p1.Easting, p1.Northing, p1.Heading),
                new(p2.Easting, p2.Northing, p2.Heading),
            };
        }
        seg.BoundaryStartIndex = idx1;
        seg.BoundaryEndIndex = idx2;
        _sessionData.Headland.Remember(before);

        ComputeSegmentOffset(seg);
        SelectedHeadlandSegment = seg;
        BuildHeadlandFromSegments();
    }
}
