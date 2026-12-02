// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The steer settings sliders reach as far as AgOpenGPS's (FormSteer.Designer.cs). A value an
/// operator ran with in AgOpenGPS must be one they can set here (#600: Min PWM 80 was cut to 50).
/// </summary>
[TestFixture]
public class SteerSliderRangesTests
{
    // AgOpenGPS FormSteer: hsbarMinPWM 0..200, hsbarProportionalGain 1..200. Min PWM is set per
    // side on the Gain tab (AutoSteerConfig.SetSideMinPwm); each side reaches AgOpenGPS's maximum.
    [TestCase("autosteer.minPwmRight", 200)]
    [TestCase("autosteer.minPwmLeft", 200)]
    [TestCase("autosteer.proportionalGain", 200)]
    public void Slider_ReachesAgOpenGpsMaximum(string key, int agOpenGpsMax)
    {
        var (_, max) = SliderRange(key);
        Assert.That(max, Is.GreaterThanOrEqualTo(agOpenGpsMax), $"{key}: AgOpenGPS goes to {agOpenGpsMax}");
    }

    // The side that needs more goes 50 past the lower one's 200 (AutoSteerConfig.SideMinPwmRange): the
    // slider's top in the page, the host's limit and the model's agree (the page narrows the slider to
    // the other side's range as it fills it, cfgSideRange).
    [TestCase("autosteer.minPwmRight")]
    [TestCase("autosteer.minPwmLeft")]
    public void A_side_s_slider_reaches_the_most_a_side_can_be(string key)
    {
        int most = AgOpenWeb.Models.Configuration.AutoSteerConfig.MaxLowerSideMinPwm + AgOpenWeb.Models.Configuration.AutoSteerConfig.SideLimit;
        Assert.That(SliderRange(key).Max, Is.EqualTo(most));
        Assert.That(AgOpenWeb.Models.Configuration.AutoSteerConfig.SideMinPwmRange(AgOpenWeb.Models.Configuration.AutoSteerConfig.MaxLowerSideMinPwm).Max, Is.EqualTo(most));
        Assert.That(AgOpenWeb.Models.Configuration.VehicleToolLimits.Check(key, most.ToString(System.Globalization.CultureInfo.InvariantCulture), new AgOpenWeb.Models.Configuration.ConfigurationStore()), Is.Null);
    }

    internal static (double Min, double Max) SliderRange(string key)
    {
        var html = File.ReadAllText(Path.Combine(RepoRoot(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "index.html"));
        var tag = Regex.Match(html, "<input class=\"cfg-slider\" data-key=\"" + Regex.Escape(key) + "\"[^>]*>");
        Assert.That(tag.Success, Is.True, $"no slider for {key} in index.html");
        double Attr(string name) => double.Parse(Regex.Match(tag.Value, name + "=\"(-?[0-9.]+)\"").Groups[1].Value,
            System.Globalization.CultureInfo.InvariantCulture);
        return (Attr("min"), Attr("max"));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
