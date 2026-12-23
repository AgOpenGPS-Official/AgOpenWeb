// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A turn asked with the tractor at a pose, as the app asks it: the turn leaves the pass no earlier than
/// <see cref="Ahead"/> metres ahead of where the tractor is along it.</summary>
internal static class TurnAsk
{
    /// <summary>How far ahead of the tractor these tests' turns leave the pass, metres: what a tractor at 7.2 km/h
    /// drives in the answer time allowed (<see cref="SearchOptions.DrivenInAnswerTime"/>).</summary>
    public const double Ahead = 2.0;

    public static TurnRequest From(ITurnPlanner planner, Vec3 tractor, StretchId from, Along way, StretchId to, Along landWay) =>
        new(from, way, to, landWay, planner.Locate(new Vec2(tractor.Easting, tractor.Northing), from.Pass, way).S + (int)way * Ahead);
}
