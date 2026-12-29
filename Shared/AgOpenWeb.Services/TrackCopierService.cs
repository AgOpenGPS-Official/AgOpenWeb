// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services;

/// <summary>
/// Stateless utility for porting guidance tracks between fields.
/// Each source point is taken to be in the source field's local plane,
/// projected up to WGS84, then projected back down into the target
/// plane. Per-point headings are recomputed from the converted geometry
/// because rotating between planes can shift heading near the edges.
/// </summary>
public sealed class TrackCopierService : ITrackCopierService
{
    public List<TrackModel> ConvertTracks(
        IReadOnlyList<TrackModel> tracks,
        LocalPlane sourcePlane,
        LocalPlane targetPlane)
    {
        if (tracks == null || tracks.Count == 0)
            return new List<TrackModel>();

        var converted = new List<TrackModel>(tracks.Count);
        foreach (var source in tracks)
        {
            converted.Add(ConvertSingleTrack(source, sourcePlane, targetPlane));
        }
        return converted;
    }

    public int CopyTracksToField(
        string sourceFieldDirectory,
        string targetFieldDirectory,
        IReadOnlyList<TrackModel> tracks,
        SharedFieldProperties? sharedFieldProperties = null)
    {
        if (tracks == null || tracks.Count == 0) return 0;

        var props = sharedFieldProperties ?? new SharedFieldProperties();

        var sourceOrigin = LoadOrigin(sourceFieldDirectory);
        var targetOrigin = LoadOrigin(targetFieldDirectory);

        var sourcePlane = new LocalPlane(sourceOrigin, props);
        var targetPlane = new LocalPlane(targetOrigin, props);

        var convertedTracks = ConvertTracks(tracks, sourcePlane, targetPlane);

        // Append-then-save so existing tracks in the target field aren't lost. Loading the
        // target first imports an AgOpenGPS field, so its TrackLines.txt can't later be
        // imported over what's written here.
        new FieldService().LoadField(targetFieldDirectory);
        var existing = GeoJsonFieldService.LoadTracks(targetFieldDirectory);
        existing.AddRange(convertedTracks);
        GeoJsonFieldService.SaveTracks(targetFieldDirectory, existing);

        return convertedTracks.Count;
    }

    private static TrackModel ConvertSingleTrack(TrackModel source, LocalPlane sourcePlane, LocalPlane targetPlane)
    {
        // Step 1: project every point through source → WGS84 → target.
        // Heading is left at zero here; we recompute below from the
        // converted geometry so it's consistent with the new positions.
        Vec3 Convert(double easting, double northing)
        {
            var wgs = sourcePlane.ConvertGeoCoordToWgs84(new GeoCoord(northing, easting));
            var targetGeo = targetPlane.ConvertWgs84ToGeoCoord(wgs);
            return new Vec3(targetGeo.Easting, targetGeo.Northing, 0);
        }
        var convertedPoints = new List<Vec3>(source.Points.Count);
        foreach (var p in source.Points) convertedPoints.Add(Convert(p.Easting, p.Northing));

        // Step 2: recompute headings from the converted geometry.
        RecomputeHeadings(convertedPoints, source.IsClosed);

        return new TrackModel
        {
            Name = source.Name,
            Type = source.Type,
            IsClosed = source.IsClosed,
            // driven on the line itself in the copy too: left out, its passes moved half a pass
            NoPassOffset = source.NoPassOffset,
            NudgeDistance = source.NudgeDistance,
            PassWidth = source.PassWidth,
            Nudge = source.Nudge,
            Placed = source.Placed is { } ends
                ? new PlacedEnds(Convert(ends.A.Easting, ends.A.Northing), Convert(ends.B.Easting, ends.B.Northing)) : null,
            IsVisible = true, // Copied tracks should be visible by default
            Points = convertedPoints,
            // Reset worked paths — they're meaningless in the new field's coordinate system
            WorkedPaths = new HashSet<int>(),
        };
    }

    /// <summary>
    /// Replace each point's heading with the bearing from this point to the
    /// next. The last point inherits the second-to-last point's heading
    /// (matching upstream <c>TrackCopier</c>'s behavior). For 2-point AB
    /// lines both points share the same heading, which is correct.
    /// For closed loops (water pivot), the last point bridges back to the
    /// first.
    /// </summary>
    private static void RecomputeHeadings(List<Vec3> pts, bool isClosed)
    {
        if (pts.Count < 2) return;

        for (int i = 0; i < pts.Count - 1; i++)
        {
            double heading = NormalizeHeading(
                Math.Atan2(pts[i + 1].Easting - pts[i].Easting,
                          pts[i + 1].Northing - pts[i].Northing));
            pts[i] = new Vec3(pts[i].Easting, pts[i].Northing, heading);
        }

        // Last point
        double lastHeading;
        if (isClosed)
        {
            lastHeading = NormalizeHeading(
                Math.Atan2(pts[0].Easting - pts[^1].Easting,
                          pts[0].Northing - pts[^1].Northing));
        }
        else
        {
            lastHeading = pts[^2].Heading;
        }
        pts[^1] = new Vec3(pts[^1].Easting, pts[^1].Northing, lastHeading);
    }

    private static double NormalizeHeading(double heading)
    {
        const double TwoPi = Math.PI * 2.0;
        // Guard against the 0/2π wrap: a round-trip through WGS84 can leave
        // an "exactly zero" Atan2 result as a tiny negative residual. Without
        // this clamp the `while (heading < 0)` flip would produce ~2π for
        // what should stay ~0 — visually identical but breaks tests and
        // surprises any code that compares headings near zero.
        if (Math.Abs(heading) < 1e-9) return 0;
        while (heading < 0) heading += TwoPi;
        while (heading >= TwoPi) heading -= TwoPi;
        return heading;
    }

    /// <summary>
    /// Read the WGS84 origin of a field directory (field.geojson, or its AgOpenGPS files if
    /// not yet imported), without changing it.
    /// </summary>
    private static Wgs84 LoadOrigin(string fieldDirectory)
    {
        var field = new FieldService().PeekField(fieldDirectory);
        return new Wgs84(field.Origin.Latitude, field.Origin.Longitude);
    }
}
