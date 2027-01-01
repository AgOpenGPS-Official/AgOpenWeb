// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using SkiaSharp;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// AgOpenGPS wrote the live steer angles on its AutoSteer Configuration button, the commanded one over
/// the actual one, one decimal each (<c>GUI.Designer.cs</c>: <c>SetSteerAngle + "\r\n" + ActualSteerAngle</c>).
/// AgOpenWeb took the button's picture, the blank tile under that text, and showed it with no text (#1104).
/// The angles now sit in the status line beside speed and heading, under a small STEER label, while a
/// steer module is heard; the button shows the Steer tab's wheel with the Settings button's gear.
/// <c>renderSteerAngles</c> (<c>js/overlays.js</c>) is run in node on a status frame and a tick as the page takes them.
/// </summary>
[TestFixture]
public class SteerAnglesStatusLineTests
{
    [Test]
    public void The_status_line_shows_the_commanded_angle_over_the_actual_one_while_a_steer_module_is_heard() =>
        Assert.That(Run(("{ autoSteerOk: true, setSteerAngle: 0, actualSteerAngle: -3.1 }", "{ chartSetSteer: 12.34, chartActualSteer: -3.26 }")),
            Is.EqualTo("shown set=12.3° act=-3.3°"), "the guidance's angle and the wheels', from the tick");

    [Test]
    public void In_free_drive_the_commanded_angle_is_the_free_drive_angle() =>
        Assert.That(Run(("{ autoSteerOk: true, steerFreeDrive: true, setSteerAngle: 8, actualSteerAngle: 7.5 }", "{ chartSetSteer: 2, chartActualSteer: 7.5 }")),
            Is.EqualTo("shown set=8.0° act=7.5°"));

    [Test]
    public void The_steer_angles_go_when_no_steer_module_is_heard() =>
        Assert.That(Run(("{ autoSteerOk: true }", "{ chartSetSteer: 4, chartActualSteer: 4 }"),
                        ("{ autoSteerOk: false }", "{ chartSetSteer: 4, chartActualSteer: 0 }")),
            Is.EqualTo("shown set=4.0° act=4.0° | hidden"));

    [Test]
    public void An_angle_that_rounds_to_nothing_reads_0_0_not_minus_0_0() =>
        Assert.That(Run(("{ autoSteerOk: true }", "{ chartSetSteer: -0.04, chartActualSteer: -0.049 }")),
            Is.EqualTo("shown set=0.0° act=0.0°"));

    [Test]
    public void The_readout_is_beside_heading_hidden_until_a_status_frame_shows_a_steer_module()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var m = Regex.Match(html, "<span id=\"sb-hdglabel\">HDG</span>\\s*</div>\\s*(?:<!--.*?-->\\s*)?<div class=\"sb-steer-wrap\" hidden>(.*?)</div>",
            RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, "the steer readout follows the heading readout in the status bar, hidden");
        Assert.That(Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim(), Is.EqualTo(
            "<span id=\"sb-steerset\">—</span> <span id=\"sb-steeract\">—</span> <span id=\"sb-steerlabel\">STEER</span>"),
            "commanded, actual, then the label");
        Assert.That(RenderStatusBar(), Does.Contain("renderSteerAngles(s, tick);"), "every status bar render shows the angles, with the latest tick");
    }

    [Test]
    public void The_AutoSteer_Configuration_button_shows_a_steering_wheel_and_a_gear()
    {
        using var icon = SKBitmap.Decode(Path.Combine(WwwRoot(), "icons", "AutoSteerConf.png"));
        Assert.That(icon, Is.Not.Null, "icons/AutoSteerConf.png reads as a picture");
        // The left bar's other pictures are drawn four times larger for a screen at 150 % or 200 %
        // (Tools/hires-icons.py); every place sizes it, so its size on the page is unchanged.
        Assert.That((icon.Width, icon.Height), Is.EqualTo((256, 256)), "as large as the left bar's other pictures");
        int orange = 0, blue = 0;
        for (var y = 0; y < icon.Height; y++)
            for (var x = 0; x < icon.Width; x++)
            {
                var c = icon.GetPixel(x, y);
                if (c.Alpha <= 200) continue;
                if (c.Red > 200 && c.Green > 90 && c.Green < 190 && c.Blue < 80) orange++;      // the wheel's grips
                if (c.Blue > 150 && c.Red < 110 && c.Blue - c.Red > 70) blue++;                // the gear
            }
        // The blank tile has neither colour; the wheel and the gear have some 8500 and 3100 such pixels.
        Assert.That(orange, Is.GreaterThan(2400), "the wheel's orange grips");
        Assert.That(blue, Is.GreaterThan(1600), "the blue gear");
    }

    /// <summary>Each status frame and tick through <c>renderSteerAngles</c>; what the readout shows after each, joined by " | ".</summary>
    private static string Run(params (string Status, string Tick)[] frames)
    {
        var script = new StringBuilder("""
            const el = () => ({ textContent: '—', hidden: true });
            const SB = { steerWrap: el(), steerSet: el(), steerAct: el() };

            """);
        script.AppendLine(SteerCode());
        script.AppendLine("const shown = [];");
        foreach (var f in frames)
            script.AppendLine($"renderSteerAngles({f.Status}, {f.Tick}); shown.push(SB.steerWrap.hidden ? 'hidden' : `shown set=${{SB.steerSet.textContent}} act=${{SB.steerAct.textContent}}`);");
        script.AppendLine("process.stdout.write(shown.join(' | '));");
        var path = Path.Combine(Path.GetTempPath(), "aow-steer-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script.ToString());
        try
        {
            // Node writes UTF-8 (the degree sign); without saying so the output is read in the console's code page (Windows).
            var start = new ProcessStartInfo("node")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }

    /// <summary><c>renderSteerAngles</c> and <c>fmtSteer</c> as <c>js/overlays.js</c> has them.</summary>
    private static string SteerCode()
    {
        var js = Js("overlays.js");
        var code = new StringBuilder();
        foreach (var name in new[] { "renderSteerAngles", "fmtSteer" })
        {
            var m = Regex.Match(js, $@"^function {name}\(.*?^\}}\r?$", RegexOptions.Singleline | RegexOptions.Multiline);
            Assert.That(m.Success, Is.True, $"{name} is in js/overlays.js");
            code.AppendLine(m.Value);
        }
        return code.ToString();
    }

    private static string RenderStatusBar()
    {
        var m = Regex.Match(Js("overlays.js"), @"^function renderStatusBar\(\) \{.*?^\}\r?$", RegexOptions.Singleline | RegexOptions.Multiline);
        Assert.That(m.Success, Is.True, "renderStatusBar is in js/overlays.js");
        return m.Value;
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
