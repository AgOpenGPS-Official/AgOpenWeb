// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Services.DraftCompensation;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public sealed class ImplementPaogiAttitudeReplayTests
{
    [TestCase(2d, ",W1,D0", "", "")]
    [TestCase(0d, ",W1,D0", "0.00", "0.00")]
    [TestCase(2d, ",W1", "0.00", "0.00")]
    [TestCase(2d, ",W1,D1,D0", "0.00", "0.00")]
    [TestCase(2d, ",W1,D1,D1", "0.00", "0.00")]
    [TestCase(2d, ",W1,D9", "0.00", "0.00")]
    [TestCase(2d, ",W1,D1", "0.00", "")]
    [TestCase(2d, ",W1,D1", "0.00", "46.00")]
    public void FixedPositionWithUntrustedAttitudeClearsImmediatelyAndRecoversCleanly(
        double height, string suffix, string badHeading, string badRoll)
    {
        var now = new DateTime(2026, 12, 11, 12, 34, 56, DateTimeKind.Utc);
        using var receiver = new ImplementGpsUdpReceiver();
        using var guidance = new ContinuousDraftGuidance(receiver, () => now);
        var plane = new LocalPlane(new Wgs84(48.1173, 11.5166666667), new SharedFieldProperties());
        var pass = TrackModel.FromABLine("AB", new Vec3(0, -100, 0), new Vec3(0, 100, 0));
        static double Ddmm(double d) => Math.Floor(d) * 100 + (d - Math.Floor(d)) * 60;

        double Send(int frame, string tail, string heading, string roll)
        {
            var wgs = plane.ConvertGeoCoordToWgs84(new GeoCoord(-6 + frame * .2, .40));
            now = now.AddMilliseconds(100);
            string body = FormattableString.Invariant(
                $"PAOGI,{now:HHmmss.ff},{Ddmm(wgs.Latitude):F8},N,{Ddmm(wgs.Longitude):F8},E,4,12,0.9,100,0,3.888,{heading},{roll},0.00,0{tail}");
            int checksum = 0;
            foreach (char c in body) checksum ^= c;
            receiver.ProcessDatagram(Encoding.ASCII.GetBytes("$" + body + $"*{checksum:X2}\r\n"), now);
            Assert.That(receiver.LatestFix!.ReceivedUtc, Is.EqualTo(now));
            Assert.That(receiver.LatestFix.FixQuality, Is.EqualTo(4));
            return guidance.Update(2, 0, frame * .2, pass, plane, 0, true, true, false, false, 0, 0, 1, height);
        }

        double applied = 0;
        for (int i = 0; i < 60; i++) applied = Send(i, ",W1,D1", "0.00", "3.00");
        Assert.That(applied, Is.LessThan(-.02));
        Assert.That(Send(60, suffix, badHeading, badRoll), Is.Zero);
        Assert.That(receiver.LatestFix!.HeadingDegrees, Is.Null);
        Assert.That(receiver.LatestFix.RollDegrees, Is.Null);
        Assert.That(guidance.HasValidImplementError, Is.False);
        Assert.That(guidance.ImplementDualAttitudeUnavailable, Is.True);
        Assert.That(Send(61, suffix, badHeading, badRoll), Is.Zero);
        Assert.That(Send(62, ",W0,D1", "0.00", "0.00"), Is.Zero, "starts clean");
        Assert.That(receiver.LatestFix!.RollDegrees, Is.Zero, "real zero roll remains valid");
        Assert.That(guidance.HasValidImplementError, Is.True);
        Assert.That(guidance.ImplementDualAttitudeUnavailable, Is.False);
        double recovered = 0;
        for (int i = 63; i < 123; i++)
            recovered = Send(i, ",W0,D1", "0.00", "0.00");
        Assert.That(recovered, Is.Negative);
        Assert.That(pass.Points.Select(p => p.Easting), Is.EqualTo(new[] { 0d, 0d }));
    }
}
