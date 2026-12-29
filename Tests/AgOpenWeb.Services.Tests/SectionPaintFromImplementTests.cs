// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// With an ISOBUS implement, the map is painted from the sections the implement reports, as
/// AgOpenGPS does (#1102; its OpenGL.Designer, "Check ISOBUS for actual section states"). The
/// implement can switch sections itself (its own terminal, its manual mode, a section it shuts):
/// painted from AgOpenWeb's own states, ground that got nothing was painted (and skipped on the
/// next pass), and ground that got product was not (and sprayed again).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionPaintFromImplementTests
{
    private ICoverageMapService _coverage = null!;
    private SectionControlService _sections = null!;
    private IIsobusTaskControllerService _taskController = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 2;
        config.Tool.SetSectionWidth(0, 300);
        config.Tool.SetSectionWidth(1, 300);
        config.Tool.LookAheadOnSetting = 0;
        config.Tool.LookAheadOffSetting = 0;
        _coverage = Substitute.For<ICoverageMapService>();
        _sections = new SectionControlService(Substitute.For<IToolPositionService>(), _coverage, config);
        _taskController = Substitute.For<IIsobusTaskControllerService>();
        _sections.SetTaskController(_taskController);
    }

    private void Implement(int count, ulong on) =>
        _taskController.Status.Returns(new IsobusStatus(true, false, count, 1, on));

    private int _n;
    private void Drive(int ticks)
    {
        for (int i = 0; i < ticks; i++)
            _sections.Update(new Vec3(0, _n++ * 0.3, 0), 0, 0, 3.0);
    }

    // The points painted for each section since the last call.
    private (int First, int Second) Painted()
    {
        var calls = _coverage.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ICoverageMapService.AddCoveragePoint))
            .Select(c => (int)c.GetArguments()[0]!).ToList();
        _coverage.ClearReceivedCalls();
        return (calls.Count(z => z == 0), calls.Count(z => z == 1));
    }

    [Test]
    public void A_section_the_implement_has_off_is_not_painted()
    {
        _sections.SetAllSections(SectionButtonState.On);
        Implement(2, 0b01); // section 2 switched off on the implement's own terminal
        Drive(30);

        var (first, second) = Painted();
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.GreaterThan(20), "section 1 is on on the implement");
            Assert.That(second, Is.Zero, "section 2 put nothing on the ground");
            Assert.That(_sections.SectionStates[1].IsOn, Is.True, "AgOpenWeb's own section keeps its state");
            Assert.That(_sections.GetSectionBits() & 0b10, Is.Not.Zero, "and its bit, as AgOpenGPS");
        });
    }

    [Test]
    public void A_section_the_implement_has_on_is_painted_though_it_is_off_here()
    {
        _sections.SetAllSections(SectionButtonState.Off);
        Implement(2, 0b01); // the implement's manual mode: section 1 on
        Drive(30);

        var (first, second) = Painted();
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.GreaterThan(20), "section 1 put product on the ground");
            Assert.That(second, Is.Zero);
        });

        Implement(2, 0b00); // and off again on the implement: the strip ends
        Drive(30);
        _coverage.Received().StopMapping(0);
        Assert.That(Painted().First, Is.LessThan(5), "nothing painted after the implement's section went off");
    }

    [Test]
    public void A_section_past_the_implement_s_count_is_not_painted()
    {
        _sections.SetAllSections(SectionButtonState.On);
        Implement(1, 0b11); // one section on the implement; a stray bit for a second
        Drive(30);

        var (first, second) = Painted();
        Assert.That(first, Is.GreaterThan(20));
        Assert.That(second, Is.Zero);
    }

    // A task controller with no implement (the AOW HAT runs one), or none heard: AgOpenWeb's own
    // sections paint, as before.
    [TestCase(true, 0, TestName = "A task controller with no implement")]
    [TestCase(false, 2, TestName = "No task controller heard")]
    public void Without_an_implement_s_sections_its_own_sections_paint(bool alive, int count)
    {
        _taskController.Status.Returns(alive ? new IsobusStatus(true, false, count, 0, 0) : default);
        _sections.SetAllSections(SectionButtonState.On);
        Drive(30);

        var (first, second) = Painted();
        Assert.That(first, Is.GreaterThan(20));
        Assert.That(second, Is.GreaterThan(20));
    }
}
