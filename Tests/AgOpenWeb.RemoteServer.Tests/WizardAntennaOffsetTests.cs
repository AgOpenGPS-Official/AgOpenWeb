// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The steer wizard's Antenna Position step has a box for the antenna's distance from the centre line
/// (<c>vehicle.antennaOffset</c>), beside Left / Center / Right. With the buttons alone a centred antenna moved to a side
/// was set 0.5 m out, whatever the tractor, and the step had no way to type the real distance (seen 21 Dec 2026).
/// The motor test's and the maximum angle's Start buttons sit at the same place. The page's own
/// <c>buildWizardContent</c> is run in node.
/// </summary>
[TestFixture]
public class WizardAntennaOffsetTests
{
    [Test]
    public void The_antenna_step_has_a_box_for_the_distance_from_the_centre_line()
    {
        string html = Run("""{ vehicle: { type: 0, antennaPivot: 0.45, antennaHeight: 3.12, antennaOffset: -0.62 } }""");

        Assert.That(html, Does.Contain("data-cfgnum=\"vehicle.antennaOffset\""));
        Assert.That(html, Does.Contain("value=\"-0.62\""));
        Assert.That(html, Does.Contain("data-cfg=\"vehicle.antennaSide:left\""), "the buttons stay");
        // the box is in the Lateral Offset panel, after its buttons
        Assert.That(html.IndexOf("vehicle.antennaOffset", StringComparison.Ordinal),
            Is.GreaterThan(html.IndexOf("vehicle.antennaSide:right", StringComparison.Ordinal)));
    }

    [Test]
    public void The_motor_test_and_the_maximum_angle_have_their_Start_button_at_the_same_place()
    {
        // centred in a column of text, the step with less text below had its button lower (seen 21 Dec 2026)
        foreach (var kind in new[] { "motor", "maxangle" })
        {
            string html = Run("{ vehicle: { type: 0 } }", kind);
            Assert.That(html, Does.Contain("<div class=\"wz-center wz-testcol\"><button class=\"wz-testbtn\" data-act=\"StartTest\">"), kind);
        }
        var css = File.ReadAllText(Path.Combine(WwwRoot(), "css", "panels.css"));
        Assert.That(css, Does.Contain(".wz-center.wz-testcol { justify-content: flex-start; }"));
    }

    private static string Run(string config, string kind = "antenna")
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "wizards.js"));
        string script = """
            const tr = s => s, esc = s => String(s);
            const UNIT_DEFS = { m: { impStep: '0.1' } };
            const toDisplayUnit = v => v, roundDisplay = v => v, unitLabel = () => 'm', isMetric = () => true;
            """ + "\nlet config = " + config + ";\n" + """
            const cfgGet = k => k.split('.').reduce((o, p) => o == null ? undefined : o[p], config);
            """ + Function(js, "function wzVal(", "\n") + Function(js, "function wzNum(", "\n}\n") + Function(js, "function wzLive(", "\n")
            + Function(js, "function buildWizardContent(", "\n}\n")
            + "process.stdout.write(buildWizardContent({ stepKind: '" + kind + "', title: 'Step', description: '' }));\n";
        return Node(script);
    }

    // the text of a file from where `start` begins to the end of the first `end` after it
    private static string Function(string js, string start, string end)
    {
        int from = js.IndexOf(start, StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThanOrEqualTo(0), $"no {start}");
        int to = js.IndexOf(end, from, StringComparison.Ordinal);
        Assert.That(to, Is.GreaterThan(from), $"no end of {start}");
        return js[from..(to + end.Length)];
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-wizantenna-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
