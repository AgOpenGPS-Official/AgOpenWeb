// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;
using AgOpenWeb.Models;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page's side of <see cref="OperatorText"/> (js/operator-text.js), run under node with the page's tr and fmtUnit
/// stood in for: each sentence is translated on its own and filled in, a length in the operator's units.
/// </summary>
[TestFixture]
public class OperatorTextPageTests
{
    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }

    /// <summary>The script run with a dictionary of translations and the unit system; what operatorText gives back.</summary>
    private static string Page(string wire, bool imperial)
    {
        var script = File.ReadAllText(Path.Combine(WwwRoot(), "js", "operator-text.js"));
        var stubs = """
            const dict = { 'No U-turn:': 'Sem meia-volta:', 'The turn would be {needed} long; Max Turn Length is {have}.': 'A volta teria {needed}; o máximo é {have}.' };
            const fill = (s, p) => s.replace(/\{(\w+)\}/g, (m, n) => (n in p ? String(p[n]) : m));
            function tr(key, params) { return fill(dict[key] || key, params || {}); }
            function fmtUnit(v, u, dec) { return IMPERIAL && u === 'm' ? (v * 3.28084).toFixed(dec) + ' ft' : v.toFixed(dec) + ' ' + u; }
            """;
        var main = $"const IMPERIAL = {(imperial ? "true" : "false")};\n{stubs}\n{script}\nprocess.stdout.write(operatorText(JSON.parse(process.argv[2])));";
        var file = Path.Combine(Path.GetTempPath(), $"operator-text-{Guid.NewGuid():N}.js");
        File.WriteAllText(file, main);
        try
        {
            // Node writes UTF-8; without saying so the output is read in the console's code page (Windows).
            var psi = new ProcessStartInfo("node")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            psi.ArgumentList.Add(file);
            psi.ArgumentList.Add(System.Text.Json.JsonSerializer.Serialize(wire));
            Process p;
            try { p = Process.Start(psi)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.That(p.ExitCode, Is.Zero, error);
            return output;
        }
        finally { File.Delete(file); }
    }

    private static readonly OperatorText TooLong = OperatorText.Say("No U-turn:")
        .ThenSay("The turn would be {needed} long; Max Turn Length is {have}.", OperatorText.Metres("needed", 55), OperatorText.Metres("have", 20))
        .ThenSay("Take over manually at the end of this pass.");

    [Test]
    public void Each_sentence_is_translated_and_filled_in() =>
        Assert.That(Page(TooLong.Wire, imperial: false),
            Is.EqualTo("Sem meia-volta: A volta teria 55 m; o máximo é 20 m. Take over manually at the end of this pass."));

    [Test]
    public void A_length_is_in_the_operators_units() =>
        Assert.That(Page(TooLong.Wire, imperial: true), Does.Contain("A volta teria 180 ft; o máximo é 66 ft."));

    [Test]
    public void A_plain_message_is_left_for_the_page_to_translate_whole() =>
        Assert.That(Page("Enable autosteer first", imperial: false), Is.EqualTo("Enable autosteer first"));
}
