// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The map draws the implement from the Scene's section spans, so the Scene is sent again when one changes. A section
/// in the middle of the implement keeps the sum of its two edges at any width: with the sum alone looked at, a tool of
/// one section kept its old width on the map until something else had the Scene sent.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionWidthOnMapTests
{
    [Test]
    public void The_Scene_is_sent_again_when_the_width_of_a_tool_changes([Values(1, 2, 3)] int sections)
    {
        var control = Substitute.For<ISectionControlService>();
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var projector = new SceneProjector(new ApplicationState(), control,
            Substitute.For<IToolPositionService>(), new ConfigurationStore(), Substitute.For<ICoverageMapService>(),
            Substitute.For<IJobService>(), Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(),
            Substitute.For<ISmartWasCalibrationService>(), Substitute.For<IUdpCommunicationService>(),
            Substitute.For<INtripProfileService>(), Substitute.For<IFieldService>(), settings,
            Substitute.For<IVehicleProfileService>(), Substitute.For<IPersistentStateService>());
        void Width(double metres)
        {
            double each = metres / sections;
            control.NumSections.Returns(sections);
            control.SectionStates.Returns(Enumerable.Range(0, sections).Select(i => new SectionControlState
            {
                PositionLeft = -metres / 2 + i * each,
                PositionRight = -metres / 2 + (i + 1) * each,
            }).ToList());
        }

        Width(1);
        long before = projector.SceneFingerprint();
        Assert.That(projector.SceneFingerprint(), Is.EqualTo(before), "nothing changed, nothing sent");

        Width(3);
        Assert.That(projector.SceneFingerprint(), Is.Not.EqualTo(before), "1 m to 3 m");
        var spans = projector.BuildScene(1).ToolSections!;
        Assert.That(spans[^1].Right - spans[0].Left, Is.EqualTo(3).Within(1e-9));
    }
}
