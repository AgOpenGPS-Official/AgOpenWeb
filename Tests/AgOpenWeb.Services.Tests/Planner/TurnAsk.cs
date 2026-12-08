// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A turn asked with the tractor at a pose, as the app asks it: the turn leaves the pass no earlier than
/// <see cref="TurnSearch.AheadOfTractor"/> metres ahead of where the tractor is along it.</summary>
internal static class TurnAsk
{
    public static TurnRequest From(ITurnPlanner planner, Vec3 tractor, StretchId from, Along way, StretchId to, Along landWay) =>
        new(from, way, to, landWay, planner.Locate(new Vec2(tractor.Easting, tractor.Northing), from.Pass, way).S + (int)way * TurnSearch.AheadOfTractor);
}
