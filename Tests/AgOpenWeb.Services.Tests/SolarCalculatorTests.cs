// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// #1390: auto day/night compared the time with a sunrise and a sunset of one UTC date, so wherever
/// the sun sets after midnight UTC it was night all day, and near the poles it could throw.
/// </summary>
[TestFixture]
public class SolarCalculatorTests
{
    private static DateTime Utc(int month, int day, double hour = 0) =>
        new DateTime(2026, month, day, 0, 0, 0, DateTimeKind.Utc).AddHours(hour);

    /// <summary>Hours of day in the 24 h from local midnight, looked at every minute.</summary>
    private static double HoursOfDay(double lat, double lon, int month, int day)
    {
        var start = Utc(month, day, -lon / 15.0);
        return Enumerable.Range(0, 24 * 60).Count(m => SolarCalculator.IsDay(lat, lon, start.AddMinutes(m))) / 60.0;
    }

    [Test]
    public void AtLocalNoonItIsDay_AndAtLocalMidnightNight_AllRoundTheWorld_AllYear(
        [Values(-45.0, -32.0, 0.0, 38.7, 52.0)] double lat, [Values(1, 3, 6, 9, 12)] int month)
    {
        Assert.Multiple(() =>
        {
            for (double lon = -180; lon <= 180; lon += 7.5)
            {
                Assert.That(SolarCalculator.IsDay(lat, lon, Utc(month, 21, 12 - lon / 15.0)), Is.True, $"noon at {lon}");
                Assert.That(SolarCalculator.IsDay(lat, lon, Utc(month, 21, 24 - lon / 15.0)), Is.False, $"midnight at {lon}");
            }
        });
    }

    // The length of the day does not depend on the longitude. Equinox just over 12 h (the sun's
    // radius and the refraction), solstices from the latitude.
    [TestCase(38.7, -9.1, 6, 14.9, TestName = "Lisbon, June")]
    [TestCase(41.6, -93.6, 6, 15.2, TestName = "Des Moines, June")]
    [TestCase(41.6, -93.6, 12, 9.1, TestName = "Des Moines, December")]
    [TestCase(36.7, -119.8, 3, 12.2, TestName = "Fresno, March")]
    [TestCase(-32.0, 115.9, 12, 14.2, TestName = "Perth, December")]
    [TestCase(-43.5, 172.6, 6, 8.9, TestName = "Christchurch, June")]
    public void TheDayIsAsLongAsItIs(double lat, double lon, int month, double hours)
    {
        Assert.That(HoursOfDay(lat, lon, month, 21), Is.EqualTo(hours).Within(0.15));
    }

    // Greenwich, 21 June 2026: sunrise 03:43 UTC, sunset 20:21 UTC.
    [Test]
    public void TheChangeComesAtSunriseAndSunset()
    {
        bool At(int h, int m) => SolarCalculator.IsDay(51.48, 0.0, Utc(6, 21, h + m / 60.0));

        Assert.Multiple(() =>
        {
            Assert.That(At(3, 38), Is.False, "5 minutes before sunrise");
            Assert.That(At(3, 48), Is.True, "5 minutes after sunrise");
            Assert.That(At(20, 16), Is.True, "5 minutes before sunset");
            Assert.That(At(20, 26), Is.False, "5 minutes after sunset");
        });
    }

    [Test]
    public void NearThePoles_EveryDayOfTheYearHasAnAnswer()
    {
        for (double lat = 64; lat <= 90; lat += 0.5)
            for (int day = 0; day < 365; day++)
            {
                double up = SolarCalculator.ElevationDegrees(lat, 20, Utc(1, 1, 24 * day));
                Assert.That(double.IsFinite(up), Is.True, $"{lat}, day {day}");
            }

        Assert.That(HoursOfDay(70, 20, 6, 21), Is.EqualTo(24), "midnight sun");
        Assert.That(HoursOfDay(70, 20, 12, 21), Is.Zero, "polar night");
    }
}
