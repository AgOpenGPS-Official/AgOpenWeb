// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>GPS data lost: after 2 s without position sentences the host switches autosteer
/// and the sections off and raises the flag the client's warning follows; data coming back
/// clears the flag and nothing re-engages by itself.</summary>
[TestFixture]
public class GpsLostTests
{
    private static readonly DateTime T0 = new(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void ADroppedPacket_DoesNotRaiseTheFlag()
    {
        var vm = new MainViewModelBuilder().Build();

        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs - 100));
        vm.UpdateGpsLost(true, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs + 100)); // the gap is reset by data

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
    }

    [Test]
    public void TwoSecondsWithoutData_StopsAutosteerAndSections()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsAutoSteerEngaged = true;
        vm.IsSectionMasterOn = true;

        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs));

        Assert.Multiple(() =>
        {
            Assert.That(vm.State.Connections.IsGpsLost, Is.True);
            Assert.That(vm.IsAutoSteerEngaged, Is.False);
            Assert.That(vm.IsSectionMasterOn, Is.False);
        });
        b.AutoSteerService.Received(1).Disengage();
        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    [Test]
    public void DataBack_ClearsTheFlag_AndLeavesAutosteerOff()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsAutoSteerEngaged = true;
        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddSeconds(5));
        Assume.That(vm.State.Connections.IsGpsLost, Is.True);

        vm.UpdateGpsLost(true, T0.AddSeconds(6));

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        b.AutoSteerService.Received(1).Disengage(); // once, on the loss; nothing on the return
    }

    [Test]
    public void StillLost_DoesNotRepeatTheStop()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSectionMasterOn = true;

        for (int s = 0; s < 10; s++) vm.UpdateGpsLost(false, T0.AddSeconds(s));

        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    /// <summary>#1387: the replay sets the section master as it was recorded at every fix, so the first fix after the loss
    /// put the sections back in Auto with nobody asking.</summary>
    [Test]
    public void A_recorded_path_being_played_ends_with_it_and_the_sections_stay_off_when_data_is_back()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        var path = new List<RecPathPoint>();
        for (int i = 0; i < 12; i++) path.Add(new RecPathPoint(0, 5 * i, 0, 8, autoBtnState: true));
        vm.State.RecordedPath.RecordedPoints = path;
        vm.State.RecordedPath.IsDrivingRecordedPath = true;
        vm.State.RecordedPath.IsFollowingRecPath = true;
        vm.UpdateRecordedPathPlayback();
        Assume.That(vm.IsSectionMasterOn, Is.True, "as it was recorded");

        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs - 100));
        Assert.That(vm.State.RecordedPath.IsDrivingRecordedPath, Is.True, "a short gap ends nothing");
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs));
        vm.UpdateGpsLost(true, T0.AddSeconds(4));
        vm.UpdateRecordedPathPlayback();

        Assert.That(vm.IsSectionMasterOn, Is.False, "the sections came back on by themselves");
        Assert.That(vm.State.RecordedPath.IsDrivingRecordedPath, Is.False);
        Assert.That(vm.State.RecordedPath.RecordedPoints, Has.Count.EqualTo(12), "the path stays loaded, to be played again");
    }

    // #316: a section switched on by its own button or hotkey, with neither master on.
    [Test]
    public void ASectionOnByItsOwnButton_IsSwitchedOffToo()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        var states = new[] { new SectionControlState { Index = 0 }, new SectionControlState { Index = 1 } };
        states[1].ButtonState = SectionButtonState.On;
        states[1].IsOn = true;
        b.SectionControlService.SectionStates.Returns(states);
        Assume.That(vm.IsSectionMasterOn || vm.IsManualSectionMode, Is.False);

        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs));

        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    [Test]
    public void NothingOn_NothingToSwitchOff()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        b.SectionControlService.SectionStates.Returns(new[] { new SectionControlState { Index = 0 } });

        vm.UpdateGpsLost(false, T0);
        vm.UpdateGpsLost(false, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs));

        b.SectionControlService.DidNotReceive().SetAllSections(Arg.Any<SectionButtonState>());
    }

    /// <summary>A receiver that sees no satellites sends its sentence with no position: the tractor stays where it was, "no
    /// fix" shows at once, nothing is recorded there, and AutoSteer goes off with the true reason.</summary>
    [Test]
    public void AReceiverWithNoPosition_LeavesTheTractorWhereItWas_AndIsNamedAsTheReason()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        var v = vm.State.Vehicle;
        v.UpdateFromGps(new Position { Easting = 100, Northing = 50, Latitude = 38.5, Longitude = -8.9 }, 4, 20, 0.6, 1);
        vm.IsAutoSteerEngaged = true;
        b.BoundaryRecordingService.IsRecording.Returns(true);
        b.GpsService.WhyNoFix(Arg.Any<string>()).Returns("the receiver has no position");
        var told = new List<string>();
        vm.FailureReported += told.Add;

        b.GpsService.GpsDataUpdated += Raise.Event<EventHandler<GpsData>>(b.GpsService,
            new GpsData { FixQuality = 0, SatellitesInUse = 0, ImuRoll = 1.5, CurrentPosition = new Position { Latitude = 38.5 } });
        b.AutoSteerService.GuidanceLost += Raise.Event();

        Assert.That((v.Easting, v.Northing, v.FixQuality, v.SatelliteCount, v.Roll), Is.EqualTo((100.0, 50.0, 0, 0, 1.5)));
        b.BoundaryRecordingService.DidNotReceive().AddPoint(Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>());
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(told, Has.Some.EqualTo("AutoSteer off: the receiver has no position"));
    }

    /// <summary>Pressed with no position coming, AutoSteer went on: the module was told to steer until the check on fresh
    /// guidance took it off a second later (#1353).</summary>
    [Test]
    public void With_no_position_AutoSteer_does_not_go_on_and_says_why()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsAutoSteerAvailable = true;
        string? said = null;
        vm.FailureReported += m => said = m;
        b.GpsService.WhyNoFix(Arg.Any<string>()).Returns(c => c.Arg<string>());
        b.GpsService.IsPositionStale.Returns(true);

        vm.ToggleAutoSteerCommand!.Execute(null);

        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(said, Is.EqualTo("AutoSteer not available - no position from the receiver"));
        b.AutoSteerService.DidNotReceive().Engage();

        b.GpsService.IsPositionStale.Returns(false);
        vm.ToggleAutoSteerCommand.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.True);

        b.GpsService.IsPositionStale.Returns(true);
        vm.ToggleAutoSteerCommand.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.False, "off always, position or not");
    }
}
