// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// An Auto section asked off, whose "should be off" reading is at its threshold, flickering from
/// one tick to the next (#1146). Each tick that read "not off" cancelled the request: the module
/// was told on again and the off phase started over, so the valve chattered and the section never
/// went off on the screen. Field job J3: a drill's outer section, half in the headland for 7 s
/// beside a headland line that runs nearly along the pass, its relay on and off every 0.3–0.6 s,
/// the screen holding it on for 5 s. An off request now ends only when the section should be on.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class SectionOffRequestHoldsTests
{
    private const double OffSeconds = 0.5, OnSeconds = 1.0, Hz = 100;
    private static readonly CoverageResult Uncovered = new(0, false, false, 0);
    private static readonly CoverageResult Covered = new(1.0, true, true, 0);

    private SectionControlService _service = null!;
    // What the coverage says this tick: the look-ahead points' readings.
    private CoverageResult _lookOn, _lookOff;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 400);
        config.Tool.Offset = 0;
        config.Tool.LookAheadOnSetting = OnSeconds;
        config.Tool.LookAheadOffSetting = OffSeconds;
        config.Tool.SlowSpeedCutoff = 0;
        config.Tool.IsSectionOffWhenOut = false;
        config.Tool.IsHeadlandSectionControl = false;

        var coverage = Substitute.For<ICoverageMapService>();
        coverage.GetSegmentCoverageMulti(default, default, default, default, default)
            .ReturnsForAnyArgs(_ => (Uncovered, _lookOn, _lookOff));
        _service = new SectionControlService(Substitute.For<IToolPositionService>(), coverage, config) { TickHz = Hz };

        var fence = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-1000.0, -1000.0), (1000.0, -1000.0), (1000.0, 1000.0), (-1000.0, 1000.0) })
            fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        _service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        _service.SetAllAuto();
        _service.MasterState = SectionMasterState.Auto;
    }

    private double _n;

    /// <summary>One control tick, north at 2.5 m/s; whether the module is told the section is on.</summary>
    private bool Tick()
    {
        _service.Update(new Vec3(0, _n, 0), 0, 0, 2.5);
        _n += 2.5 / Hz;
        return (_service.GetSectionBits() & 1) != 0;
    }

    private void SectionOn()
    {
        _lookOn = _lookOff = Uncovered;
        for (int i = 0; i < (OnSeconds + 0.5) * Hz; i++) Tick();
        Assume.That(_service.SectionStates[0].IsOn, Is.True, "the section is on");
    }

    [Test]
    public void Asked_off_at_its_threshold_the_module_is_not_told_on_again_and_the_section_goes_off()
    {
        SectionOn();
        // Ahead is worked (the look-on point covered), and the look-off reading flickers at its threshold.
        _lookOn = Covered;
        var told = new List<bool>();
        for (int i = 0; i < 2 * OffSeconds * Hz; i++)
        {
            _lookOff = i % 7 == 6 ? new CoverageResult(0.98, true, false, 0.01) : Covered;
            told.Add(Tick());
        }

        Assert.Multiple(() =>
        {
            Assert.That(told.SkipWhile(on => on).Count(on => on), Is.Zero, "once asked off, the module is not told on again");
            Assert.That(_service.SectionStates[0].IsOn, Is.False, "the section goes off after its look-ahead off time");
        });
    }

    [Test]
    public void An_off_request_ends_when_the_section_should_be_on_again()
    {
        SectionOn();
        _lookOn = _lookOff = Covered;
        for (int i = 0; i < OffSeconds * Hz / 2; i++) Tick();
        Assume.That(Tick(), Is.False, "asked off");

        // Unworked ground ahead again, before the off phase ended (a short worked patch): it stays on.
        _lookOn = _lookOff = Uncovered;
        Assert.That(Tick(), Is.True, "told on again at once");
        for (int i = 0; i < 2 * OffSeconds * Hz; i++) Tick();
        Assert.That(_service.SectionStates[0].IsOn, Is.True, "and it stays on");
    }
}
