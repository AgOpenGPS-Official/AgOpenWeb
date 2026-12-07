// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The alert sounds are unlocked by the operator's first tap or key anywhere on the page. A browser
/// plays sound only after a gesture, so <c>Sounds</c> (<c>js/alerts.js</c>) waits for the first
/// <c>pointerdown</c> or <c>keydown</c> on the window. It listened in the bubble phase, and the
/// buttons an operator taps first stop <c>pointerdown</c> on its way up so the map does not pan
/// (the AutoSteer, section and U-turn buttons, <c>rnRoot</c> in <c>js/control.js</c>; the menus; the
/// host prompt): a first tap there never reached the window, and the alerts stayed silent until the
/// map itself was tapped or a key pressed.
/// </summary>
[TestFixture]
public class AlertSoundUnlockPageTests
{
    [Test]
    public void The_buttons_tapped_first_stop_pointerdown_before_it_reaches_the_window()
    {
        // Why the unlock can't wait for the event to bubble up: these never let it.
        Assert.Multiple(() =>
        {
            Assert.That(Js("control.js"), Does.Contain("rnRoot.addEventListener('pointerdown', e => e.stopPropagation());"),
                "the AutoSteer, section and U-turn buttons");
            Assert.That(Js("alerts.js"), Does.Contain("HP.root.addEventListener('pointerdown', e => e.stopPropagation());"),
                "the host prompt");
        });
    }

    [Test]
    public void The_sounds_are_unlocked_on_the_way_down_and_the_listeners_taken_off_as_added()
    {
        var sounds = Sounds();
        Assert.Multiple(() =>
        {
            Assert.That(sounds, Does.Contain("window.addEventListener('pointerdown', unlock, { capture: true, passive: true });"),
                "a first tap anywhere, even on a button that stops it");
            Assert.That(sounds, Does.Contain("window.addEventListener('keydown', unlock, true);"),
                "a first key anywhere");
            // A listener added with capture is taken off only by a remove with capture too.
            Assert.That(sounds, Does.Contain("window.removeEventListener('pointerdown', unlock, true);"));
            Assert.That(sounds, Does.Contain("window.removeEventListener('keydown', unlock, true);"));
            Assert.That(Regex.Matches(sounds, @"window\.(add|remove)EventListener\('(pointerdown|keydown)', unlock").Count,
                Is.EqualTo(4), "one add and one remove for each event");
        });
    }

    /// <summary>The <c>Sounds</c> module of <c>js/alerts.js</c>, up to the object it returns.</summary>
    private static string Sounds()
    {
        var js = Js("alerts.js");
        var m = Regex.Match(js, @"\nconst Sounds = \(\(\) => \{(.*?)\n  return \{", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, "Sounds is in js/alerts.js");
        return m.Groups[1].Value;
    }

    private static string Js(string file) => File.ReadAllText(Path.Combine(WwwRoot(), "js", file));

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
