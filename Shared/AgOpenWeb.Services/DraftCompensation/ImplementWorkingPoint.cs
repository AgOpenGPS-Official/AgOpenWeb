// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Projects the antenna's rigid lever arm into the horizontal world plane.</summary>
internal static class ImplementWorkingPoint
{
    internal static bool TryProject(double east, double north, double forward, double right,
        double height, double? heading, double? roll, bool trustedAttitude, out double workEast, out double workNorth)
    {
        workEast = east;
        workNorth = north;
        if (!double.IsFinite(east) || !double.IsFinite(north) || !double.IsFinite(forward)
            || !double.IsFinite(right) || !double.IsFinite(height) || height < 0) return false;
        if (forward == 0 && right == 0 && height == 0) return true;
        if (heading is not double headingDegrees || !double.IsFinite(headingDegrees)) return false;

        double lateral = right;
        if (height > 0)
        {
            // Positive roll tilts the up axis toward implement-right. Never mistake missing
            // roll for level ground. Require paired body heading and roll.
            if (!trustedAttitude || roll is not double rollDegrees || !double.IsFinite(rollDegrees)
                || Math.Abs(rollDegrees) > 45) return false;
            double r = rollDegrees * (Math.PI / 180);
            lateral = right * Math.Cos(r) + height * Math.Sin(r);
        }

        double h = headingDegrees * (Math.PI / 180);
        workEast -= forward * Math.Sin(h) + lateral * Math.Cos(h);
        workNorth -= forward * Math.Cos(h) - lateral * Math.Sin(h);
        return double.IsFinite(workEast) && double.IsFinite(workNorth);
    }
}
