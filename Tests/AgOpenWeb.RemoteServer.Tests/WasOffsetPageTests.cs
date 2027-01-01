// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The WAS offset is kept in sensor counts and shown in degrees, as AgOpenGPS (its FormSteer: the count
/// over Counts Per Degree, two decimals). The page showed the bare count with no unit, and it was read as
/// degrees: "the WAS zero only steps by 1°" on a tractor with 204 counts a degree, where one step is
/// 0.005° (#1349, from #1346).
/// </summary>
[TestFixture]
public class WasOffsetPageTests
{
    [Test]
    public void The_steer_panel_shows_the_WAS_offset_in_degrees_and_keeps_the_slider_in_counts()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var box = Regex.Match(html, @"<span class=""as-valbox cfg-ro"" data-for=""autosteer\.wasOffset"" data-fmt=""(\w+)"">");
        var slider = Regex.Match(html, @"<input class=""cfg-slider"" data-key=""autosteer\.wasOffset"" data-fmt=""(\w+)"" type=""range"" min=""-4000"" max=""4000"" step=""1"">");
        Assert.Multiple(() =>
        {
            Assert.That(box.Success && box.Groups[1].Value == "wasdeg", Is.True, "the value box is in degrees");
            Assert.That(slider.Success && slider.Groups[1].Value == "wasdeg", Is.True,
                "the slider is still one count a step over the same range, its box in degrees");
        });
    }

    [Test]
    public void Degrees_are_the_count_over_counts_per_degree_to_two_decimals()
    {
        var js = CfgControlsJs();
        Assert.Multiple(() =>
        {
            Assert.That(Function(js, "fmtRo", "v, fmt"),
                Does.Contain("case 'wasdeg': return (n / wasCountsPerDegree()).toFixed(2) + '°';"));
            // No counts per degree (0 is not a setting a module has): the count itself, never a division by 0.
            Assert.That(js, Does.Contain(
                "function wasCountsPerDegree() { const c = Number(cfgGet('autosteer.countsPerDegree')); return c > 0 ? c : 1; }"));
        });
    }

    [Test]
    public void A_value_typed_in_the_box_is_degrees_and_goes_to_the_host_in_counts()
    {
        var js = CfgControlsJs();
        Assert.Multiple(() =>
        {
            Assert.That(Function(js, "sliderTyped", "s"),
                Does.Contain("if (s.dataset.fmt === 'wasdeg') return (Number(s.value) / wasCountsPerDegree()).toFixed(2);"),
                "the box opens with the degrees it showed");
            Assert.That(Function(js, "sliderFromTyped", "s, v"),
                Does.Contain("if (s.dataset.fmt === 'wasdeg') return v * wasCountsPerDegree();"),
                "what is typed is turned into counts");
            var wire = Function(js, "wireSliderNudge", "s, ro");
            Assert.That(wire, Does.Contain("input.value = sliderTyped(s);"));
            Assert.That(wire, Does.Contain("set(sliderFromTyped(s, v)); cfgSend(s.dataset.key, s.value);"),
                "snapped to a whole count, and the count is what is sent");
        });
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
        Assert.That(dir, Is.Not.Null, "the repository root");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
