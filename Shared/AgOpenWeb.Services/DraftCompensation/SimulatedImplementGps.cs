// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Builds a virtual implement GNSS fix for passive-guidance simulation.</summary>
public static class SimulatedImplementGps
{
    // toolPosition is the origin of the drawn section spans. Their midpoint is
    // toolOffset to the right, even when the tractor and drill headings differ.
    public static ImplementGpsFix Create(DateTime receivedUtc, Position tractor,
        AgOpenWeb.Models.Base.Vec3 toolPosition, double heading, double toolOffset,
        double antennaForeAftMeters, double antennaRightMeters)
    {
        double sin = Math.Sin(heading), cos = Math.Cos(heading);
        double workEast = toolPosition.Easting + toolOffset * cos;
        double workNorth = toolPosition.Northing - toolOffset * sin;

        // Invert ImplementWorkingPoint.TryProject: antenna = working point + its
        // forward/right lever arm. Simulated roll is level, so antenna height adds no
        // horizontal displacement and is correctly removed by the normal projector.
        double antennaEast = workEast + antennaForeAftMeters * sin + antennaRightMeters * cos;
        double antennaNorth = workNorth + antennaForeAftMeters * cos - antennaRightMeters * sin;

        return new ImplementGpsFix(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc),
            tractor.Latitude, tractor.Longitude, FixQuality: 4,
            SpeedMetersPerSecond: Math.Abs(tractor.Speed), HeadingDegrees: heading * 180 / Math.PI,
            RollDegrees: 0, HasDualHeading: true,
            LocalEastingMeters: antennaEast, LocalNorthingMeters: antennaNorth);
    }
}
