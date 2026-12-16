// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Globalization;
using AgOpenWeb.Services.DraftCompensation;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

[TestFixture]
public sealed class TwolPassiveControllerTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void PersistentRightSideErrorShiftsGuidanceLineLeft()
    {
        var controller = new TwolPassiveController();
        double result = 0;
        for (int i = 0; i < 200; i++)
            result = Update(controller, Epoch.AddSeconds(i * 0.1), 0.1);

        Assert.That(result, Is.LessThan(-0.1));
        Assert.That(result, Is.GreaterThanOrEqualTo(-1));
        Assert.That(controller.CorrectionReason, Is.Not.EqualTo("Waiting"));
    }

    [Test]
    public void OffsetStaysWithinLimitAndCorrectionStepsAreBounded()
    {
        var controller = new TwolPassiveController();
        DateTime previousTime = Epoch;
        double previous = Update(controller, previousTime, 10);
        double current = previous;

        for (int i = 1; i < 1000; i++)
        {
            DateTime now = Epoch.AddMilliseconds(i * 100);
            current = Update(controller, now, 10);
            Assert.That(Math.Abs(current - previous), Is.LessThanOrEqualTo(0.2000001));
            Assert.That(Math.Abs(current), Is.LessThanOrEqualTo(1.0));
            previous = current;
        }

        Assert.That(current, Is.EqualTo(-1.0).Within(1e-9));
    }

    [Test]
    public void CrossingReleasesTheOffsetBeforeItCanPullTheToolFurtherAcross()
    {
        var controller = new TwolPassiveController();
        for (int i = 0; i < 100; i++)
            Update(controller, Epoch.AddSeconds(i * 0.1), 0.12);

        double before = controller.OffsetMeters;
        Assert.That(before, Is.LessThan(0));

        bool released = false;
        double previous = before;
        for (int i = 100; i < 110; i++)
        {
            double current = Update(controller, Epoch.AddSeconds(i * 0.1), -0.12);
            if (controller.CorrectionReason.StartsWith("Release", StringComparison.Ordinal))
            {
                Assert.That(current, Is.GreaterThan(previous));
                Assert.That(current, Is.LessThanOrEqualTo(0));
                released = true;
                break;
            }
            previous = current;
        }

        Assert.That(released, Is.True);
    }

    [Test]
    public void InvalidInputAndLongGpsGapClearTheRetainedOffset()
    {
        var controller = new TwolPassiveController();
        for (int i = 0; i < 100; i++)
            Update(controller, Epoch.AddSeconds(i * 0.1), 0.1);

        Assert.That(Update(controller, Epoch.AddSeconds(30), 0), Is.Zero);
        Assert.That(controller.OffsetMeters, Is.Zero);
        Assert.That(Update(controller, Epoch.AddSeconds(31), double.NaN), Is.Zero);
        Assert.That(controller.OffsetMeters, Is.Zero);
    }

    [Test]
    public void DecoderReadsPaogiPositionAndRejectsBadChecksum()
    {
        string sentence = WithChecksum("PAOGI,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,90.0,2.5,0,0,W1,D1");
        Assert.That(ImplementGpsUdpReceiver.TryDecode(sentence, Epoch, out var fix), Is.True);
        Assert.That(fix, Is.Not.Null);
        Assert.That(fix!.Latitude, Is.EqualTo(48.1173).Within(1e-6));
        Assert.That(fix.Longitude, Is.EqualTo(11.5166667).Within(1e-6));
        Assert.That(fix.FixQuality, Is.EqualTo(4));
        Assert.That(fix.SpeedMetersPerSecond, Is.EqualTo(5.5 * 0.514444).Within(1e-6));
        Assert.That(fix.HeadingDegrees, Is.EqualTo(90));
        Assert.That(fix.HasDualHeading, Is.True);

        char replacement = sentence[^1] == '0' ? '1' : '0';
        Assert.That(ImplementGpsUdpReceiver.TryDecode(sentence[..^1] + replacement, Epoch, out _), Is.False);
    }

    private static double Update(TwolPassiveController controller, DateTime nowUtc, double errorMeters)
        => controller.Update(nowUtc, errorMeters, previewSeconds: 0, intervalSeconds: 4,
            tracking: 100, motion: 100, acquire: 100, strength: 100,
            maximumOffsetMeters: 1, earlyCorrection: true);

    private static string WithChecksum(string body)
    {
        int checksum = 0;
        foreach (char c in body) checksum ^= c;
        return "$" + body + "*" + checksum.ToString("X2", CultureInfo.InvariantCulture);
    }
}
