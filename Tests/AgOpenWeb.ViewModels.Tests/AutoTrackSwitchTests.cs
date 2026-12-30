// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>#111: Auto Track follows AgOpenGPS — while AutoSteer is off and a track is
/// active it switches to the line the tractor is on; with none active it does nothing. How the line is
/// chosen is <c>AutoTrackPickerTests</c>'.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class AutoTrackSwitchTests
{
    private const double PassWidth = 6;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var store = ConfigurationStore.Instance;
        store.NumSections = 1;
        store.Tool.SetSectionWidth(0, PassWidth * 100);
        store.Tool.Overlap = 0;
    }

    // Two lines north 20 m apart, the first pass beside each half an implement from it.
    private static MainViewModel Vm()
    {
        var vm = new MainViewModelBuilder().Build();
        vm.IsAutoTrackEnabled = true;
        vm.SavedTracks.Add(Track.FromABLine("West", new Vec3(0, 0, 0), new Vec3(0, 100, 0)));
        vm.SavedTracks.Add(Track.FromABLine("East", new Vec3(20, 0, 0), new Vec3(20, 100, 0)));
        return vm;
    }

    // 5 m along East's first pass, a fix every 0.2 m.
    private static void DriveAlongEast(MainViewModel vm, double speed = 2)
    {
        for (double m = 0; m < 5; m += 0.2)
            vm.UpdateAutoTrackSelection(new Position { Easting = 20 + PassWidth / 2, Northing = 50 + m, Heading = 0, Speed = speed });
    }

    [Test]
    public void SwitchesToTheLineDrivenAlong_WhenOneIsActive()
    {
        var vm = Vm();
        vm.SelectedTrack = vm.SavedTracks[0];
        DriveAlongEast(vm);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("East"));
    }

    [Test]
    public void DoesNothing_WhenNoTrackIsActive()
    {
        var vm = Vm();
        DriveAlongEast(vm);
        Assert.That(vm.SelectedTrack, Is.Null, "turning a track off must stick");
    }

    [Test]
    public void DoesNothing_WhileEngaged()
    {
        var vm = Vm();
        vm.SelectedTrack = vm.SavedTracks[0];
        vm.IsAutoSteerEngaged = true;
        DriveAlongEast(vm);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("West"));
    }

    [Test]
    public void DoesNothing_InContour()
    {
        var vm = Vm();
        vm.SelectedTrack = vm.SavedTracks[0];
        vm.IsContourModeOn = true;
        DriveAlongEast(vm);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("West"));
    }

    // One fix is enough for the rule before AgOpenGPS's #1253, which took the nearest line at 1 Hz whatever the
    // tractor did: these two fail on it.
    [TestCase(0, TestName = "Standing beside another line Auto track keeps the line in use")]
    [TestCase(-2, TestName = "Backing up beside another line Auto track keeps the line in use")]
    public void Standing_or_backing_up_nothing_changes(double speed)
    {
        var vm = Vm();
        vm.SelectedTrack = vm.SavedTracks[0];
        DriveAlongEast(vm, speed);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("West"));
    }

    [Test]
    public void Backed_into_a_corner_the_side_turned_onto_is_kept()
    {
        // Two sides of a headland as curves, west (north along the fence) and north (east along it). Turned onto the
        // north one, on its first pass, and backed up to 1 m from the west fence: nearer the west side's line.
        var vm = new MainViewModelBuilder().Build();
        vm.IsAutoTrackEnabled = true;
        vm.SavedTracks.Add(Track.FromCurve("West", new() { new(0, 0, 0), new(0, 150, 0), new(0, 300, 0) }));
        vm.SavedTracks.Add(Track.FromCurve("North", new() { new(0, 300, 0), new(150, 300, 0), new(300, 300, 0) }));
        vm.SelectedTrack = vm.SavedTracks[1];
        vm.UpdateAutoTrackSelection(new Position { Easting = 1, Northing = 300 - PassWidth / 2, Heading = 90, Speed = -1 });
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("North"));
    }
}
