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
/// A line left for another one keeps the pass and nudge it was driven on, as AgOpenGPS keeps the nudge on each track
/// (<c>CTrk.nudgeDistance</c>; <c>btnCycleLines_Click</c> only changes <c>trk.idx</c>). The nudge lives in the cycle's
/// mirror (<c>State.Guidance</c>) and reached the track only at a save (<c>SaveTracksToFile</c>), which Cycle Lines and a
/// line picked from the list do not make: a nudge made since the last save was lost when the line was left, and coming
/// back the line opened with the nudge of the last save.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class TrackLeftKeepsItsNudgeTests
{
    private static Track Line(string name, double e) => new()
    {
        Name = name, Type = TrackType.ABLine, IsVisible = true,
        Points = new() { new Vec3(e, 0, 0), new Vec3(e, 100, 0) },
    };

    [TearDown]
    public void TearDown() => ConfigurationStore.SetInstance(new ConfigurationStore());

    private static (MainViewModel Vm, MainViewModelBuilder Builder, Track A, Track B) TwoLines()
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        store.NumSections = 1;
        store.Tool.SetSectionWidth(0, 300); // 3 m passes
        store.Tool.Overlap = 0;
        var builder = new MainViewModelBuilder();
        var vm = builder.Build();
        var a = Line("A", 0);
        a.NudgeDistance = 10 * 3 + 0.5;  // saved on pass 10, nudged 0.5 m
        var b = Line("B", 20);
        b.NudgeDistance = -4 * 3 - 0.2;  // saved on pass -4, nudged -0.2 m
        vm.SavedTracks.Add(a);
        vm.SavedTracks.Add(b);
        vm.ActivateTrackAt(0);
        // The cycle has taken line A, and the operator has since nudged it 0.3 m more, on pass 12.
        Mirror(vm, a, 12, 0.8);
        return (vm, builder, a, b);
    }

    /// <summary>What the GPS cycle's snapshot leaves in <c>State.Guidance</c> once it has taken a track.</summary>
    private static void Mirror(MainViewModel vm, Track track, int pass, double nudge)
    {
        vm.State.Guidance.ActiveTrack = track;
        vm.State.Guidance.HowManyPathsAway = pass;
        vm.State.Guidance.NudgeOffset = nudge;
    }

    private static object?[] LastPush(MainViewModelBuilder builder) => builder.GpsPipelineService.ReceivedCalls()
        .Last(c => c.GetMethodInfo().Name == nameof(IGpsPipelineService.SetActiveTrack))
        .GetArguments();

    [Test]
    public void Cycle_Lines_away_and_back_keeps_the_nudge_made_on_the_line()
    {
        var (vm, builder, a, b) = TwoLines();

        vm.CycleABLinesCommand!.Execute(null);   // to B
        Mirror(vm, b, -4, -0.2);                 // the cycle takes B
        builder.GpsPipelineService.ClearReceivedCalls();
        vm.CycleABLinesCommand!.Execute(null);   // back to A

        var push = LastPush(builder);
        Assert.Multiple(() =>
        {
            Assert.That(((Track)push[0]!).Name, Is.EqualTo("A"));
            Assert.That(push[1], Is.EqualTo(12), "line A opens on the pass it was left on");
            Assert.That((double)push[2]!, Is.EqualTo(0.8).Within(1e-9), "line A opens with the nudge it was left with");
        });
    }

    [Test]
    public void A_line_picked_from_the_list_leaves_the_last_one_with_its_nudge()
    {
        var (vm, _, a, _) = TwoLines();

        vm.SelectTrackAt(1); // B, from the Tracks list

        Assert.Multiple(() =>
        {
            Assert.That(a.NudgeDistance, Is.EqualTo(12 * 3 + 0.8).Within(1e-9),
                "line A keeps where it was left, so the next save writes it to the field");
            Assert.That(TrackPassPosition.Read(a, 3).Nudge, Is.EqualTo(0.8).Within(1e-9));
        });
    }

    [Test]
    public void A_line_the_cycle_has_not_taken_yet_keeps_what_it_had()
    {
        var (vm, _, a, b) = TwoLines();

        vm.CycleABLinesCommand!.Execute(null);   // to B; the mirror still holds line A's pair
        vm.CycleABLinesCommand!.Execute(null);   // back to A before any cycle took B

        Assert.That(b.NudgeDistance, Is.EqualTo(-4 * 3 - 0.2).Within(1e-9),
            "line B was never driven: line A's pair in the mirror is not written onto it (#107)");
    }
}
