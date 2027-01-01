// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Communication;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Track;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary>
/// #1164: the ISOBUS task controller (AOG-TaskController) takes the first PGN 229 as a field
/// opened and switches section control on. AgOpenGPS sends 229 only with a job started
/// (Position.designer.cs, <c>if (isJobStarted) ... SendPgnToLoop(p_229.pgn)</c>), so the
/// modules get it only while a field is open, and one with every section off when it closes.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class Pgn229OnlyWithAFieldOpenTests
{
    private readonly List<byte[]> _sent = new();
    private AutoSteerService _autoSteer = null!;
    private GpsService _gps = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var udp = Substitute.For<IUdpCommunicationService>();
        _sent.Clear();
        udp.When(u => u.SendToModules(Arg.Any<byte[]>()))
            .Do(c => _sent.Add((byte[])c.Arg<byte[]>().Clone()));
        _gps = new GpsService();
        _gps.Start();
        _autoSteer = new AutoSteerService(new TrackGuidanceService(), udp, _gps, ConfigurationStore.Instance);
        _autoSteer.Start();
        _sent.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        _autoSteer.Stop();
        _gps.Stop();
    }

    private List<byte[]> Pgn229s() => _sent.Where(p => p[3] == PgnBuilder.PGN_SECTIONS_64).ToList();

    private void Ticks(int n)
    {
        for (int i = 0; i < n; i++) _autoSteer.SendPgnsForControlTick();
    }

    [Test]
    public void No_field_open_no_229_reaches_the_modules()
    {
        Ticks(5);

        Assert.That(Pgn229s(), Is.Empty, "the task controller would take it for a field opened");
        Assert.That(_sent.Count(p => p[3] == PgnBuilder.PGN_AUTOSTEER), Is.EqualTo(5), "254 goes on");
    }

    [Test]
    public void A_field_open_sends_229_at_once_and_at_the_keepalive()
    {
        _autoSteer.SetFieldOpen(true);

        Ticks(1);
        Assert.That(Pgn229s(), Has.Count.EqualTo(1), "on the first tick of the field");

        // Unchanged, it goes every KeepaliveTicks, AgOpenGPS's rate (#802).
        Ticks(2 * AutoSteerService.KeepaliveTicks);
        Assert.That(Pgn229s(), Has.Count.EqualTo(3));
    }

    [Test]
    public void The_field_closed_sends_one_229_with_every_section_off_then_none()
    {
        ConfigurationStore.Instance.NumSections = 20;
        _autoSteer.SetFieldOpen(true);
        _autoSteer.SetSectionBits((1UL << 18) | 0x5);
        Ticks(1);
        Assume.That(Pgn229s().Single()[5], Is.EqualTo(0x5));
        _sent.Clear();

        _autoSteer.SetFieldOpen(false);
        Ticks(5);

        var last = Pgn229s().Single();
        Assert.That(last.Skip(5).Take(8), Is.All.Zero, "all 64 sections off, the ones still set included");
        Assert.That(PgnProtocol.IsValidPacket(last, last.Length), Is.True, "with its CRC");
    }

    [Test]
    public void Opened_again_229_comes_back()
    {
        _autoSteer.SetFieldOpen(true);
        _autoSteer.SetFieldOpen(false);
        Ticks(2);
        _sent.Clear();

        _autoSteer.SetFieldOpen(true);
        Ticks(1);

        Assert.That(Pgn229s(), Has.Count.EqualTo(1), "on the first tick, not at the next keepalive");
    }
}
