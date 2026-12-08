// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The one place the app's field, track, rig and settings become the planner's inputs
/// (Plans/UTURN_PLANNER_BUILD_PLAN.md, Phase 2: one builder for every rig). The pass spacing, the
/// tool's geometry and the nudge are read as the guidance reads them, so pass <c>n</c> of the
/// planner is pass <c>n</c> on the screen.
/// </summary>
public static class PlannerInputsFromApp
{
    /// <summary>
    /// The planner's inputs, or null when there is nothing to plan in: no outer boundary with three
    /// points, or no track with two.
    /// </summary>
    /// <param name="boundary">The field's boundaries: the outer one is the fence, its hard flag the
    /// fence's; the inner ones not drive-through are the obstacles.</param>
    /// <param name="track">The track guided on.</param>
    /// <param name="nudge">The guidance's nudge, metres, positive to the right of A to B.</param>
    /// <param name="config">The vehicle, the tool, its sections and overlap, the U-turn settings.</param>
    /// <param name="workHeadland">The operator's headland line, where there is one.</param>
    public static PlannerInputs? Build(Boundary? boundary, Models.Track.Track? track, double nudge,
        ConfigurationStore config, IReadOnlyList<Vec3>? workHeadland)
    {
        if (boundary?.OuterBoundary is not { IsValid: true } outer || track is null || track.Points.Count < 2)
            return null;

        var fence = outer.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
        var obstacles = boundary.InnerBoundaries
            .Where(b => b.IsValid && !b.IsDriveThrough)
            .Select(b => (IReadOnlyList<Vec2>)b.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList())
            .ToList();
        var workArea = workHeadland is { Count: >= 3 }
            ? workHeadland.Select(p => new Vec2(p.Easting, p.Northing)).ToList()
            : null;

        // As the guidance: the width of the sections in use, less the overlap (GuidanceStep).
        double width = config.ActualToolWidth;
        var guidance = config.Guidance;
        return new PlannerInputs(
            new PlannerField(fence, outer.IsHard, obstacles, workArea),
            new PlannerTrack(track.Points.ToList(), track.IsClosed, track.NoPassOffset, nudge, track.IsPivot),
            new PlannerRig(RigGeometry.Geometry(config.Vehicle, config.Tool, width), width - config.Tool.Overlap),
            // The landing room is the operator's Extension (the leg out of the turn along the new pass, saved with
            // the tool): what this rig needs to come straight on a pass at the speed it is worked at.
            new TurnSettings(guidance.UTurnRadius, guidance.UTurnDistanceFromBoundary, guidance.MaxTurnLength, guidance.UTurnExtension));
    }
}
