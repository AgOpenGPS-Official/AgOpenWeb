// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Cycle Lines forward and back (#336), as AgOpenGPS btnCycleLines / btnCycleLinesBk:
/// hidden tracks are skipped, the ends wrap, auto track goes off, and a track change
/// stops AutoSteer and auto U-turn.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class CycleTracksTests
{
    private static Track Line(string name, double e, bool visible = true) => new()
    {
        Name = name, Type = TrackType.ABLine, IsVisible = visible,
        Points = new() { new Vec3(e, 0, 0), new Vec3(e, 100, 0) },
    };

    [TearDown]
    public void TearDown() => ConfigurationStore.SetInstance(new ConfigurationStore());

    private static MainViewModel WithTracks(params Track[] tracks)
    {
        var vm = new MainViewModelBuilder().Build();
        foreach (var t in tracks) vm.SavedTracks.Add(t);
        return vm;
    }

    [Test]
    public void Forward_SkipsHiddenAndWraps()
    {
        var vm = WithTracks(Line("A", 0), Line("B", 20, visible: false), Line("C", 40));
        vm.ActivateTrackAt(0);

        vm.CycleABLinesCommand!.Execute(null);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("C"));

        vm.CycleABLinesCommand!.Execute(null);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("A"));
    }

    [Test]
    public void Back_SkipsHiddenAndWraps()
    {
        var vm = WithTracks(Line("A", 0), Line("B", 20, visible: false), Line("C", 40));
        vm.ActivateTrackAt(0);

        vm.CycleABLinesBackCommand!.Execute(null);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("C"));

        vm.CycleABLinesBackCommand!.Execute(null);
        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("A"));
    }

    [Test]
    public void Cycle_TurnsAutoTrackOff()
    {
        var vm = WithTracks(Line("A", 0), Line("B", 20));
        vm.ActivateTrackAt(0);
        vm.IsAutoTrackEnabled = true;

        vm.CycleABLinesBackCommand!.Execute(null);

        Assert.That(vm.IsAutoTrackEnabled, Is.False);
    }

    [Test]
    public void TrackChange_StopsAutoSteerAndUTurn()
    {
        var vm = WithTracks(Line("A", 0), Line("B", 20));
        vm.ActivateTrackAt(0);
        vm.IsAutoSteerEngaged = true;
        vm.IsYouTurnEnabled = true;

        vm.CycleABLinesCommand!.Execute(null);

        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("B"));
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(vm.IsYouTurnEnabled, Is.False);
    }

    /// <summary>
    /// The next line opens with its own pass and nudge (its NudgeDistance), not the last line's.
    /// The pipeline keeps the pair of the last SetActiveTrack until its next cycle; the mirror
    /// (State.Guidance) still holds the last line's pair until that cycle's snapshot, so a second
    /// push after the SelectedTrack setter's sent the next line out on the last one's pass and
    /// nudge (a tester's line opened 66 cm off, 5 Dec 2026).
    /// </summary>
    [Test]
    public void Cycle_OpensTheNextLineWithItsOwnPassAndNudge()
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        store.NumSections = 1;
        store.Tool.SetSectionWidth(0, 300); // 3 m passes
        store.Tool.Overlap = 0;
        var builder = new MainViewModelBuilder();
        var vm = builder.Build();
        var a = Line("A", 0);
        a.NudgeDistance = 10 * 3 + 0.5;  // pass 10, nudged 0.5 m
        var b = Line("B", 20);
        b.NudgeDistance = -4 * 3 - 0.2;  // pass -4, nudged -0.2 m
        vm.SavedTracks.Add(a);
        vm.SavedTracks.Add(b);
        vm.ActivateTrackAt(0);
        // The cycle has taken line A and mirrored its pair.
        vm.State.Guidance.HowManyPathsAway = 10;
        vm.State.Guidance.NudgeOffset = 0.5;
        builder.GpsPipelineService.ClearReceivedCalls();

        vm.CycleABLinesCommand!.Execute(null);

        var last = builder.GpsPipelineService.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(IGpsPipelineService.SetActiveTrack))
            .GetArguments();
        Assert.Multiple(() =>
        {
            Assert.That(last[0], Is.SameAs(b));
            Assert.That(last[1], Is.EqualTo(-4), "line B's own pass");
            Assert.That((double)last[2]!, Is.EqualTo(-0.2).Within(1e-9), "line B's own nudge");
        });
    }

    [Test]
    public void OnlyOneVisibleTrack_NothingChanges()
    {
        var vm = WithTracks(Line("A", 0), Line("B", 20, visible: false));
        vm.ActivateTrackAt(0);
        vm.IsAutoSteerEngaged = true;

        vm.CycleABLinesCommand!.Execute(null);

        Assert.That(vm.SelectedTrack?.Name, Is.EqualTo("A"));
        Assert.That(vm.IsAutoSteerEngaged, Is.True, "no track change, so steering carries on");
    }
}
