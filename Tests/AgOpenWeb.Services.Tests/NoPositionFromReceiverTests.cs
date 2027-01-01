// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A receiver that sees no satellites goes on sending its sentence, with no position in it and fix quality 0. It was
/// taken as a fix at 0, 0, the field's origin: with AutoSteer on the tractor was steered as if it stood there, and
/// neither "GPS data lost" nor the 1 s guidance check came, as both were fed. No position is no fix (#1313).
/// </summary>
[TestFixture, NonParallelizable] // ConfigurationStore.Instance
public class NoPositionFromReceiverTests
{
    private const double Lat = 38.5, Lon = -8.9;
    private readonly LocalPlane _plane = new(new Wgs84(Lat, Lon), new SharedFieldProperties());
    private GpsService _gps = null!;
    private AutoSteerService _steer = null!;
    private GpsPipelineService _pipeline = null!;
    private readonly List<GpsCycleResult> _cycles = new();
    private (byte Status, double AngleDeg) _asked; // the last PGN 254

    [SetUp]
    public void SetUp()
    {
        var config = new ConfigurationStore();
        ConfigurationStore.SetInstance(config);
        config.Vehicle.Wheelbase = 2.7;
        config.Vehicle.MaxSteerAngle = 35;
        _cycles.Clear();
        _gps = new GpsService();
        var tool = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.When(u => u.SendToModules(Arg.Any<byte[]>())).Do(c =>
        {
            if (c.Arg<byte[]>() is { } p && p[3] == 254) _asked = (p[7], (short)(p[8] | p[9] << 8) / 100.0);
        });
        _steer = new AutoSteerService(new TrackGuidanceService(), udp, _gps, config);
        _pipeline = new GpsPipelineService(_gps, tool, new TrackGuidanceService(),
            new SectionControlService(tool, coverage, config), coverage, _steer, new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(), new PipelineIntents(), new GpsHeadingFusionService(config),
            NullLogger<GpsPipelineService>.Instance, config, new PositionEstimator()) { SynchronousMode = true };
        _pipeline.CycleCompleted += _cycles.Add;
        _gps.Start();
        _steer.Start();
        _pipeline.Start();
        _pipeline.SetLocalPlane(_plane);
        _pipeline.SetHasActiveField(true);
        _pipeline.SetActiveTrack(new AgOpenWeb.Models.Track.Track { Name = "AB", Points = [new Vec3(100, -100, 0), new Vec3(100, 400, 0)], NoPassOffset = true }, 0, 0);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _steer.Stop();
        _gps.Stop();
    }

    // One epoch of a tractor going north at 8 km/h on the line, or with no satellites: what the AiO board sends then,
    // its speed from the wheels or the last one.
    private void Send(double? northing, int step, string noFix = "0,00,99.9", bool gga = false)
    {
        string place = ",,,";
        if (northing is { } n)
        {
            var at = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, 100));
            double lat = Math.Abs(at.Latitude), lon = Math.Abs(at.Longitude);
            place = string.Create(CultureInfo.InvariantCulture,
                $"{(int)lat:00}{(lat - (int)lat) * 60:00.0000000},N,{(int)lon:000}{(lon - (int)lon) * 60:00.0000000},W");
        }
        var t = TimeSpan.FromHours(10) + TimeSpan.FromSeconds(step * 0.1);
        string head = string.Create(CultureInfo.InvariantCulture,
            $"{(gga ? "GNGGA" : "PANDA")},{t:hhmmss}.{t.Milliseconds / 10:00},{place},{(northing is null ? noFix + "," : "4,14,0.6,100.0")}");
        string body = head + (gga ? ",M,50.0,M,1.0,0001" : northing is null ? ",,4.300,900,15,0,0.00" : ",1.0,4.300,900,15,0,0.00");
        byte sum = 0;
        foreach (char c in body) sum ^= (byte)c;
        _steer.ProcessGpsDatagram(Encoding.ASCII.GetBytes($"${body}*{sum:X2}\r\n"), GpsSource.ModulePort);
    }

    [TestCase("0,00,99.9", false)]
    [TestCase(",,", false, TestName = "A_sentence_with_no_position_and_no_quality_is_no_fix_either")]
    [TestCase("0,00,99.9", true, TestName = "A_receiver_s_own_GGA_with_no_position_is_no_fix_either")]
    public void A_sentence_with_no_position_never_places_the_tractor_or_steers_it(string noFix, bool gga)
    {
        for (int i = 0; i < 60; i++) Send(50 + i * 0.22, i, gga: gga);
        _steer.Engage();
        _pipeline.SetAutoSteerEngaged(true);
        for (int i = 60; i < 80; i++) Send(50 + i * 0.22, i, gga: gga);
        Assume.That(_cycles[^1].Easting, Is.EqualTo(100).Within(0.2));
        Assert.That(_gps.HasNoPosition, Is.False);
        if (gga) Send(null, 80, noFix, gga); // the last epoch goes out as the next one starts
        _steer.SendPgnsForControlTick();
        var asked = _asked;
        int cycles = _cycles.Count;
        var before = _cycles[^1];

        for (int i = 81; i < 95; i++) Send(null, i, noFix, gga);

        Assert.That(_cycles, Has.Count.EqualTo(cycles), "no cycle: the tractor is not at the field's origin, and nothing is steered from there");
        _steer.SendPgnsForControlTick();
        Assert.That(_asked, Is.EqualTo(asked), "up to a second on the last angle, as with a silent receiver");
        Assert.That(_steer.CheckGuidanceFreshness(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 11 / 10), Is.True, "then AutoSteer goes off");
        _steer.SendPgnsForControlTick();
        Assert.That(_asked.Status, Is.Zero);
        Assert.That(_gps.HasNoPosition, Is.True);
        if (!gga) Assert.That(_steer.LatestSnapshot?.Roll, Is.EqualTo(1.5).Within(1e-6), "the IMU's roll still comes (Zero Roll in a shed)");
        Assert.That(_gps.WhyNoFix("GPS data lost"), Is.EqualTo("the receiver has no position (it sees no satellites: look at its antenna)"));

        for (int i = 95; i < 98; i++) Send(50 + i * 0.22, i, gga: gga);
        Assert.That((_cycles[^1].Easting, _cycles[^1].Northing > before.Northing), Is.EqualTo((100.0, true)).Within(0.2), "the satellites are back");
        Assert.That(_gps.WhyNoFix("GPS data lost"), Is.EqualTo("GPS data lost"));
    }

    /// <summary>What AutoSteer is not switched on with (#1353): no position yet, none for over a second, none with the
    /// sentences still coming.</summary>
    [Test]
    public void The_position_is_stale_before_the_first_one_and_a_second_after_the_last()
    {
        var clock = new TestClock();
        Clock.Set(clock);
        try
        {
            Assert.That(_gps.IsPositionStale, Is.True, "none yet");
            Send(50, 0);
            Assert.That(_gps.IsPositionStale, Is.False);
            clock.Advance(TimeSpan.FromSeconds(0.9));
            Send(null, 1);
            Assert.That(_gps.IsPositionStale, Is.False, "0.9 s ago");
            clock.Advance(TimeSpan.FromSeconds(0.2));
            Send(null, 2);
            Assert.That(_gps.IsPositionStale, Is.True, "1.1 s ago, the sentences with no position still coming");
            _gps.MarkGpsReceived();
            Assert.That(_gps.IsPositionStale, Is.True, "a cycle applied late brings no new position");
            Send(50, 3);
            Assert.That(_gps.IsPositionStale, Is.False);
        }
        finally { Clock.Reset(); }
    }
}
