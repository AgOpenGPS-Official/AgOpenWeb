// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// #1373: a pass driven square at the far side of a field: the section works to the fence and from it, whichever way the
/// field lies. In a field that did not lie north to south it shut up to half its width before the fence, and opened
/// as late.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionsAtASlantingFenceTests
{
    private const double Speed = 2.0, TickHz = 100.0;

    [Test]
    public void Works_from_fence_to_fence_whichever_way_the_field_lies(
        [Values(0, 30, 45, 60, 90, 120, 210, 315)] double turnedDeg, [Values] bool offWhenOut)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 600);
        config.Tool.IsSectionOffWhenOut = offWhenOut;
        config.Tool.LookAheadOnSetting = config.Tool.LookAheadOffSetting = 0;

        double h = turnedDeg * Math.PI / 180, c = Math.Cos(h), s = Math.Sin(h);
        (double E, double N) At(double across, double along) => (across * c + along * s, -across * s + along * c);
        var fence = new BoundaryPolygon();
        foreach (var (a, b) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 200.0), (0.0, 200.0) })
            fence.Points.Add(new BoundaryPoint(At(a, b).E, At(a, b).N, 0));
        fence.UpdateBounds();

        var service = new SectionControlService(Substitute.For<IToolPositionService>(),
            Substitute.For<ICoverageMapService>(), config) { TickHz = TickHz };
        service.SetFieldContext(new AgOpenWeb.Models.Sections.SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        service.SetAllAuto();
        service.MasterState = SectionMasterState.Auto;

        double on = double.NaN, off = double.NaN;
        bool was = false;
        for (double along = -10; along < 210; along += Speed / TickHz)
        {
            var (e, n) = At(100, along);
            service.Update(new Vec3(e, n, h), h, h, Speed);
            bool open = (service.GetSectionBits64() & 1) != 0;
            if (open && !was) on = along;
            if (!open && was) off = along;
            was = open;
        }

        Assert.Multiple(() =>
        {
            Assert.That(on, Is.EqualTo(0).Within(0.2), "opens at the near side");
            Assert.That(off, Is.EqualTo(200).Within(0.35), "shuts at the far side");
        });
    }
}
