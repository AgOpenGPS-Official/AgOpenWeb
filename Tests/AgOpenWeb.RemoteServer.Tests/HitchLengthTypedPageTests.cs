// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A hitch length typed on the on-screen keyboard (#1383). The keyboard hands its value over as the focus leaves the box
/// (focusout), just after the box's own blur, and the blur filled the panel from the settings: the old length was handed
/// over. The page's own code is run in node, on boxes that lose the focus as a browser takes it.
/// </summary>
[TestFixture]
public class HitchLengthTypedPageTests
{
    [TestCase("vehicle.threePointHitchLength")]
    [TestCase("vehicle.hitchLength")]
    [TestCase("vehicle.frontHitchLength")]
    public void A_length_typed_is_still_in_the_box_when_the_keyboard_hands_it_over(string key)
    {
        string panels = Js("settings-panels.js");
        string got = Node("""
            const config = { vehicle: { name: 'T', type: 0, hitchType: 0, threePointHitchLength: 1.5, hitchLength: 1.5, frontHitchLength: 1.5 },
              tool: { type: 1 }, gps: {} };
            const cfgGet = k => { const p = k.split('.'); return config[p[0]] && config[p[0]][p[1]]; };
            const writeUnitInput = (inp, v) => { inp.value = String(v); };
            const el = () => ({ value: '', textContent: '', src: '', style: {}, dataset: {}, on: {}, addEventListener(t, f) { this.on[t] = f; } });
            const byId = {}, boxes = {};
            for (const k of ['threePointHitchLength', 'hitchLength', 'frontHitchLength']) { const b = el(); b.dataset.key = 'vehicle.' + k; b.value = '1.5'; boxes[b.dataset.key] = b; }
            const document = { activeElement: null, getElementById: id => byId[id] = byId[id] || el() };
            const vcPanel = { querySelector: s => boxes[(/data-key="([^"]+)"/.exec(s) || [])[1]] || null,
              querySelectorAll: s => s === '.cfg-num' ? Object.values(boxes) : [] };
            const vcName = el(), vcHitchSel = el(), vcFw = el(), fusionLabel = () => '';
            """ + "\n" + Between(Js("cfg-controls.js"), "function populateCfgControls(", "\n}\n") + "\n}\n"
            + Between(panels, "let vcHitchKey", "// Heading fusion") + Between(panels, "// Populate every control from the config frame", "\n}\n") + "\n}\n"
            + Pictures(panels) + $$"""
            const box = boxes['{{key}}'], picture = () => document.getElementById('vc-img-hitch').src;
            document.activeElement = box; box.on.focus();
            const typing = picture();
            box.value = '2.2';
            document.activeElement = null; box.on.blur(); // the page has the focus during a blur
            console.log(box.value + ' ' + typing + ' ' + picture());
            """);
        string typing = key switch
        {
            "vehicle.hitchLength" => "Hitch",
            "vehicle.frontHitchLength" => "VehicleHitch3ptFront",
            _ => "VehicleHitch3ptRear",
        };
        Assert.That(got, Is.EqualTo($"2.2 /icons/{typing}.png /icons/VehicleHitch3ptRear.png"),
            "the length typed, the picture of the hitch typed in, then the one of the hitch the tool hangs on");
    }

    // The pictures, where they are a part of their own.
    private static string Pictures(string panels) => panels.Contains("function setImg(")
        ? Between(panels, "function setImg(", "// Populate every control from the config frame") : "";

    private static string Between(string text, string from, string to)
    {
        int a = text.IndexOf(from, StringComparison.Ordinal);
        int b = a < 0 ? -1 : text.IndexOf(to, a, StringComparison.Ordinal);
        Assert.That(b, Is.GreaterThan(a), $"the page's code from \"{from}\" to \"{to}\"");
        return text[a..b];
    }

    private static string Node(string script)
    {
        string path = Path.Combine(Path.GetTempPath(), $"agow-page-{Guid.NewGuid():N}.js");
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
            return stdout.Result.Trim();
        }
        finally { File.Delete(path); }
    }

    private static string Js(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", file));
    }
}
