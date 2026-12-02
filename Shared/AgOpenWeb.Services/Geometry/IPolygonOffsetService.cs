// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.Geometry;

/// <summary>
/// Interface for polygon offset operations
/// </summary>
public interface IPolygonOffsetService
{
    /// <summary>
    /// Create an inward offset polygon from a boundary.
    /// </summary>
    /// <param name="boundaryPoints">Outer boundary points</param>
    /// <param name="offsetDistance">Inward offset distance in meters</param>
    /// <param name="joinType">How to handle corners</param>
    /// <returns>Offset polygon points, or null if offset collapses</returns>
    List<Vec2>? CreateInwardOffset(List<Vec2> boundaryPoints, double offsetDistance, OffsetJoinType joinType = OffsetJoinType.Round);

    /// <summary>
    /// Create an outward offset polygon from a boundary.
    /// </summary>
    /// <param name="boundaryPoints">Inner boundary points</param>
    /// <param name="offsetDistance">Outward offset distance in meters</param>
    /// <param name="joinType">How to handle corners</param>
    /// <returns>Offset polygon points</returns>
    List<Vec2>? CreateOutwardOffset(List<Vec2> boundaryPoints, double offsetDistance, OffsetJoinType joinType = OffsetJoinType.Round);

    /// <summary>
    /// Round every corner of a closed ring to at least <paramref name="radius"/>, so a vehicle
    /// that turns no tighter can drive it; straight sides stay where they are. Parts narrower
    /// than twice the radius drop out. Null if nothing is left.
    /// </summary>
    List<Vec2>? RoundCorners(List<Vec2> ring, double radius);

    /// <summary>
    /// Round the ring's outside corners (those of the area it encloses) to <paramref name="radius"/>
    /// by morphological opening: shrink by the radius, grow back with round joins. The ring only
    /// moves inward, and only at a corner tighter than the radius; an inside corner stays as it is.
    /// One ring for each piece of the opening: a part narrower than twice the radius (a neck)
    /// drops out and cuts the area in two, each piece rounded on its own. Empty when nothing is
    /// left. Each ring keeps the input's winding.
    /// </summary>
    IReadOnlyList<List<Vec2>> RoundOutsideCorners(List<Vec2> ring, double radius);

    /// <summary>
    /// Create multiple concentric offset polygons (for multi-pass headlands).
    /// </summary>
    /// <param name="boundaryPoints">Outer boundary points</param>
    /// <param name="offsetDistance">Distance per pass in meters</param>
    /// <param name="passes">Number of passes</param>
    /// <param name="joinType">How to handle corners</param>
    /// <returns>List of offset polygons from outermost to innermost</returns>
    List<List<Vec2>> CreateMultiPassOffset(List<Vec2> boundaryPoints, double offsetDistance, int passes, OffsetJoinType joinType = OffsetJoinType.Round);

    /// <summary>
    /// Calculate headings for each point in the polygon based on adjacent points.
    /// </summary>
    /// <param name="points">Polygon points</param>
    /// <returns>Points with headings as Vec3 (X, Y, Heading in radians)</returns>
    List<Vec3> CalculatePointHeadings(List<Vec2> points);

    /// <summary>
    /// Create an offset of an open polyline (not closed polygon).
    /// Used for headland segments from boundary clips.
    /// </summary>
    /// <param name="linePoints">Open polyline points</param>
    /// <param name="offsetDistance">Offset distance in meters (positive = left of travel direction)</param>
    /// <param name="joinType">How to handle corners</param>
    /// <returns>Offset line points, or null if offset fails</returns>
    List<Vec2>? CreateLineOffset(List<Vec2> linePoints, double offsetDistance, OffsetJoinType joinType = OffsetJoinType.Round);
}
