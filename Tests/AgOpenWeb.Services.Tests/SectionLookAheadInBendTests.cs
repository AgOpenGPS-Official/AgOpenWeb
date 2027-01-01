// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using SectionFieldContext = AgOpenWeb.Models.Sections.SectionFieldContext;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>In a bend the sections look ahead round it, whatever the rate of the control loop (#1331).</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionLookAheadInBendTests
{
    private ConfigurationStore _config = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _config = ConfigurationStore.Instance;
        _config.NumSections = 1;
        _config.Tool.SetSectionWidth(0, 300);
        _config.Tool.LookAheadOnSetting = 0;
        _config.Tool.LookAheadOffSetting = 0;
    }

    [TearDown]
    public void TearDown() => ConfigurationStore.SetInstance(new ConfigurationStore());

    // The section driven round a circle of 10 m at 3 m/s with a headland line ahead, or ground already worked, the off
    // request 2 s before it: the valve takes that long to shut. The rate of the loop must not change where it looks.
    [Test]
    public void In_a_bend_the_valve_is_told_the_look_ahead_time_before([Values("headland", "worked ground")] string what,
        [Values(10.0, 100.0)] double hz, [Values(-1, 1)] int side) =>
        Assert.That(TimeTold(what, hz, side), Is.EqualTo(Look).Within(0.25), "seconds before its last end crosses the line");

    // The ends of a 9 m boom: one goes 13 m round where the middle goes 10, the other 7.
    [Test]
    public void Each_section_looks_ahead_by_its_own_way_round_the_bend([Values("headland", "worked ground")] string what,
        [Values(0, 1, 2)] int section, [Values(-1, 1)] int side) =>
        Assert.That(TimeTold(what, 100, side, section: section), Is.EqualTo(Look).Within(0.25));

    // Each section that starts to paint put the turn to 0 for all of them, and it takes a while to be found again.
    [Test]
    public void Other_sections_that_come_on_in_the_bend_do_not_straighten_the_look_ahead([Values(-1, 1)] int side)
    {
        double told = TimeTold("headland", 100, side, (sections, t) =>
        {
            for (int i = 1; i <= 8; i++) sections.SetSectionState(i, t > 1.2 + 0.15 * i ? SectionButtonState.On : SectionButtonState.Off);
        });
        Assert.That(told, Is.EqualTo(Look).Within(0.25));
    }

    // The implement swung back behind the tractor, or a heading turned round: one tick of it is no turn.
    [Test]
    public void A_heading_put_right_in_one_tick_is_no_turn([Values(-170, -20, 20, 170)] double stepDeg)
    {
        var (sections, _) = Sections(100, 1);
        sections.SetAllAuto();
        sections.MasterState = SectionMasterState.Auto;
        double told = double.NaN;
        // Straight east to the line at 6 m, from 9 m before it; the heading right from 2.3 s before it on.
        for (double e = -3; e < 6 && double.IsNaN(told); e += Speed / 100)
        {
            double h = Math.PI / 2 + (e < -0.9 ? stepDeg * Math.PI / 180 : 0);
            sections.Update(new Vec3(e, 0, h), h, h, Speed);
            if (e > -0.9 && sections.SectionStates[0].SectionOffRequest) told = (6 - e) / Speed;
        }
        Assert.That(told, Is.EqualTo(Look).Within(0.1));
    }

    private const double R = 10, Speed = 3, Look = 2;

    private (SectionControlService Sections, CoverageMapService Coverage) Sections(double hz, int side, bool headland = true)
    {
        _config.Tool.IsHeadlandSectionControl = headland;
        _config.Tool.LookAheadOffSetting = Look;
        var coverage = new CoverageMapService(_config);
        coverage.SetFieldBounds(-60, 60, -60, 60);
        var sections = new SectionControlService(Substitute.For<IToolPositionService>(), coverage, _config) { TickHz = hz };
        var fence = new BoundaryPolygon { Points = [new(-60, -60, 0), new(60, -60, 0), new(60, 60, 0), new(-60, 60, 0)] };
        fence.UpdateBounds();
        // The crop: all to the near side of a line across the circle, 6 m to the side the tractor turns to.
        List<Vec3> crop = side > 0 ? [new(-50, -50, 0), new(6, -50, 0), new(6, 50, 0), new(-50, 50, 0)]
            : [new(-6, -50, 0), new(50, -50, 0), new(50, 50, 0), new(-6, 50, 0)];
        sections.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, headland ? crop : null, true, headland));
        return (sections, coverage);
    }

    /// <summary>How long before its last end is over the line a section is asked off, seconds. With no section given the
    /// tool is put so that its first one is on the circle, else the tool's middle is.</summary>
    private double TimeTold(string what, double hz, int side, Action<SectionControlService, double>? also = null, int? section = null)
    {
        if (section != null)
        {
            _config.NumSections = 3;
            for (int i = 1; i < 3; i++) _config.Tool.SetSectionWidth(i, 300);
        }
        if (also != null)
        {
            _config.NumSections = 9;
            for (int i = 1; i < 9; i++) _config.Tool.SetSectionWidth(i, 10);
        }
        var (sections, coverage) = Sections(hz, side, what == "headland");
        if (what != "headland")
        {
            coverage.StartMapping(5, new Vec2(side * 6, -40), new Vec2(side * 40, -40));
            coverage.AddCoveragePoint(5, new Vec2(side * 6, 40), new Vec2(side * 40, 40));
            coverage.StopMapping(5);
        }
        sections.SetAllAuto();
        sections.MasterState = SectionMasterState.Auto;
        int looked = section ?? 0;
        var (l, r) = sections.GetSectionWorldPosition(looked, default, 0);
        double middle = (l.Easting + r.Easting) / 2, tool = section == null ? -middle : 0;

        double told = double.NaN, wholeIn = double.NaN;
        for (double t = 0; t < 12 && double.IsNaN(wholeIn); t += 1 / hz)
        {
            double h = Speed * t / R * side; // heading north at first, turning to the side
            double e = side * R * (1 - Math.Cos(Speed * t / R)), n = R * Math.Sin(Speed * t / R);
            also?.Invoke(sections, t);
            sections.Update(new Vec3(e + tool * Math.Cos(h), n - tool * Math.Sin(h), h), h, h, Speed);
            if (double.IsNaN(told) && sections.SectionStates[looked].SectionOffRequest) told = t;
            double at = e + (middle + tool) * Math.Cos(h);
            if (side * at - 1.5 * Math.Abs(Math.Cos(h)) > 6) wholeIn = t; // its last end over the line
        }
        Assert.That(wholeIn, Is.Not.NaN);
        return wholeIn - told;
    }
}
