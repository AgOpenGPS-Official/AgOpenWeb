// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Globalization;
using AgOpenWeb.Services.DataQuality;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AgOpenWeb.Services.DraftCompensation;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

[TestFixture]
[NonParallelizable]
public sealed class ImplementGpsUdpReceiverTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [TestCase("PAOGI", "D0")]
    [TestCase("PANDA", "I0")]
    public void GlobeDependsOnFreshPositionEvenWhileDisarmed(string type, string flag)
    {
        var now = Epoch;
        using var rx = new ImplementGpsUdpReceiver();
        using var guidance = new ContinuousDraftGuidance(rx, () => now);
        void Send(int quality) => rx.ProcessDatagram(Encoding.ASCII.GetBytes(WithChecksum(
            $"{type},123456.00,4807.038,N,01131.000,E,{quality},12,0.9,100,0,0,90,0,0,0,W1,G5,A2,{flag}")), now);
        Assert.That(guidance.HasFreshPosition, Is.False);
        Send(5);
        Assert.That(guidance.HasFreshPosition, Is.True);
        Assert.That(guidance.HasValidImplementError, Is.False);
        now = now.AddMilliseconds(1251);
        Assert.That(guidance.HasFreshPosition, Is.False);
        Send(4);
        Assert.That(guidance.HasFreshPosition, Is.True);
        Send(0);
        Assert.That(guidance.HasFreshPosition, Is.False);
    }

    [TestCase("PAOGI", "D0")]
    [TestCase("PANDA", "I0")]
    public void SignalLossRequiresManualRearm(string type, string bad)
    {
        var now = Epoch;
        using var rx = new ImplementGpsUdpReceiver();
        using var guidance = new ContinuousDraftGuidance(rx, () => now);
        var tool = new AgOpenWeb.Models.Configuration.ToolConfig { ContinuousDraftEnabled = true,
            ImplementGpsAntennaHeight = 0 };
        void Send(string flag) => rx.ProcessDatagram(Encoding.ASCII.GetBytes(WithChecksum(
            $"{type},123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,0,90,0,0,0,W1,G5,A2,{flag}")), now);
        string good = bad[0] + "1";
        Send(good);
        Assert.That(guidance.CheckLiveSignal(tool, false, tool.CapturePassiveArm()), Is.True, "stopped with healthy signal");
        Send(bad);
        Send(good);
        Assert.That(guidance.CheckLiveSignal(tool, false, tool.CapturePassiveArm()), Is.False);
        Assert.That(guidance.CheckLiveSignal(tool, false, tool.CapturePassiveArm()), Is.False);
        Assert.That(tool.ContinuousDraftEnabled, Is.True, "worker must leave settings to host");
        tool.ContinuousDraftEnabled = false;
        tool.ContinuousDraftEnabled = true;
        Assert.That(guidance.CheckLiveSignal(tool, false, tool.CapturePassiveArm()), Is.True);
        now = now.AddSeconds(2);
        Assert.That(guidance.CheckLiveSignal(tool, false, tool.CapturePassiveArm()), Is.False);
    }

    [TestCase("PAOGI", "G20,A25,D1", 4, true)]
    [TestCase("PAOGI", "G20,A25,D0", 4, false)]
    [TestCase("PAOGI", "G20,A300,D1", 4, false)]
    [TestCase("PAOGI", "G20,A1,D1,D1", 4, false)]
    [TestCase("PANDA", "G20,A299,I1", 4, true)]
    [TestCase("PANDA", "G20,A25,I0", 4, false)]
    [TestCase("PANDA", "G20,A25", 4, false)]
    [TestCase("PANDA", "G300,A25,I1", 0, false)]
    [TestCase("PANDA", "G20,G20,A25,I1", 0, false)]
    [TestCase("PANDA", "G20,A?,I1", 4, false)]
    public void ImplementHealth(string type, string health, int quality, bool usable)
    {
        var line = WithChecksum($"{type},123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,90,0,0,0,W1,{health}");
        Assert.That(ImplementGpsUdpReceiver.TryDecode(line, Epoch, out var fix), Is.True);
        Assert.That(fix!.FixQuality, Is.EqualTo(quality));
        Assert.That(fix.HeadingDegrees.HasValue, Is.EqualTo(usable));
        Assert.That(fix.RollDegrees.HasValue, Is.EqualTo(usable));
        Assert.That(fix.HasDualHeading, Is.EqualTo(usable && type == "PAOGI"));
    }

    [TestCase("PANDA,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,900,12,0,0.00", false, 90, 1.2)]
    [TestCase("PAOGI,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,90.0,1.2,0,0.00,W1,D1", true, 90, 1.2)]
    public void DecodesAiOPositionHeadingRollAndUnits(string body, bool dual, double heading, double roll)
    {
        Assert.That(ImplementGpsUdpReceiver.TryDecode(WithChecksum(body), Epoch, out var fix), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(fix!.Latitude, Is.EqualTo(48.1173).Within(1e-6));
            Assert.That(fix.Longitude, Is.EqualTo(11.5166667).Within(1e-6));
            Assert.That(fix.FixQuality, Is.EqualTo(4));
            Assert.That(fix.SpeedMetersPerSecond, Is.EqualTo(5.5 * 0.514444).Within(1e-6));
            Assert.That(fix.HeadingDegrees, Is.EqualTo(heading));
            Assert.That(fix.RollDegrees, Is.EqualTo(roll));
            Assert.That(fix.HasDualHeading, Is.EqualTo(dual));
        });
    }

    [Test]
    public async Task ReceivesAWholePaogiDatagramOnConfiguredUdpPort()
    {
        int port;
        using (var reserve = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            port = ((IPEndPoint)reserve.Client.LocalEndPoint!).Port;

        using var receiver = new ImplementGpsUdpReceiver();
        receiver.Start(port);
        Assert.That(receiver.StartupError, Is.Empty);
        using var sender = new UdpClient();
        byte[] packet = Encoding.ASCII.GetBytes(WithChecksum(
            "PAOGI,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,5.5,90.0,1.2,0,0.00,W1,D1") + "\r\n");
        await sender.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, port));

        for (int i = 0; i < 100 && receiver.LatestFix == null; i++)
            await Task.Delay(10);

        Assert.That(receiver.LatestFix, Is.Not.Null, "the implement GPS datagram must reach the decoder");
        Assert.That(receiver.LatestFix!.HasDualHeading, Is.True);
        Assert.That(receiver.LatestFix.FixQuality, Is.EqualTo(4));
    }

    [Test]
    public void DecodesUm982KsxtAsFixedDualAntennaFix()
    {
        const string body = "KSXT,20261009001935.90,-97.18038977,48.59045030,57.6625,20.54,-1.10,0.00,3.60,0.00,3,3,27,31,0,0,0,0,0,0,,";
        Assert.That(ImplementGpsUdpReceiver.TryDecode(WithChecksum(body), Epoch, out var fix), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(fix!.Latitude, Is.EqualTo(48.59045030));
            Assert.That(fix.Longitude, Is.EqualTo(-97.18038977));
            Assert.That(fix.FixQuality, Is.EqualTo(4));
            Assert.That(fix.SpeedMetersPerSecond, Is.EqualTo(1).Within(1e-9));
            Assert.That(fix.HeadingDegrees, Is.EqualTo(20.54));
            Assert.That(fix.RollDegrees, Is.EqualTo(-1.10));
            Assert.That(fix.HasDualHeading, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AssemblesUm982GgaVtgHprFromOneDatagram(bool positionLast)
    {
        using var receiver = new ImplementGpsUdpReceiver();
        string batch = WithChecksum("GNGGA,123456.00,4807.038,N,01131.000,E,4,12,0.9,545.4,M,46.9,M,1.0,0000") + "\r\n"
            + WithChecksum("GNVTG,54.7,T,,M,5.8,N,10.8,K,D") + "\r\n"
            + WithChecksum("GNHPR,123456.00,320.961,-1.2345,000.0000,4,47,0.00,0999");
        if (positionLast) batch = string.Join("\r\n", batch.Split("\r\n").Reverse());
        receiver.ProcessDatagram(Encoding.ASCII.GetBytes(batch), Epoch);

        Assert.That(receiver.LatestFix, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(receiver.LatestFix!.Latitude, Is.EqualTo(48.1173).Within(1e-6));
            Assert.That(receiver.LatestFix.Longitude, Is.EqualTo(11.5166667).Within(1e-6));
            Assert.That(receiver.LatestFix.FixQuality, Is.EqualTo(4));
            Assert.That(receiver.LatestFix.SpeedMetersPerSecond, Is.EqualTo(3).Within(1e-9));
            Assert.That(receiver.LatestFix.HeadingDegrees, Is.EqualTo(320.961));
            Assert.That(receiver.LatestFix.RollDegrees, Is.EqualTo(-1.2345));
            Assert.That(receiver.LatestFix.HasDualHeading, Is.True);
        });
    }

    [TestCase("PANDA")]
    [TestCase("PAOGI")]
    [TestCase("KSXT")]
    [TestCase("GGA")]
    [TestCase("GNS")]
    public void Each_completed_position_counts_once_and_uses_receiver_time(string type)
    {
        using var receiver = new ImplementGpsUdpReceiver();
        var monitor = new DataQualityMonitor();
        foreach (var sensor in receiver.DataSensors) monitor.Add(sensor);
        for (int i = 0; i < 300; i++)
        {
            var time = Epoch.AddMilliseconds(i * 100);
            var utc = time.ToString("HHmmss.ff", CultureInfo.InvariantCulture);
            var line = type switch
            {
                "KSXT" => WithChecksum($"KSXT,20260101{utc},-97.18,48.59,57.6,20.54,-1.10,0,3.6,0,3,3,27,31"),
                "GGA" or "GNS" => WithChecksum($"GN{type},{utc},4807.038,N,01131.000,E,{(type == "GGA" ? "4" : "RR")},12,0.9,545.4,M") + "\r\n"
                    + WithChecksum("GNVTG,54.7,T,,M,5.8,N,10.8,K,D") + "\r\n"
                    + WithChecksum($"GNHPR,{utc},320.961,-1.2345,0,4,47"),
                _ => WithChecksum($"{type},{utc},4807.038,N,01131.000,E,4,12,0.9,100,0,0,90,0,0,0,W1,G5,A2,{(type == "PANDA" ? "I1" : "D1")}")
            };
            long tick = Stopwatch.Frequency * (1000L + i) / 10;
            receiver.ProcessDatagram(Encoding.ASCII.GetBytes(line), time, tick);
            if (i % 10 == 0) monitor.Judge(tick);
        }
        Assert.That(monitor.Readings.Select(r => r.Finding), Is.EqualTo(new[] {
            DataFinding.Even, DataFinding.InOrder, DataFinding.AtRate, DataFinding.Whole }));
        Assert.That(monitor.Readings[0].RateHz, Is.EqualTo(10).Within(.1));
        Assert.That(receiver.LatestFix!.FixQuality, Is.EqualTo(4));
        receiver.Stop();
        monitor.Judge(130 * Stopwatch.Frequency);
        Assert.That(monitor.Readings.All(r => r.Finding == DataFinding.NoData), Is.True);
    }

    [Test]
    public void Missing_fixes_and_a_slow_sender_are_distinct_and_recover()
    {
        double expected = 10;
        using var receiver = new ImplementGpsUdpReceiver(() => expected);
        var monitor = new DataQualityMonitor();
        foreach (var sensor in receiver.DataSensors) monitor.Add(sensor);
        var warnings = new List<string>();
        monitor.Changed += (sensor, _, change) => {
            if (change == DataChange.FaultBegan) warnings.Add(sensor.Name);
        };
        for (int i = 0; i < 1400; i++)
        {
            long tick = Stopwatch.Frequency * (1000L + i) / 10;
            if (i == 1000) expected = 5;
            if (i < 400 ? i % 5 != 0 : i < 600 || i % 2 == 0)
            {
                var now = Epoch.AddMilliseconds(100 * i);
                string line = WithChecksum(FormattableString.Invariant(
                    $"PANDA,{now:HHmmss.ff},4807.038,N,01131.000,E,4,12,0.9,100,0,0,90,0,0,0"));
                receiver.ProcessDatagram(Encoding.ASCII.GetBytes(line), now, tick);
            }
            if (i % 10 == 0) monitor.Judge(tick);
        }
        Assert.That(warnings, Is.EqualTo(new[] { "Implement GPS positions", "Implement GPS position rate" }));
        Assert.That(monitor.Readings.All(r => !r.Faulty), Is.True);
        Assert.That(monitor.Readings[2].NominalHz, Is.EqualTo(5));
    }

    [Test]
    public void Duplicate_times_and_damaged_sentences_are_reported_without_replacing_a_good_fix()
    {
        using var receiver = new ImplementGpsUdpReceiver();
        var monitor = new DataQualityMonitor();
        foreach (var sensor in receiver.DataSensors) monitor.Add(sensor);
        var bytes = Encoding.ASCII.GetBytes(WithChecksum("PANDA,123456.00,4807.038,N,01131.000,E,4,12,0.9,100,0,0,90,0,0,0"));
        for (int i = 0; i < 6; i++)
            receiver.ProcessDatagram(bytes, Epoch.AddMilliseconds(i * 100), (10L + i) * Stopwatch.Frequency / 10);
        var last = receiver.LatestFix;
        for (int i = 0; i < 6; i++)
            receiver.ProcessDatagram("$GNRMC,unknown*xx"u8, Epoch, 2 * Stopwatch.Frequency);
        monitor.Judge(2 * Stopwatch.Frequency);
        Assert.That(monitor.Readings.Single(r => r.Faulty).Name, Is.EqualTo("Implement GPS position times"));
        for (int i = 0; i < 5; i++)
            receiver.ProcessDatagram("$PANDA,bad*xx"u8, Epoch, 2 * Stopwatch.Frequency);
        monitor.Judge(2 * Stopwatch.Frequency);
        Assert.That(monitor.Report(), Does.Contain("Implement GPS sentences: FAULT"));
        Assert.That(receiver.LatestFix, Is.SameAs(last));
    }

    private static string WithChecksum(string body)
    {
        int checksum = 0;
        foreach (char c in body) checksum ^= c;
        return "$" + body + "*" + checksum.ToString("X2", CultureInfo.InvariantCulture);
    }
}
