// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Track;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// #802: PGN 239 and 229 go to the modules on the tick they change and, unchanged, at AgOpenGPS's
/// rate (once a fix, 10 a second). Sent on every 10 ms tick they were 200 broadcast packets a second
/// that every board on the network reads: AgOpenGPS's Nano modules (ENC28J60) overflowed their
/// receive buffer beside AgOpenWeb, and not beside AgOpenGPS. A section change still goes out on its
/// own tick (#311).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class MachinePgnsOnChangeTests
{
    private readonly List<(int Tick, byte[] Pgn)> _sent = new();
    private AutoSteerService _autoSteer = null!;
    private GpsService _gps = null!;
    private int _tick;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        ConfigurationStore.Instance.NumSections = 16;
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.When(u => u.SendToModules(Arg.Any<byte[]>()))
            .Do(c => _sent.Add((_tick, (byte[])c.Arg<byte[]>().Clone())));
        _gps = new GpsService();
        _gps.Start();
        _autoSteer = new AutoSteerService(new TrackGuidanceService(), udp, _gps, ConfigurationStore.Instance);
        _autoSteer.Start();
        _autoSteer.SetFieldOpen(true);
        _sent.Clear();
        _tick = 0;
    }

    [TearDown]
    public void TearDown()
    {
        _autoSteer.Stop();
        _gps.Stop();
    }

    private void Ticks(int n)
    {
        for (int i = 0; i < n; i++) { _tick++; _autoSteer.SendPgnsForControlTick(); }
    }

    private List<int> TicksOf(byte pgn) => _sent.Where(s => s.Pgn[3] == pgn).Select(s => s.Tick).ToList();

    // A second of driving with nothing changing: 10 of each, as AgOpenGPS, not 100.
    [Test]
    public void Unchanged_they_go_ten_times_a_second()
    {
        Ticks(100);

        Assert.Multiple(() =>
        {
            Assert.That(TicksOf(PgnBuilder.PGN_MACHINE), Has.Count.EqualTo(10), "PGN 239");
            Assert.That(TicksOf(PgnBuilder.PGN_SECTIONS_64), Has.Count.EqualTo(10), "PGN 229");
            Assert.That(TicksOf(PgnBuilder.PGN_MACHINE), Is.EqualTo(Enumerable.Range(0, 10).Select(i => 1 + 10 * i)),
                "every 10 ticks: a module's watchdog hears it at AgOpenGPS's rate");
        });
    }

    // #311: a section decided between two fixes reaches the valves on the tick it was decided.
    [Test]
    public void A_section_change_goes_out_on_its_own_tick()
    {
        Ticks(3); // sent on tick 1; the next would be on tick 11
        _sent.Clear();

        _autoSteer.SetSectionBits(0x8005);
        Ticks(1); // tick 4

        var machine = _sent.Single(s => s.Pgn[3] == PgnBuilder.PGN_MACHINE);
        var sections = _sent.Single(s => s.Pgn[3] == PgnBuilder.PGN_SECTIONS_64);
        Assert.Multiple(() =>
        {
            Assert.That(machine.Tick, Is.EqualTo(4));
            Assert.That(machine.Pgn[11] | (machine.Pgn[12] << 8), Is.EqualTo(0x8005), "239's sections");
            Assert.That(sections.Tick, Is.EqualTo(4));
            Assert.That(sections.Pgn[5] | (sections.Pgn[6] << 8), Is.EqualTo(0x8005), "229's sections");
        });

        // And every change after it, tick by tick; then the keepalive counts from the last one.
        _sent.Clear();
        _autoSteer.SetSectionBits(0x8004);
        Ticks(1); // tick 5
        _autoSteer.SetSectionBits(0x0004);
        Ticks(1); // tick 6
        Ticks(10); // ticks 7 to 16
        Assert.That(TicksOf(PgnBuilder.PGN_MACHINE), Is.EqualTo(new[] { 5, 6, 16 }));
        Assert.That(TicksOf(PgnBuilder.PGN_SECTIONS_64), Is.EqualTo(new[] { 5, 6, 16 }));
    }

    // The other things PGN 239 carries (the lift, the U-turn) go at once too.
    [Test]
    public void A_lift_change_goes_out_on_its_own_tick()
    {
        Ticks(3);
        _sent.Clear();

        _autoSteer.SetMachineState(sectionBits: 0, isInUTurn: false, hydLiftState: 2);
        Ticks(1);

        Assert.That(TicksOf(PgnBuilder.PGN_MACHINE), Is.EqualTo(new[] { 4 }));
        Assert.That(_sent.Single(s => s.Pgn[3] == PgnBuilder.PGN_MACHINE).Pgn[7], Is.EqualTo(2));
    }

    // PGN 254 is not changed here: the steer module answers each one (PGN 253).
    [Test]
    public void PGN_254_still_goes_every_tick()
    {
        Ticks(100);

        Assert.That(TicksOf(PgnBuilder.PGN_AUTOSTEER), Has.Count.EqualTo(100));
    }
}
