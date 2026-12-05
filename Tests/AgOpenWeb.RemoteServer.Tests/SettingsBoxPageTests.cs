// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A settings box shows what the host kept after the operator sends it with Enter. The host refuses a
/// value no machine has (<c>VehicleToolLimits</c>: 288 typed in Vehicle › Wheelbase for 2.88 m), says
/// why in a toast and sends the settings again so the box shows what is kept (<c>config.set</c> in
/// <c>RemoteServerWiring</c>, <c>ResendConfig</c>). Enter leaves the focus in the box, and
/// <c>populateCfgControls</c> skipped the box with the focus, so 288 stayed in it, after it lost the
/// focus too (the Config frame is sent only when a value changes), while the app kept 2.88.
/// </summary>
[TestFixture]
public class SettingsBoxPageTests
{
    [Test]
    public void A_box_is_marked_sent_when_its_value_goes_to_the_host_until_it_is_typed_in_again()
    {
        var wire = Function(CfgControlsJs(), "wireCfgControls", "panel");
        var box = Regex.Match(wire, @"for \(const inp of panel\.querySelectorAll\('\.cfg-num'\)\) \{(.*?)\n  \}", RegexOptions.Singleline);
        Assert.That(box.Success, Is.True, "the number boxes' handlers in wireCfgControls");
        Assert.Multiple(() =>
        {
            Assert.That(box.Groups[1].Value, Does.Contain("inp.addEventListener('input', () => { delete inp.dataset.sent; });"),
                "a key typed in the box takes the mark off");
            Assert.That(box.Groups[1].Value, Does.Contain("{ inp.dataset.sent = '1'; cfgSend(inp.dataset.key, v); }"),
                "the mark is set with the value sent");
        });
    }

    [Test]
    public void The_settings_the_host_sends_back_are_written_into_a_box_sent_with_Enter()
    {
        var populate = Function(CfgControlsJs(), "populateCfgControls", "panel, force");
        var numbers = Regex.Match(populate, @"for \(const inp of panel\.querySelectorAll\('\.cfg-num'\)\) \{(.*?)\n  \}", RegexOptions.Singleline);
        Assert.That(numbers.Success, Is.True, "the number boxes in populateCfgControls");
        // Still left alone while it is being typed in; written when nothing was typed since it was sent.
        Assert.That(numbers.Groups[1].Value,
            Does.Contain("if (!force && document.activeElement === inp && !inp.dataset.sent) continue;"));
    }

    private static string CfgControlsJs() => File.ReadAllText(Path.Combine(WwwRoot(), "js", "cfg-controls.js"));

    /// <summary>The body of a top-level <c>function name(args) {</c> ... <c>}</c>.</summary>
    private static string Function(string js, string name, string args)
    {
        var m = Regex.Match(js, @"\nfunction " + name + @"\(" + Regex.Escape(args) + @"\) \{(.*?)\n\}", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, name + " is in js/cfg-controls.js");
        return m.Groups[1].Value;
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
