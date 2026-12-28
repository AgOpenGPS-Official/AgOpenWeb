// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The settings file is written off the caller's thread (#1245). The page's setting commands save on the
/// host loop, and on an SD card the write and its fsync can take a second while the card erases: the loop
/// did nothing else meanwhile, the AutoSteer off button included. Here the scratch file is a named pipe,
/// so the write lasts until the test reads it.
/// </summary>
[TestFixture]
public class SettingsSaveOffThreadTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "aow-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    [Test]
    public async Task Save_returns_while_the_file_is_still_being_written()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("named pipes in the file system (mkfifo) are Unix only");
        string scratch = Path.Combine(_dir, "appsettings.json.tmp");
        using (var made = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { scratch } })!) made.WaitForExit();

        var settings = new SettingsService(_dir);
        settings.Settings.FieldsDirectory = "/fields/written-off-the-loop";
        var save = Task.Run(settings.Save);
        bool returned = save.Wait(TimeSpan.FromSeconds(2));

        // The write ends here, whatever the result above. Read by cat: a FileStream of this process takes the
        // file's lock, and the save holds it once it has the pipe open, so the read failed whenever the save
        // opened the pipe first (a Linux runner, now and then).
        using (var cat = Process.Start(new ProcessStartInfo("cat") { ArgumentList = { scratch }, RedirectStandardOutput = true })!)
        {
            await cat.StandardOutput.ReadToEndAsync();
            await cat.WaitForExitAsync();
        }
        // (What reaches the pipe differs: on Linux the scratch file's lock or fsync fails on a pipe once it is
        // open. A_load_after_a_save_reads_what_was_saved checks the content.)

        Assert.Multiple(() =>
        {
            Assert.That(returned, Is.True, "Save waited for the settings file to be written");
            Assert.That(((AgOpenWeb.Services.Interfaces.ISettingsService)settings).FlushWrites(TimeSpan.FromSeconds(5)), Is.True,
                "and the write it handed off ends");
        });
    }

    [Test]
    public void A_load_after_a_save_reads_what_was_saved()
    {
        var settings = new SettingsService(_dir);
        Directory.CreateDirectory(Path.Combine(_dir, "Fields"));
        settings.Settings.FieldsDirectory = Path.Combine(_dir, "Fields");
        settings.Settings.LastUsedVehicleProfile = "Fendt 312";
        Assert.That(settings.Save(), Is.True);

        var again = new SettingsService(_dir);
        Assert.That(((AgOpenWeb.Services.Interfaces.ISettingsService)settings).FlushWrites(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(again.Load(), Is.True);
        Assert.That(again.Settings.LastUsedVehicleProfile, Is.EqualTo("Fendt 312"));

        settings.Settings.LastUsedVehicleProfile = "Case Puma";
        settings.Save();
        settings.Load(); // waits for its own save
        Assert.That(settings.Settings.LastUsedVehicleProfile, Is.EqualTo("Case Puma"));
    }
}
