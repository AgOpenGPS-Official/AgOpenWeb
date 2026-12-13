// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.ViewModels;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Smart WAS's Apply: the service hands the calibration over and starts again with no samples in one step, so Apply is
/// not offered again at once on the samples taken with the zero before (a tester pressed it four times in 17 s,
/// 7 Dec 2026), and the new zero is checked to be one PGN 252 can carry before anything is written.
/// </summary>
[TestFixture]
public class SmartWasApplyTests
{
    private ConfigurationStore _store = null!;
    private ISmartWasCalibrationService _smartWas = null!;
    private IConfigurationService _config = null!;
    private IUdpCommunicationService _udp = null!;
    private SmartWasViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore();
        _store.AutoSteer.CountsPerDegree = 138;
        _store.AutoSteer.WasOffset = 3;
        _store.ActiveVehicleProfileName = "Tractor";
        _store.ActiveToolProfileName = "Seed drill";

        _config = Substitute.For<IConfigurationService>();
        _config.Store.Returns(_store);
        _udp = Substitute.For<IUdpCommunicationService>();
        _smartWas = Substitute.For<ISmartWasCalibrationService>();
        var dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.CheckAccess().Returns(true);

        Offer(new SmartWasSnapshot
        {
            IsCollecting = true,
            SampleCount = 1200,
            Mean = -1.42,
            Median = -1.45,
            StdDev = 0.3,
            RecommendedOffset = 1.45,
            Confidence = 85,
            HasValidCalibration = true,
            CountsPerDegree = 138,
        });
        _vm = new SmartWasViewModel(_smartWas, _config, _udp, Substitute.For<IAutoSteerService>(), dispatcher);
    }

    // The service's snapshot, and what it hands over to apply.
    private void Offer(SmartWasSnapshot snap)
    {
        _smartWas.GetSnapshot().Returns(snap);
        _smartWas.TakeForApply(out Arg.Any<SmartWasSnapshot>()).Returns(x =>
        {
            x[0] = snap;
            return snap.HasValidCalibration;
        });
    }

    [Test]
    public void Apply_takes_the_calibration_writes_the_zero_sends_it_and_saves()
    {
        Assert.That(_vm.ApplyCommand.CanExecute(null), Is.True);
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3 + (int)Math.Round(1.45 * 138)));
        _smartWas.Received(1).TakeForApply(out Arg.Any<SmartWasSnapshot>());
        _udp.Received(1).SendToModules(Arg.Any<byte[]>());
        _config.Received(1).SaveProfiles("Tractor", "Seed drill");
    }

    // The offset is turned into counts by the set-up the samples were taken in, which the take checked, never by a
    // value read before the take.
    [Test]
    public void Apply_turns_the_offset_into_counts_by_the_set_up_handed_over()
    {
        Offer(new SmartWasSnapshot
        {
            IsCollecting = true, SampleCount = 600, Median = -1.45, RecommendedOffset = 1.45, Confidence = 80,
            HasValidCalibration = true, CountsPerDegree = 100,
        });
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3 + 145));
    }

    // Nothing handed over (none valid, or of another set-up): nothing is written, sent or saved.
    [Test]
    public void Apply_with_nothing_handed_over_changes_nothing()
    {
        _smartWas.TakeForApply(out Arg.Any<SmartWasSnapshot>()).Returns(false);
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3));
        _udp.DidNotReceive().SendToModules(Arg.Any<byte[]>());
        _config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
    }

    // Counts per degree in use that are no number or infinite (a profile file read in): nothing is taken, so the
    // calibration is still there once the scale is put right, and nothing is written, sent or saved (NaN or infinity
    // times the offset would go into the WAS zero).
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void Apply_with_a_scale_in_use_that_is_no_number_takes_nothing_and_changes_nothing(double cpd)
    {
        _store.AutoSteer.CountsPerDegree = cpd;
        _vm.ApplyCommand.Execute(null);

        _smartWas.DidNotReceive().TakeForApply(out Arg.Any<SmartWasSnapshot>());
        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3));
        _udp.DidNotReceive().SendToModules(Arg.Any<byte[]>());
        _config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
    }

    // The set-up handed over with a scale that is no number or infinite: the WAS zero is left as it was.
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void Apply_of_a_set_up_whose_scale_gives_no_usable_zero_changes_nothing(double cpd)
    {
        Offer(new SmartWasSnapshot
        {
            IsCollecting = true, SampleCount = 600, Median = -1.45, RecommendedOffset = 1.45, Confidence = 80,
            HasValidCalibration = true, CountsPerDegree = cpd,
        });
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3));
        _udp.DidNotReceive().SendToModules(Arg.Any<byte[]>());
        _config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
    }

    // The module measured the angles with the counts per degree PGN 252 carries, a whole number from 1 to 255, so the
    // correction is turned into counts by that one: a setting of 110.6 goes out as 111, one of 300 as 255.
    [TestCase(110.6, 111)]
    [TestCase(300.0, 255)]
    [TestCase(0.4, 1)]
    public void Apply_turns_the_offset_into_counts_by_the_scale_pgn_252_carries(double cpd, int sent)
    {
        _store.AutoSteer.CountsPerDegree = cpd;
        Offer(new SmartWasSnapshot
        {
            IsCollecting = true, SampleCount = 600, Median = -2.0, RecommendedOffset = 2.0, Confidence = 80,
            HasValidCalibration = true, CountsPerDegree = cpd,
        });
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(3 + 2 * sent));
    }

    // A set-up handed over whose scale takes the new zero past what PGN 252 carries (a signed 16-bit number), though
    // the one in use did not: a guard, as the take hands over only the set-up in use. The WAS zero is left as it was.
    [Test]
    public void Apply_of_a_set_up_whose_scale_takes_the_zero_past_what_pgn_252_carries_changes_nothing()
    {
        _store.AutoSteer.CountsPerDegree = 1;
        _store.AutoSteer.WasOffset = 32750;
        Offer(new SmartWasSnapshot
        {
            IsCollecting = true, SampleCount = 600, Median = -1.45, RecommendedOffset = 1.45, Confidence = 80,
            HasValidCalibration = true, CountsPerDegree = 255,
        });
        _vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(32750));
        _udp.DidNotReceive().SendToModules(Arg.Any<byte[]>());
        _config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
    }

    // A WAS zero so near the end of what PGN 252 carries that a valid correction could take it past: refused before
    // the calibration is taken, so it is still there once the zero is put right (taken, then refused, it would be lost
    // and have to be measured again).
    [TestCase(32700)]
    [TestCase(-32700)]
    public void Apply_with_a_zero_a_correction_could_take_past_what_pgn_252_carries_takes_nothing(int wasOffset)
    {
        _store.AutoSteer.WasOffset = wasOffset;
        _vm.ApplyCommand.Execute(null);

        _smartWas.DidNotReceive().TakeForApply(out Arg.Any<SmartWasSnapshot>());
        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(wasOffset));
        _udp.DidNotReceive().SendToModules(Arg.Any<byte[]>());
    }

    // On the real service: pressed twice, the calibration is applied once, and the screen is told at once.
    [Test]
    public void Apply_pressed_twice_applies_once()
    {
        var autoSteer = Substitute.For<IAutoSteerService>();
        autoSteer.IsEngaged.Returns(true);
        // A clock of its own, a tenth of a second a fix: on the machine's clock a pause of the test run over a second
        // between two fixes is a gap, and would leave readings out.
        var clock = new TestClock();
        var service = new SmartWasCalibrationService(autoSteer, _store, clock: clock);
        var dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.CheckAccess().Returns(true);
        var vm = new SmartWasViewModel(service, _config, _udp, autoSteer, dispatcher);

        service.Start();
        double north = 0;
        var rng = new Random(11);
        for (int i = 0; i < 900; i++)
        {
            north += 0.2;
            clock.AdvanceSeconds(0.1);
            service.AddPosition(0, north, true);
            if (north > 11)
                service.AddSample(-1.0 + 0.15 * (rng.NextDouble() - 0.5), 1.5, 0.05);
        }
        for (int i = 0; i < 60; i++) { north += 0.2; clock.AdvanceSeconds(0.1); service.AddPosition(0, north, true); }
        Assert.That(vm.HasValidCalibration, Is.True);

        vm.ApplyCommand.Execute(null);
        int once = _store.AutoSteer.WasOffset;
        Assert.That(once, Is.EqualTo(3 + (int)Math.Round(1.0 * 138)).Within(3));
        Assert.That(vm.HasValidCalibration, Is.False, "the screen is told at once");
        Assert.That(vm.SampleCount, Is.EqualTo(0));
        vm.ApplyCommand.Execute(null);

        Assert.That(_store.AutoSteer.WasOffset, Is.EqualTo(once));
        _udp.Received(1).SendToModules(Arg.Any<byte[]>());
    }

    // A snapshot published late, older than the one shown, is left: it would bring back Apply on the samples let go.
    [Test]
    public void An_older_snapshot_arriving_after_a_newer_one_is_left()
    {
        _smartWas.SnapshotChanged += Raise.Event<EventHandler<SmartWasSnapshot>>(_smartWas,
            new SmartWasSnapshot { Version = 10, SampleCount = 0, HasValidCalibration = false, IsCollecting = true });
        _smartWas.SnapshotChanged += Raise.Event<EventHandler<SmartWasSnapshot>>(_smartWas,
            new SmartWasSnapshot { Version = 9, SampleCount = 800, HasValidCalibration = true, IsCollecting = true });

        Assert.That(_vm.SampleCount, Is.EqualTo(0));
        Assert.That(_vm.HasValidCalibration, Is.False);

        _smartWas.SnapshotChanged += Raise.Event<EventHandler<SmartWasSnapshot>>(_smartWas,
            new SmartWasSnapshot { Version = 11, SampleCount = 5, IsCollecting = true });
        Assert.That(_vm.SampleCount, Is.EqualTo(5));
    }
}
