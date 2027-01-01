// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Linq;
using System.Net;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Communication;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.DataQuality;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Track;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A module's message that did not arrive whole was used all the same (#1355): one bit of a PGN 253 is the operator's
/// steer switch, and it put AutoSteer on by itself. AgOpenGPS looks at the checksum of every message first
/// (ReceiveFromAgIO).
/// </summary>
[TestFixture]
public class DamagedModuleMessageTests
{
    private sealed class NoNetwork : ILocalNetworkInfoProvider
    {
        public IReadOnlyList<LocalNetworkAddress> GetIPv4Addresses() => Array.Empty<LocalNetworkAddress>();
    }

    private static readonly IPEndPoint Module = new(IPAddress.Parse("192.168.5.126"), 5126);

    private static int Heard(byte[] message)
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        int heard = 0;
        udp.DataReceived += (_, _) => heard++;
        udp.ProcessReceivedData(message, Module);
        return heard;
    }

    private static byte[] Message(byte pgn) => PgnProtocol.BuildPacket(pgn, new byte[] { 10, 0, 0, 0, 0, 0, 3, 0 });

    private static byte[] Damaged(byte pgn)
    {
        var m = Message(pgn);
        m[11] ^= 1;
        return m;
    }

    [Test]
    public void A_message_the_app_reads_is_used_only_whole([Values(253, 250, 211, 212, 234, 237, 240, 221, 251, 252, 254)] byte pgn)
    {
        byte[] cut = Message(pgn)[..^1], longer = [.. Message(pgn), 0, 0], length = Message(pgn);
        length[4] = 200;

        Assert.Multiple(() =>
        {
            Assert.That(Heard(Message(pgn)), Is.EqualTo(1));
            Assert.That(Heard(longer), Is.EqualTo(1), "bytes after the checksum, as AgOpenGPS");
            Assert.That(Heard(Damaged(pgn)), Is.Zero, "one bit changed on the way");
            Assert.That(Heard(cut), Is.Zero, "the end missing");
            Assert.That(Heard(length), Is.Zero, "a length longer than what came");
        });
    }

    /// <summary>The hellos as the official firmwares send them, their last byte a fixed 71.</summary>
    [TestCase(126, ModuleType.AutoSteer)]
    [TestCase(123, ModuleType.Machine)]
    [TestCase(121, ModuleType.IMU)]
    public void A_module_is_heard_by_its_hello_whatever_its_last_byte(byte pgn, ModuleType module)
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        udp.ProcessReceivedData(new byte[] { 128, 129, pgn, pgn, 5, 0, 0, 0, 0, 0, 71 }, Module);
        Assert.That(udp.GetModuleIpAddress(module), Is.EqualTo("192.168.5.126"));
        Assert.That(Messages(udp).Total, Is.Zero);
    }

    /// <summary>The IMU module's (IMU_UDP_v5): 4 in the length of its 7 bytes; the Wiznet machine module's: 23 left where
    /// the checksum goes.</summary>
    [TestCase(121, 4, 134)]
    [TestCase(123, 7, 23)]
    public void A_scan_reply_is_read_as_the_official_modules_send_it(byte module, byte length, byte last)
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        udp.ProcessReceivedData(new byte[] { 128, 129, module, 203, length, 192, 168, 5, module, 192, 168, 5, last }, Module);
        Assert.That(udp.GetModuleSubnet(), Is.EqualTo("192.168.5"));
        Assert.That(Messages(udp).Total, Is.Zero);
    }

    [Test]
    public void A_message_nothing_here_reads_is_not_told_as_damaged()
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        for (int i = 0; i < 10; i++) udp.ProcessReceivedData(Damaged(160), Module);
        Assert.That(Messages(udp).Total, Is.Zero);
    }

    [Test]
    public void A_damaged_message_does_not_count_as_the_module_heard()
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        udp.ProcessReceivedData(Damaged(253), Module);
        Assert.That(udp.GetModuleIpAddress(ModuleType.AutoSteer), Is.Null);
        udp.ProcessReceivedData(Message(253), Module);
        Assert.That(udp.GetModuleIpAddress(ModuleType.AutoSteer), Is.EqualTo("192.168.5.126"));
    }

    /// <summary>The steer switch left on with AutoSteer off (the GPS was gone for a moment): a PGN 253 with one bit
    /// changed read as the switch put off, and the next good one as the operator putting it on.</summary>
    [Test]
    public void One_damaged_PGN_253_does_not_put_AutoSteer_on()
    {
        var config = new ConfigurationStore();
        var udp = new UdpCommunicationService(new NoNetwork());
        var steer = new AutoSteerService(Substitute.For<ITrackGuidanceService>(), udp, Substitute.For<IGpsService>(), config);
        var switches = new ModuleCommunicationService(config);
        int asked = 0;
        switches.AutoSteerToggleRequested += (_, _) => asked++;

        void Receive(byte[] message, bool autoSteerOn)
        {
            udp.ProcessReceivedData(message, Module);
            switches.SteerSwitchHigh = steer.LastSteerData.SteerSwitchActive;   // as MainViewModel, once a GPS cycle
            switches.CheckSwitches(new ModuleSwitchState { IsAutoSteerAuto = true, IsAutoSteerOn = autoSteerOn });
        }
        byte[] switchOn = PgnProtocol.BuildPacket(253, new byte[] { 0, 0, 0x0F, 0x27, 0xB8, 0x22, 0x01, 0 });
        byte[] switchOff = PgnProtocol.BuildPacket(253, new byte[] { 0, 0, 0x0F, 0x27, 0xB8, 0x22, 0x03, 0 });
        byte[] damaged = switchOn.ToArray();
        damaged[11] ^= 0x02;

        steer.Start();
        try
        {
            Receive(switchOff, autoSteerOn: false);
            Receive(switchOn, autoSteerOn: false);
            Assert.That(asked, Is.EqualTo(1), "the operator's own");

            Receive(switchOn, autoSteerOn: false);      // off again for the GPS, the switch still on
            Receive(damaged, autoSteerOn: false);
            Receive(switchOn, autoSteerOn: false);
            Assert.That(asked, Is.EqualTo(1), "nobody touched the switch");
        }
        finally { steer.Stop(); }
    }

    private static RefusedMessageSensor Messages(UdpCommunicationService udp) => udp.DataSensors.OfType<RefusedMessageSensor>().Single();

    [Test]
    public void Many_damaged_messages_are_told_once_by_the_sensor_that_knows_why()
    {
        var udp = new UdpCommunicationService(new NoNetwork());
        var monitor = new DataQualityMonitor();
        foreach (var sensor in udp.DataSensors) monitor.Add(sensor);
        var told = new List<(string Sensor, DataChange Change)>();
        monitor.Changed += (sensor, _, change) => told.Add((sensor.Name, change));

        for (int i = 0; i < 4; i++) udp.ProcessReceivedData(Damaged(253), Module);
        monitor.Judge(Stopwatch.GetTimestamp());
        Assert.That(told, Is.Empty, "four in a minute are counted, not told");

        udp.ProcessReceivedData(Damaged(234), Module);
        monitor.Judge(Stopwatch.GetTimestamp());
        monitor.Judge(Stopwatch.GetTimestamp());
        Assert.Multiple(() =>
        {
            Assert.That(told, Is.EqualTo(new[] { ("Module messages", DataChange.FaultBegan) }));
            Assert.That(Messages(udp).Describe(),
                Is.EqualTo("5 in the last minute arrived damaged and were not used, the last a PGN 234 from 192.168.5.126"));
            Assert.That(udp.DataSensors.Where(s => s is StreamQualityMonitor).Select(s => s.ExplainedBy), Is.All.SameAs(Messages(udp)),
                "a damaged message is also one that did not arrive");
        });
    }

    [Test]
    public void The_fault_ends_after_a_minute_without_any()
    {
        var sensor = new RefusedMessageSensor("Module messages");
        var read = new List<DataReading>();
        for (int i = 0; i < 1200; i++)
        {
            long at = (long)((100 + i * 0.1) * Stopwatch.Frequency);
            sensor.Record(whole: i is not (100 or 110 or 120 or 130 or 140), 253, Module.Address, at);
            if (i % 10 == 9) read.Add(sensor.Read(at));
        }
        int began = read.FindIndex(r => r.Faulty), ended = read.FindIndex(began, r => !r.Faulty);
        Assert.That(began, Is.EqualTo(14), "the fifth one");
        Assert.That(ended, Is.InRange(73, 75), "a minute after the last");
        Assert.That(sensor.Figures(), Is.EqualTo("whole; 5 damaged since the start (the last a PGN 253 from 192.168.5.126)"));
    }
}
