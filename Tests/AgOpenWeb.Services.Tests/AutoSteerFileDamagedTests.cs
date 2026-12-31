// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Profile;
using AgOpenWeb.Services.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The AutoSteer settings (gains, PWM limits, the WAS zero and counts) were written over in place: a power cut while
/// they were saved left half a file, which was read as none with nothing said, so the tractor steered with the
/// defaults, or with the last vehicle's settings when the profile was changed (#1314).
/// </summary>
[TestFixture]
public class AutoSteerFileDamagedTests
{
    private string _root = null!;
    private string _vehicles = null!;
    private ConfigurationStore _store = null!;
    private ConfigurationService _config = null!;

    private string FileOf(string vehicle) => Path.Combine(_vehicles, vehicle + ".AutoSteer.json");

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "AgOpenWeb-AutoSteerDamaged-" + Guid.NewGuid().ToString("N"));
        _vehicles = Path.Combine(_root, "Vehicles");
        var tools = Path.Combine(_root, "Tools");
        Directory.CreateDirectory(_vehicles);
        Directory.CreateDirectory(tools);
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        _store = new ConfigurationStore();
        _config = new ConfigurationService(new TestVehicleProfileService(_vehicles), new TestToolProfileService(tools), settings, _store);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void Save(string vehicle, int gain, int wasOffset)
    {
        _store.ActiveVehicleProfileName = vehicle;
        _store.AutoSteer.ProportionalGain = gain;
        _store.AutoSteer.WasOffset = wasOffset;
        _config.SaveProfiles(vehicle, "Tool");
    }

    private void CutShort(string vehicle)
    {
        var text = File.ReadAllText(FileOf(vehicle));
        File.WriteAllText(FileOf(vehicle), text[..(text.Length / 2)]);
    }

    private (int Gain, int WasOffset) InUse => (_store.AutoSteer.ProportionalGain, _store.AutoSteer.WasOffset);

    [Test]
    public void A_file_cut_short_by_a_power_cut_is_read_from_its_last_good_copy_and_told()
    {
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        CutShort("Puma");
        _store.AutoSteer.ResetToDefaults();   // the next start

        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);

        Assert.That(InUse, Is.EqualTo((14, 120)));
        Assert.That(_config.LastRecovery!.Damaged.Select(f => (f.Label, f.Outcome)),
            Is.EqualTo(new[] { ("AutoSteer settings of the vehicle 'Puma'", LoadOutcome.RecoveredFromBackup) }));

        // a whole file again, so the next start is not told of it a second time
        _store.AutoSteer.ResetToDefaults();
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That(InUse, Is.EqualTo((14, 120)));
        Assert.That(_config.LastRecovery, Is.Null);
    }

    [Test]
    public void A_damaged_file_with_no_copy_is_told_and_never_leaves_the_last_vehicles_settings()
    {
        Save("Maxxum", 14, 120);
        Save("Puma", 40, 900);
        CutShort("Maxxum");
        var defaults = new ConfigurationStore().AutoSteer;

        Assert.That(_config.LoadProfiles("Maxxum", "Tool"), Is.True);

        Assert.That(InUse, Is.EqualTo((defaults.ProportionalGain, defaults.WasOffset)));
        Assert.That(_config.LastRecovery!.Damaged.Select(f => f.Outcome), Is.EqualTo(new[] { LoadOutcome.CorruptNoBackup }));
    }

    [Test]
    public void A_display_setting_saved_over_a_damaged_file_keeps_the_steering_of_its_last_good_copy()
    {
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        CutShort("Puma");
        _store.AutoSteer.ProportionalGain = 99;   // changed on the page, not sent

        _store.AutoSteer.LineWidth = 5;
        _config.SaveAutoSteerDisplaySettings();

        _store.AutoSteer.ResetToDefaults();
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That(InUse, Is.EqualTo((14, 120)));
        Assert.That(_store.AutoSteer.LineWidth, Is.EqualTo(5));
        CutShort("Puma"); // the damaged file did not take the place of the last good copy
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That(InUse, Is.EqualTo((14, 120)));
    }

    [Test]
    public void A_display_setting_with_the_file_damaged_and_no_copy_saves_no_steering_not_sent()
    {
        Save("Puma", 14, 120);
        CutShort("Puma");
        string damaged = File.ReadAllText(FileOf("Puma"));
        _store.AutoSteer.ProportionalGain = 99;   // changed on the page, not sent

        _store.AutoSteer.LineWidth = 5;
        _config.SaveAutoSteerDisplaySettings();

        Assert.That(File.ReadAllText(FileOf("Puma")), Is.EqualTo(damaged));
    }

    [Test]
    public void A_renamed_vehicle_takes_the_last_good_copy_with_it()
    {
        Save("Tractor", 14, 120);
        Save("Tractor", 15, 121);

        Assert.That(_config.RenameVehicleProfile("Tractor", "Puma"), Is.True);

        Assert.That(File.Exists(FileOf("Tractor") + AtomicJsonFile.BackupSuffix), Is.False,
            "a new vehicle of the old name would be read from it");
        CutShort("Puma");
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That(InUse, Is.EqualTo((14, 120)));
    }

    /// <summary>A cloud drive or an antivirus holds a file for a moment: it was taken for a damaged one.</summary>
    [Test]
    public void A_file_held_for_a_moment_is_read_not_its_older_copy()
    {
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        _store.AutoSteer.ResetToDefaults();
        var held = new FileStream(FileOf("Puma"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var letGo = new Thread(() => { Thread.Sleep(60); held.Dispose(); }) { IsBackground = true };
        letGo.Start();

        var loaded = _config.LoadProfiles("Puma", "Tool");

        letGo.Join();
        Assert.That(loaded, Is.True);
        Assert.That(InUse, Is.EqualTo((15, 121)));
        Assert.That(_config.LastRecovery, Is.Null);
    }

    /// <summary>The next start of the app, another program holding the vehicle's file all along.</summary>
    private void StartWithHeld(string file)
    {
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
    }

    [Test]
    public void A_file_held_longer_is_neither_set_aside_nor_written_over_and_is_read_when_let_go()
    {
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        StartWithHeld(FileOf("Puma"));
        Assert.That(InUse, Is.EqualTo((14, 120)), "its older copy meanwhile");
        Assert.That(_config.LastRecovery!.Damaged.Select(f => f.Held), Is.EqualTo(new[] { true }));

        _config.SaveProfiles("Puma", "Tool");   // the picker saves the pair in use before it loads one
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);

        Assert.That(InUse, Is.EqualTo((15, 121)));
        Assert.That(Directory.GetFiles(_vehicles, "*.corrupt.*"), Is.Empty);
    }

    [Test]
    public void New_from_defaults_leaves_a_file_that_was_only_held()
    {
        _store.Vehicle.Wheelbase = 2.88;
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        StartWithHeld(FileOf("Puma"));
        _config.ResetDamagedToDefaults(_config.LastRecovery!);

        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That((InUse, _store.Vehicle.Wheelbase), Is.EqualTo(((15, 121), 2.88)));
    }

    [Test]
    public void New_from_defaults_with_only_the_AutoSteer_file_damaged_leaves_the_vehicle_and_the_tool()
    {
        _store.Vehicle.Wheelbase = 2.88;
        _store.Tool.Offset = 0.4;
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        CutShort("Puma");
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);

        _config.ResetDamagedToDefaults(_config.LastRecovery!);

        var defaults = new ConfigurationStore().AutoSteer;
        Assert.That(_config.LoadProfiles("Puma", "Tool"), Is.True);
        Assert.That(InUse, Is.EqualTo((defaults.ProportionalGain, defaults.WasOffset)));
        Assert.That((_store.Vehicle.Wheelbase, _store.Tool.Offset), Is.EqualTo((2.88, 0.4)));
    }

    [Test]
    public void A_deleted_vehicles_settings_are_not_the_last_good_copy_of_a_new_one_with_its_name()
    {
        Save("Puma", 14, 120);
        Save("Puma", 15, 121);
        Save("Maxxum", 40, 900);

        Assert.That(_config.DeleteVehicleProfile("Puma"), Is.True);

        Assert.That(Directory.GetFiles(_vehicles, "Puma.AutoSteer*"), Is.Empty);
    }

    [Test]
    public void Settings_the_disk_refuses_are_not_taken_for_saved()
    {
        Directory.CreateDirectory(Path.Combine(FileOf("Puma"), "in the way"));

        Assert.That(() => _config.SaveProfiles("Puma", "Tool"), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
    }

    private sealed class TestVehicleProfileService(string dir) : VehicleProfileService(NullLogger<VehicleProfileService>.Instance, dir);

    private sealed class TestToolProfileService(string dir) : ToolProfileService(NullLogger<ToolProfileService>.Instance, dir);
}
