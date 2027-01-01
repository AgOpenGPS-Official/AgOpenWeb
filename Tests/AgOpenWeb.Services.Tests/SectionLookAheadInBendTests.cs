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

    // The section driven round a circle of 10 m at 3 m/s with a headland line ahead, the off request 2 s before it: the valve
    // takes that long to shut. The rate of the loop must not change where it looks.
    [Test]
    public void In_a_bend_the_valve_is_told_the_look_ahead_time_before_the_headland([Values(10.0, 100.0)] double hz, [Values(-1, 1)] int side)
    {
        const double R = 10, Speed = 3, Look = 2;
        _config.Tool.IsHeadlandSectionControl = true;
        _config.Tool.LookAheadOffSetting = Look;
        var coverage = new CoverageMapService(_config);
        coverage.SetFieldBounds(-60, 60, -60, 60);
        var sections = new SectionControlService(Substitute.For<IToolPositionService>(), coverage, _config) { TickHz = hz };
        var fence = new BoundaryPolygon { Points = [new(-60, -60, 0), new(60, -60, 0), new(60, 60, 0), new(-60, 60, 0)] };
        fence.UpdateBounds();
        // The crop: all to the near side of a line across the circle, 6 m to the side the tractor turns to.
        List<Vec3> crop = side > 0 ? [new(-50, -50, 0), new(6, -50, 0), new(6, 50, 0), new(-50, 50, 0)]
            : [new(-6, -50, 0), new(50, -50, 0), new(50, 50, 0), new(-6, 50, 0)];
        sections.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, crop, true, true));
        sections.SetAllAuto();
        sections.MasterState = SectionMasterState.Auto;

        double told = double.NaN, wholeIn = double.NaN;
        for (double t = 0; t < 12 && double.IsNaN(wholeIn); t += 1 / hz)
        {
            double h = Speed * t / R * side; // from the south point of the circle... heading north, turning to the side
            double e = side * R * (1 - Math.Cos(Speed * t / R)), n = R * Math.Sin(Speed * t / R);
            sections.Update(new Vec3(e, n, h), h, h, Speed);
            var s = sections.SectionStates[0];
            if (double.IsNaN(told) && s.SectionOffRequest) told = t;
            double near = e - side * 1.5 * Math.Abs(Math.Cos(h)); // its last end over the line
            if (near * side > 6) wholeIn = t;
        }

        Assert.That(wholeIn, Is.Not.NaN);
        Assert.That(wholeIn - told, Is.EqualTo(Look).Within(0.25), "seconds before its last end crosses the line");
    }
}
