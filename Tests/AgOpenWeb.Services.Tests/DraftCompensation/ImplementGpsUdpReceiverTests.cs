// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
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
        guidance.CheckLiveSignal(tool, false);
        Assert.That(tool.ContinuousDraftEnabled, Is.True, "stopped with healthy signal");
        Send(bad);
        Send(good);
        guidance.CheckLiveSignal(tool, false);
        Assert.That(tool.ContinuousDraftEnabled, Is.False);
        guidance.CheckLiveSignal(tool, false);
        Assert.That(tool.ContinuousDraftEnabled, Is.False);
        tool.ContinuousDraftEnabled = true;
        guidance.CheckLiveSignal(tool, false);
        Assert.That(tool.ContinuousDraftEnabled, Is.True);
        now = now.AddSeconds(2);
        guidance.CheckLiveSignal(tool, false);
        Assert.That(tool.ContinuousDraftEnabled, Is.False);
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

    [Test]
    public void AssemblesUm982GgaVtgHprFromOneDatagram()
    {
        using var receiver = new ImplementGpsUdpReceiver();
        string batch = WithChecksum("GNGGA,123456.00,4807.038,N,01131.000,E,4,12,0.9,545.4,M,46.9,M,1.0,0000") + "\r\n"
            + WithChecksum("GNVTG,54.7,T,,M,5.8,N,10.8,K,D") + "\r\n"
            + WithChecksum("GNHPR,123456.00,320.961,-1.2345,000.0000,4,47,0.00,0999");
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

    private static string WithChecksum(string body)
    {
        int checksum = 0;
        foreach (char c in body) checksum ^= c;
        return "$" + body + "*" + checksum.ToString("X2", CultureInfo.InvariantCulture);
    }
}
