// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using System.Text.RegularExpressions;
using AgOpenWeb.RemoteWiring;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>#1397: closing the desktop app waited 5 s for a save that was allowed 15, then quit.</summary>
[TestFixture]
public class ExitSaveTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30), Short = TimeSpan.FromMilliseconds(50);

    [Test]
    public async Task TheAppWaitsForASaveThatTakesLongerThanTheRestMay()
    {
        var save = new ExitSave();
        bool saved = false;
        var release = new TaskCompletionSource();
        var stop = Task.Run(async () => { await release.Task; saved = true; save.Done(); });
        var closing = Task.Run(() => save.WaitToClose(stop, Long, Short));

        await Task.Delay(300);
        Assert.That(closing.IsCompleted, Is.False, "still saving: the app stays");
        release.SetResult();

        await closing.WaitAsync(Long);
        Assert.That(saved, Is.True);
    }

    [Test]
    public void OnceSaved_AStuckWebServerDoesNotHoldTheApp()
    {
        var save = new ExitSave();
        save.Done();

        Assert.That(save.WaitToClose(new TaskCompletionSource().Task, Long, Short), Is.False);
    }

    [Test]
    public void ASaveThatNeverEnds_DoesNotHoldTheAppForEver() =>
        Assert.That(new ExitSave().WaitToClose(new TaskCompletionSource().Task, Short, Short), Is.False);

    [Test]
    public void AStopThatFailedBeforeItSaved_DoesNotHoldTheApp() =>
        Assert.That(new ExitSave().WaitToClose(Task.CompletedTask, Long, Short), Is.True);

    [Test]
    public void TheWholeSaveHasRoomForItsParts_AndSystemdWaitsForAllOfIt()
    {
        Assert.That(ExitSave.SaveLimit, Is.GreaterThan(ExitSave.FieldLimit + ExitSave.SettingsLimit));

        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        var unit = File.ReadAllText(Path.Combine(dir.FullName, "deploy", "linux", "agopenweb.service"));
        int seconds = int.Parse(Regex.Match(unit, @"^TimeoutStopSec=(\d+)", RegexOptions.Multiline).Groups[1].Value);
        Assert.That(TimeSpan.FromSeconds(seconds), Is.GreaterThan(ExitSave.SaveLimit + ExitSave.RestLimit));
    }
}
