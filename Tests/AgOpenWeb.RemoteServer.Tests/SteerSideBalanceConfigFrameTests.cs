// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The left / right balance (PGN 251 bytes 10 and 11) reaches the AutoSteer page's Gain tab in the
/// Config frame: its last 8 bytes, two little-endian i32 that transport.js reads as
/// <c>sideBalance</c> and <c>sideMinExtra</c>. A change of either is a new Config frame.
/// </summary>
[TestFixture]
public class SteerSideBalanceConfigFrameTests
{
    private static (SceneProjector Projector, ConfigurationStore Store) Make()
    {
        var store = new ConfigurationStore();
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var persist = Substitute.For<IPersistentStateService>();
        persist.State.Returns(new PersistentAppState());
        var projector = new SceneProjector(new ApplicationState(), Substitute.For<ISectionControlService>(),
            Substitute.For<IToolPositionService>(), store, Substitute.For<ICoverageMapService>(),
            Substitute.For<IJobService>(), Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(),
            Substitute.For<ISmartWasCalibrationService>(), Substitute.For<IUdpCommunicationService>(),
            Substitute.For<INtripProfileService>(), Substitute.For<IFieldService>(), settings,
            Substitute.For<IVehicleProfileService>(), persist);
        return (projector, store);
    }

    [TestCase(0, 0)]
    [TestCase(-12, 7)]
    [TestCase(50, -50)]
    public void The_two_values_are_the_frame_s_last_eight_bytes(int balance, int extra)
    {
        var (projector, store) = Make();
        store.AutoSteer.SideBalance = balance;
        store.AutoSteer.SideMinExtra = extra;

        var frame = WireCodec.EncodeConfig(projector.BuildConfig());

        Assert.That((System.BitConverter.ToInt32(frame, frame.Length - 8), System.BitConverter.ToInt32(frame, frame.Length - 4)),
            Is.EqualTo((balance, extra)));
    }

    [Test]
    public void A_change_of_either_is_a_new_config_frame()
    {
        var (projector, store) = Make();
        long before = projector.ConfigFingerprint();

        store.AutoSteer.SideBalance = 10;
        long withBalance = projector.ConfigFingerprint();
        store.AutoSteer.SideMinExtra = -4;
        long withBoth = projector.ConfigFingerprint();

        Assert.Multiple(() =>
        {
            Assert.That(withBalance, Is.Not.EqualTo(before), "the balance");
            Assert.That(withBoth, Is.Not.EqualTo(withBalance), "the extra Minimum To Move");
        });
    }
}
