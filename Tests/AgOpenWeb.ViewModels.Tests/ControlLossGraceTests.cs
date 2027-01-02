// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The screen in control lost by accident: the work (AutoSteer, the sections) goes on for a grace, the tests (Free
/// Drive, the steer wizard) end at once (#1221). On a CM4 unit overnight, lost packets on the cable to the screen
/// stalled its link for 2.6 s; the page gave the link up and was back in control a second later, but AutoSteer had
/// gone off in the middle of the pass and stayed off, and the tractor drove on off the field.
/// </summary>
public class ControlLossGraceTests
{
    private const string Disconnected = "browser control ended: client disconnected";
    private const string Deadman = "browser control ended: presence lost (deadman)";
    private const string Released = "browser control ended: released";

    private MainViewModelBuilder _b = null!;
    private MainViewModel _vm = null!;
    private ControlLossGrace _grace = null!;
    private readonly List<string> _log = new();

    [SetUp]
    public void SetUp()
    {
        _log.Clear();
        _b = new MainViewModelBuilder();
        _b.SectionControlService.SectionStates.Returns(new List<SectionControlState>());
        _vm = _b.Build();
        _vm.IsAutoSteerAvailable = true;
        _grace = ControlLossGrace.For(_vm, _b.SectionControlService, _log.Add);
    }

    private void AutoSteerOn()
    {
        _vm.ToggleAutoSteerCommand!.Execute(null);
        Assume.That(_vm.IsAutoSteerEngaged, Is.True);
    }

    [Test]
    public void A_screen_back_within_the_grace_finds_AutoSteer_still_on_and_is_told()
    {
        AutoSteerOn();

        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);
        _grace.Check(2600);
        string? notice = _grace.Taken(2600);
        _grace.Check(20_000);

        Assert.Multiple(() =>
        {
            Assert.That(_vm.IsAutoSteerEngaged, Is.True, "a 2.6 s gap took AutoSteer off mid-pass");
            Assert.That(notice, Is.EqualTo("No screen was in control for 2.6 s: AutoSteer went on working"));
            Assert.That(_vm.TakeControlLostNotice(), Is.Null, "nothing was turned off");
            Assert.That(_grace.Pending, Is.False);
            Assert.That(_log, Has.Some.Contains("AutoSteer left on for 10.0 s"));
        });
    }

    [TestCase(Disconnected)]
    [TestCase(Deadman)]
    public void With_no_screen_back_the_work_ends_when_the_grace_runs_out(string reason)
    {
        AutoSteerOn();

        _grace.Ended(reason, involuntary: true, nowMs: 0);
        _grace.Check(ControlLossGrace.GraceMs - 1);
        Assert.That(_vm.IsAutoSteerEngaged, Is.True, "within the grace");

        _grace.Check(ControlLossGrace.GraceMs);
        Assert.Multiple(() =>
        {
            Assert.That(_vm.IsAutoSteerEngaged, Is.False);
            Assert.That(_grace.Pending, Is.False);
            Assert.That(_grace.Taken(ControlLossGrace.GraceMs + 500), Is.Null, "the grace is over: the usual notice");
            Assert.That(_vm.TakeControlLostNotice(), Does.StartWith("AutoSteer turned off at"));
        });
    }

    [Test]
    public void Released_on_purpose_everything_ends_at_once()
    {
        AutoSteerOn();

        _grace.Ended(Released, involuntary: false, nowMs: 0);

        Assert.Multiple(() =>
        {
            Assert.That(_vm.IsAutoSteerEngaged, Is.False);
            Assert.That(_grace.Pending, Is.False);
        });
    }

    [Test]
    public void The_sections_go_on_through_the_grace_too()
    {
        var states = new List<SectionControlState>
        {
            new() { Index = 0, ButtonState = SectionButtonState.Auto },
            new() { Index = 1, ButtonState = SectionButtonState.Off },
        };
        _b.SectionControlService.SectionStates.Returns(states);

        _grace.Ended(Deadman, involuntary: true, nowMs: 0);
        _b.SectionControlService.DidNotReceive().SetSectionState(Arg.Any<int>(), Arg.Any<SectionButtonState>());
        Assert.That(_grace.Taken(3000), Is.EqualTo("No screen was in control for 3.0 s: the sections went on working"));

        _grace.Ended(Deadman, involuntary: true, nowMs: 5000);
        _grace.Check(5000 + ControlLossGrace.GraceMs);
        _b.SectionControlService.Received().SetSectionState(0, SectionButtonState.Off);
    }

    [Test]
    public void Free_Drive_ends_at_once_on_an_accidental_loss()
    {
        // The screen is Free Drive's only stop: it steers to its angle at a made-up speed.
        _b.AutoSteerService.IsInFreeDriveMode.Returns(true);
        var states = new List<SectionControlState> { new() { Index = 0, ButtonState = SectionButtonState.On } };
        _b.SectionControlService.SectionStates.Returns(states);

        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);

        Assert.Multiple(() =>
        {
            _b.AutoSteerService.Received().DisableFreeDrive();
            _b.SectionControlService.DidNotReceive().SetSectionState(Arg.Any<int>(), Arg.Any<SectionButtonState>());
            Assert.That(_grace.Pending, Is.True, "the section waits for the grace");
            Assert.That(_vm.TakeControlLostNotice(), Does.StartWith("Free Drive turned off at"));
        });
    }

    [Test]
    public void The_steer_wizard_closes_at_once_on_an_accidental_loss()
    {
        var b = new MainViewModelBuilder { ConfigurationService = Config() };
        b.SectionControlService.SectionStates.Returns(new List<SectionControlState>());
        var vm = b.Build();
        vm.StartRemoteSteerWizard();
        var grace = ControlLossGrace.For(vm, b.SectionControlService, _ => { });

        grace.Ended(Deadman, involuntary: true, nowMs: 0);

        Assert.That(vm.IsSteerWizardOpen, Is.False);
    }

    [Test]
    public void A_U_turn_being_driven_when_the_grace_runs_out_lands_first()
    {
        AutoSteerOn();
        _vm.State.YouTurn.IsExecuting = true;

        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);
        _grace.Check(ControlLossGrace.GraceMs + 8000);
        Assert.That(_vm.IsAutoSteerEngaged, Is.True, "AutoSteer off in the middle of the turn");

        _vm.State.YouTurn.IsExecuting = false; // landed on its pass
        _grace.Check(ControlLossGrace.GraceMs + 8250);
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
    }

    [Test]
    public void A_turn_that_does_not_land_does_not_keep_AutoSteer_on_for_ever()
    {
        AutoSteerOn();
        _vm.State.YouTurn.IsExecuting = true;

        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);
        _grace.Check(ControlLossGrace.GraceMs + ControlLossGrace.TurnWaitMs - 1);
        Assert.That(_vm.IsAutoSteerEngaged, Is.True);
        _grace.Check(ControlLossGrace.GraceMs + ControlLossGrace.TurnWaitMs);
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
    }

    [Test]
    public void A_recorded_path_played_with_AutoSteer_and_the_sections_off_goes_on_through_the_grace_too()
    {
        _vm.State.RecordedPath.IsDrivingRecordedPath = true;

        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);
        _grace.Check(ControlLossGrace.GraceMs - 1);
        Assert.That(_vm.State.RecordedPath.IsDrivingRecordedPath, Is.True, "within the grace");

        _grace.Check(ControlLossGrace.GraceMs);
        Assert.That(_vm.State.RecordedPath.IsDrivingRecordedPath, Is.False);
        Assert.That(_vm.TakeControlLostNotice(), Does.Contain("the recorded path"));
    }

    [Test]
    public void With_nothing_on_there_is_no_grace()
    {
        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);

        Assert.Multiple(() =>
        {
            Assert.That(_grace.Pending, Is.False);
            Assert.That(_grace.Taken(1000), Is.Null);
            Assert.That(_log, Is.Empty);
        });
    }

    [Test]
    public void Work_stopped_from_the_tractor_during_the_grace_is_not_said_to_have_gone_on()
    {
        AutoSteerOn();
        _grace.Ended(Disconnected, involuntary: true, nowMs: 0);

        _vm.ToggleAutoSteerCommand!.Execute("steer switch off"); // the operator, on the tractor

        Assert.Multiple(() =>
        {
            Assert.That(_grace.Taken(4000), Is.Null);
            Assert.That(_grace.Pending, Is.False);
        });
    }

    private static IConfigurationService Config()
    {
        var c = Substitute.For<IConfigurationService>();
        c.Store.Returns(AgOpenWeb.Models.Configuration.ConfigurationStore.Instance);
        return c;
    }
}
