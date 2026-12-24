// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Track;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// PGN 229's bytes 13 and 14 (Lspeed, Rspeed) carry the implement's left and right tips' speed in tenths of m/s, as
/// AgOpenGPS (<c>Sections.Designer.cs</c>: <c>tool.farLeftSpeed</c>, <c>farRightSpeed</c>), for a rate controller's turn
/// compensation. AgOpenWeb sent the tractor's speed in km/h × 10 in both: the same on both sides in a bend, and 3.6
/// times AgOpenGPS's figure (a tester's turn compensation, #1094). The rule itself:
/// <c>ToolTipSpeedsTests</c> (Models).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class ToolTipSpeedPgnTests
{
    private const double Kmh8 = 8 / 3.6;

    private IUdpCommunicationService _udp = null!;
    private AutoSteerService _autoSteer = null!;
    private readonly List<byte[]> _toModules = new();
    private readonly List<byte[]> _toLoopback = new();

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _udp = Substitute.For<IUdpCommunicationService>();
        var gps = new GpsService();
        gps.Start();
        _autoSteer = new AutoSteerService(new TrackGuidanceService(), _udp, gps, ConfigurationStore.Instance);
        _autoSteer.Start();
        _autoSteer.SetFieldOpen(true); // PGN 229 goes only with a field open (#1164)
        _toModules.Clear();
        _toLoopback.Clear();
        _udp.When(u => u.SendToModules(Arg.Any<byte[]>())).Do(c => _toModules.Add((byte[])c.Arg<byte[]>().Clone()));
        _udp.When(u => u.SendToLoopback(Arg.Any<byte[]>())).Do(c => _toLoopback.Add((byte[])c.Arg<byte[]>().Clone()));
    }

    [TearDown]
    public void TearDown()
    {
        _autoSteer.Stop();
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [Test]
    public void The_tips_speeds_go_in_pgn229_in_tenths_of_a_metre_a_second_to_the_modules_and_the_rate_controllers()
    {
        _autoSteer.SetToolTipSpeeds(3.556, 0.889);

        _autoSteer.SendPgnsForControlTick();
        _autoSteer.SendLoopbackPgns(hasActiveField: true);

        foreach (var (sent, where) in new[] { (_toModules, "to the modules"), (_toLoopback, "to AgIO's loopback port") })
        {
            var pgn229 = sent.Last(p => p[3] == 0xE5);
            Assert.That(pgn229[13], Is.EqualTo(35), $"the left tip {where}: 3.556 m/s");
            Assert.That(pgn229[14], Is.EqualTo(8), $"the right tip {where}: 0.889 m/s");
            Assert.That(pgn229[15], Is.EqualTo(Crc(pgn229)), $"the CRC {where}");
        }
    }

    [Test]
    public void A_speed_that_is_no_number_or_past_a_byte_is_held_to_the_byte()
    {
        _autoSteer.SetToolTipSpeeds(double.NaN, 40);

        _autoSteer.SendPgnsForControlTick();

        var pgn229 = _toModules.Last(p => p[3] == 0xE5);
        Assert.That(pgn229[13], Is.EqualTo(0));
        Assert.That(pgn229[14], Is.EqualTo(255));
    }

    /// <summary>
    /// The whole chain on the control tick: a 12 m implement (6 sections of 2 m) round a right-hand bend of 10 m at
    /// 8 km/h, the sections placed by the real section control.
    /// </summary>
    [Test]
    public void Round_a_right_hand_bend_the_control_tick_sends_the_outer_tip_faster_and_the_inner_one_slower()
    {
        var config = ConfigurationStore.Instance;
        config.NumSections = 6;
        for (int i = 0; i < 6; i++) config.Tool.SetSectionWidth(i, 200);
        var tool = Substitute.For<IToolPositionService>();
        var estimator = Substitute.For<IPositionEstimator>();
        var sections = new SectionControlService(tool, new CoverageMapService(config), config);
        var tick = new ControlTick(tool, sections, _autoSteer, estimator);
        const double radius = 10;
        Vec2 middle = default;
        double heading = 0;
        estimator.GetLatestSnapshot().Returns(new PoseSnapshot(new Vec2(0, radius), Math.PI / 2, Kmh8, 0, 0, 0));
        estimator.GetPose(Arg.Any<long>()).Returns(_ => new InterpolatedPose(middle, heading, Kmh8, 0));
        tool.ToolPosition.Returns(_ => new Vec3(middle.Easting, middle.Northing, heading));
        tool.ToolHeading.Returns(_ => heading);

        for (int i = 0; i <= 300; i++)
        {
            double t = i / 100.0;
            double bearing = Kmh8 / radius * t; // from the bend's middle, clockwise
            middle = new Vec2(radius * Math.Sin(bearing), radius * Math.Cos(bearing));
            heading = bearing + Math.PI / 2;
            tick.Run((long)(t * Clock.Current.Frequency));
        }

        var pgn229 = _toModules.Last(p => p[3] == 0xE5);
        Assert.That(pgn229[13], Is.EqualTo(35), "the left tip on 16 m: 3.56 m/s");
        Assert.That(pgn229[14], Is.EqualTo(8), "the right tip on 4 m: 0.89 m/s");
    }

    /// <summary>
    /// A section control with no sections (the settings hold at least one, so only one built otherwise) gives no tips:
    /// the speeds before it are not sent on.
    /// </summary>
    [Test]
    public void With_no_sections_the_speeds_before_are_not_sent_on()
    {
        var tool = Substitute.For<IToolPositionService>();
        var sections = Substitute.For<ISectionControlService>();
        var autoSteer = Substitute.For<IAutoSteerService>();
        var estimator = Substitute.For<IPositionEstimator>();
        Vec2 middle = default;
        estimator.GetLatestSnapshot().Returns(new PoseSnapshot(new Vec2(0, 0), 0, Kmh8, 0, 0, 0));
        estimator.GetPose(Arg.Any<long>()).Returns(_ => new InterpolatedPose(middle, 0, Kmh8, 0));
        tool.ToolPosition.Returns(_ => new Vec3(middle.Easting, middle.Northing, 0));
        var states = new List<SectionControlState> { new() { PositionLeft = -3, PositionRight = 3 } };
        sections.SectionStates.Returns(states);
        sections.NumSections.Returns(1);
        var tick = new ControlTick(tool, sections, autoSteer, estimator);

        for (int i = 0; i <= 100; i++)
        {
            middle = new Vec2(0, Kmh8 * i / 100.0);
            tick.Run((long)(i / 100.0 * Clock.Current.Frequency));
        }
        autoSteer.Received().SetToolTipSpeeds(Arg.Is<double>(v => v > 2), Arg.Is<double>(v => v > 2));

        autoSteer.ClearReceivedCalls();
        sections.NumSections.Returns(0);
        tick.Run((long)(1.01 * Clock.Current.Frequency));
        autoSteer.Received(1).SetToolTipSpeeds(0, 0);
    }

    /// <summary>
    /// A tick with no pose (no snapshot from the estimator) places no tips: the speeds measured before are not sent on.
    /// </summary>
    [Test]
    public void With_no_pose_the_speeds_before_are_not_sent_on()
    {
        var tool = Substitute.For<IToolPositionService>();
        var sections = Substitute.For<ISectionControlService>();
        var autoSteer = Substitute.For<IAutoSteerService>();
        var estimator = Substitute.For<IPositionEstimator>();
        Vec2 middle = default;
        estimator.GetLatestSnapshot().Returns(new PoseSnapshot(new Vec2(0, 0), 0, Kmh8, 0, 0, 0));
        estimator.GetPose(Arg.Any<long>()).Returns(_ => new InterpolatedPose(middle, 0, Kmh8, 0));
        tool.ToolPosition.Returns(_ => new Vec3(middle.Easting, middle.Northing, 0));
        sections.SectionStates.Returns(new List<SectionControlState> { new() { PositionLeft = -3, PositionRight = 3 } });
        sections.NumSections.Returns(1);
        var tick = new ControlTick(tool, sections, autoSteer, estimator);

        for (int i = 0; i <= 100; i++)
        {
            middle = new Vec2(0, Kmh8 * i / 100.0);
            tick.Run((long)(i / 100.0 * Clock.Current.Frequency));
        }
        autoSteer.Received().SetToolTipSpeeds(Arg.Is<double>(v => v > 2), Arg.Is<double>(v => v > 2));

        autoSteer.ClearReceivedCalls();
        estimator.GetLatestSnapshot().Returns((PoseSnapshot?)null);
        tick.Run((long)(1.01 * Clock.Current.Frequency));
        autoSteer.Received(1).SetToolTipSpeeds(0, 0);
    }

    private static byte Crc(byte[] p)
    {
        int crc = 0;
        for (int i = 2; i < p.Length - 1; i++) crc += p[i];
        return (byte)crc;
    }
}
