// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Globalization;
using System.IO;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.DraftCompensation;
using AgOpenWeb.Services.Profile;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

[TestFixture]
public sealed class PassiveTiltTests
{
    [TestCase(0, 3)]
    [TestCase(0, -3)]
    [TestCase(90, 3)]
    [TestCase(180, 3)]
    public void ProjectsTheWorkingPointInEitherDirection(double heading, double roll)
    {
        double rollRadians = roll * Math.PI / 180;
        double headingRadians = heading * Math.PI / 180;
        double lateral = 0.4 * Math.Cos(rollRadians) + 2 * Math.Sin(rollRadians);
        double east = 10 + 1.5 * Math.Sin(headingRadians) + lateral * Math.Cos(headingRadians);
        double north = 20 + 1.5 * Math.Cos(headingRadians) - lateral * Math.Sin(headingRadians);
        Assert.That(ImplementWorkingPoint.TryProject(east, north, 1.5, .4, 2, heading, roll, true,
            out double workEast, out double workNorth), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(workEast, Is.EqualTo(10).Within(1e-9));
            Assert.That(workNorth, Is.EqualTo(20).Within(1e-9));
        });
    }

    [Test]
    public void EnabledTiltRequiresRollAndDualHeadingButZeroHeightPreservesPriorBehavior()
    {
        Assert.That(ImplementWorkingPoint.TryProject(0, 0, 1, 0, 2, 0, null, true, out _, out _), Is.False);
        Assert.That(ImplementWorkingPoint.TryProject(0, 0, 1, 0, 2, 0, 3, false, out _, out _), Is.False);
        Assert.That(ImplementWorkingPoint.TryProject(0, 0, 1, 0, 2, 0, 90, true, out _, out _), Is.False);
        Assert.That(ImplementWorkingPoint.TryProject(0, 0, 1, 0, 0, 0, null, false, out _, out var n), Is.True);
        Assert.That(n, Is.EqualTo(-1));
    }

    [Test]
    public void ToolProfilePersistsHeightAndDefaultsOlderProfilesToZero()
    {
        var directory = Directory.CreateTempSubdirectory("passive-height-");
        try
        {
            var config = new ConfigurationStore();
            config.Tool.ImplementGpsAntennaHeight = 2.2;
            ToolProfileJsonService.Save(directory.FullName, "Test", config);
            config.Tool.ImplementGpsAntennaHeight = 1;
            Assert.That(ToolProfileJsonService.Load(directory.FullName, "Test", config), Is.True);
            Assert.That(config.Tool.ImplementGpsAntennaHeight, Is.EqualTo(2.2));
            File.WriteAllText(Path.Combine(directory.FullName, "Old.json"), """{"tool":{}}""");
            Assert.That(ToolProfileJsonService.Load(directory.FullName, "Old", config), Is.True);
            Assert.That(config.Tool.ImplementGpsAntennaHeight, Is.Zero);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestCase(0, 3, -1)]
    [TestCase(180, 3, 1)]
    [TestCase(0, -3, 1)]
    public void ReceiverRollChangesSignedCorrectionAndInvalidOrStaleFixClearsIt(
        double heading, double roll, int expectedSign)
    {
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var receiver = new ImplementGpsUdpReceiver();
        using var guidance = new ContinuousDraftGuidance(receiver, () => now);
        var plane = new LocalPlane(new Wgs84(48.1173, 11.516666666666667), new SharedFieldProperties());
        var track = TrackModel.FromABLine("A-B", new Vec3(0, -100, 0), new Vec3(0, 100, 0));
        double Update() => guidance.Update(2, 0, 10, track, plane, 0, true, true,
            false, false, 0, 0, 1, 2);
        void Feed(string rollText)
        {
            var body = FormattableString.Invariant($"PAOGI,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,{heading},{rollText},0,0,W1,D1");
            int checksum = 0;
            foreach (char c in body) checksum ^= c;
            receiver.ProcessDatagram(Encoding.ASCII.GetBytes($"${body}*{checksum:X2}"), now);
        }

        string value = roll.ToString(CultureInfo.InvariantCulture);
        Feed(value);
        Assert.That(Update(), Is.Zero);
        double WaitForCorrection()
        {
            for (int i = 0; i < 30; i++)
            {
                now = now.AddMilliseconds(200);
                Feed(value);
                double correction = Update();
                if (Math.Abs(correction) > 1e-6) return correction;
            }
            Assert.Fail("No correction after the controller interval");
            return 0;
        }

        // The test antenna is on the line, so removing right roll shifts the inferred bar left.
        Assert.That(Math.Sign(WaitForCorrection()), Is.EqualTo(-expectedSign));
        now = now.AddMilliseconds(200);
        Feed("");
        Assert.That(receiver.LatestFix!.RollDegrees, Is.Null);
        Assert.That(Update(), Is.Zero);
        now = now.AddMilliseconds(200);
        Feed(value);
        Assert.That(Update(), Is.Zero, "prior bias must not survive invalid roll");
        Assert.That(WaitForCorrection(), Is.Not.Zero);
        now = now.AddSeconds(2);
        Assert.That(Update(), Is.Zero);
    }
}
