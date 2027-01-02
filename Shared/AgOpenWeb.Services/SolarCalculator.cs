// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services;

/// <summary>
/// Whether the sun is up, from the position and the time. Low-precision solar position (the
/// Astronomical Almanac's, good to about 0.01 degrees): the sun's height is worked out for the
/// moment itself. Sunrise and sunset are not compared: they fall on two UTC dates wherever the sun
/// sets after midnight UTC (Australia, New Zealand, much of North America, #1390), and near the
/// poles there are days without one of them.
/// </summary>
public static class SolarCalculator
{
    /// <summary>The height of the sun's centre at sunrise and sunset: its radius and the air's refraction.</summary>
    private const double HorizonDegrees = -0.833;

    /// <summary>True if the sun is up at the position (degrees) at <paramref name="utc"/>.</summary>
    public static bool IsDay(double latitude, double longitude, DateTime utc) =>
        ElevationDegrees(latitude, longitude, utc) > HorizonDegrees;

    /// <summary>The height of the sun's centre above the horizon, in degrees (refraction left out).</summary>
    public static double ElevationDegrees(double latitude, double longitude, DateTime utc)
    {
        // Days since noon UTC on 1 January 2000.
        double d = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;
        double meanLongitude = 280.460 + 0.9856474 * d;
        double meanAnomaly = Rad(357.528 + 0.9856003 * d);
        double eclipticLongitude = Rad(meanLongitude + 1.915 * Math.Sin(meanAnomaly) + 0.020 * Math.Sin(2 * meanAnomaly));
        double obliquity = Rad(23.439 - 0.0000004 * d);

        double declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude));
        double rightAscension = Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude));
        double siderealTime = Rad((280.46062 + 360.98564737 * d) % 360 + longitude);
        double hourAngle = siderealTime - rightAscension;

        double lat = Rad(latitude);
        double sinElevation = Math.Sin(lat) * Math.Sin(declination)
            + Math.Cos(lat) * Math.Cos(declination) * Math.Cos(hourAngle);
        return Math.Asin(Math.Clamp(sinElevation, -1.0, 1.0)) * 180.0 / Math.PI;
    }

    private static double Rad(double degrees) => degrees * Math.PI / 180.0;
}
