// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The Vehicle &amp; Tool picker's lists show the profiles in use when it opens, and again when the
/// pair in use changes while it is open. Configure Vehicle… and Configure Tool… load the name picked
/// in the list (<c>profile.configureVehicle</c> / <c>profile.configureTool</c>, <c>ProfilePicker</c>),
/// and <c>fillHubList</c> kept whatever was picked last: a name picked on an earlier visit and not
/// loaded, or after New the profile in use before it. The operator then configured, and put in use,
/// another profile than the one the picker shows as Current.
/// </summary>
[TestFixture]
public class VehicleToolHubPageTests
{
    [Test]
    public void A_name_picked_is_kept_only_while_the_profile_in_use_is_the_one_shown()
    {
        var wizards = Js("wizards.js");
        Assert.Multiple(() =>
        {
            // Kept only when asked, and only while it is still in the list; otherwise the one in use.
            Assert.That(wizards, Does.Contain("sel.value = keepPick && entries.some(e => e.name === prev) ? prev : activeName;"));
            // Asked only by a profiles frame while the hub is open, and only for a column whose
            // profile in use is the one the list was filled with.
            Assert.That(wizards, Does.Contain("if (document.getElementById('vehtoolhub').classList.contains('open')) refreshHub(true); }"));
            Assert.That(wizards, Does.Contain("const keepVeh = keepPick === true && profiles.activeVehicle === hubShownVeh;"));
            Assert.That(wizards, Does.Contain("const keepTool = keepPick === true && profiles.activeTool === hubShownTool;"));
            Assert.That(wizards, Does.Contain("fillHubList(HUB.vehList, profiles.vehicles, profiles.activeVehicle, keepVeh);"));
            Assert.That(wizards, Does.Contain("fillHubList(HUB.toolList, profiles.tools, profiles.activeTool, keepTool);"));
        });
    }

    [Test]
    public void Every_way_the_picker_opens_starts_on_the_profiles_in_use()
    {
        // lnOpen calls onOpen() with no argument, so the lists start on the profiles in use.
        foreach (var file in new[] { "left-nav.js", "field-builder.js" })
            Assert.That(Js(file), Does.Contain("lnOpen('vehtoolhub', 'ln-vehicle', refreshHub)"), file);
        Assert.That(Js("left-nav.js"), Does.Contain("if (onOpen) onOpen();"));
        var all = string.Concat(Directory.GetFiles(Path.Combine(WwwRoot(), "js"), "*.js").Select(File.ReadAllText));
        Assert.That(Regex.Matches(all, @"lnOpen\('vehtoolhub'").Count, Is.EqualTo(2),
            "a new way to open the picker: check it starts on the profiles in use");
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
