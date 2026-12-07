// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The Vehicle &amp; Tool picker's lists show the profiles in use when it opens, and again when the
/// pair in use changes while it is open. Configure Vehicle… and Configure Tool… load the name picked
/// in the list (<c>profile.configureVehicle</c> / <c>profile.configureTool</c>, <c>ProfilePicker</c>),
/// and <c>fillHubList</c> kept whatever was picked last: a name picked on an earlier visit and not
/// loaded, or after New the profile in use before it. The operator then configured, and put in use,
/// another profile than the one the picker shows as Current. The picker's code (<c>js/wizards.js</c>)
/// is run in node, on lists that keep their options and the value picked as a browser's select does.
/// </summary>
[TestFixture]
public class VehicleToolHubPageTests
{
    [Test]
    public void The_picker_opens_on_the_profiles_in_use_whatever_was_picked_on_an_earlier_visit()
    {
        Assert.That(Run("""
            open(); pick('veh', 'Maxxum'); pick('tool', 'Boom'); close();
            open(); show();
            configure('tool');
            """), Is.EqualTo("veh=Puma tool=Drill sent=profile.configureTool|Drill"));
    }

    [Test]
    public void A_name_picked_stays_picked_while_the_profile_in_use_stays_the_same()
    {
        Assert.That(Run("""
            open(); pick('veh', 'Maxxum'); pick('tool', 'Boom');
            frame(); show();
            """), Is.EqualTo("veh=Maxxum tool=Boom"), "a profiles frame that changes nothing in use (another screen's rename)");
    }

    [Test]
    public void After_New_the_list_goes_to_the_new_profile_and_Configure_loads_it()
    {
        Assert.That(Run("""
            open(); pick('tool', 'Boom');
            frame({ activeTool: 'Seeder', tools: ['Drill', 'Boom', 'Seeder'] }); show();
            configure('tool');
            """), Is.EqualTo("veh=Puma tool=Seeder sent=profile.configureTool|Seeder"));
    }

    [Test]
    public void A_name_picked_after_the_profile_in_use_changed_stays_picked_on_the_next_frame()
    {
        // The lists remember the profile in use they were last filled with, so a pick made after a
        // change is kept by the next frame that changes nothing in use.
        Assert.That(Run("""
            open();
            frame({ activeVehicle: 'Maxxum', activeTool: 'Seeder', tools: ['Drill', 'Boom', 'Seeder'] });
            pick('veh', 'Puma'); pick('tool', 'Boom');
            frame({ activeVehicle: 'Maxxum', activeTool: 'Seeder', tools: ['Drill', 'Boom', 'Seeder'] }); show();
            configure('vehicle');
            """), Is.EqualTo("veh=Puma tool=Boom sent=profile.configureVehicle|Puma"));
    }

    [Test]
    public void A_name_picked_that_is_gone_from_the_list_gives_way_to_the_profile_in_use()
    {
        Assert.That(Run("""
            open(); pick('tool', 'Boom');
            frame({ tools: ['Drill'] }); show();
            """), Is.EqualTo("veh=Puma tool=Drill"), "the profile picked deleted from another screen");
    }

    [Test]
    public void A_profiles_frame_and_every_way_the_picker_opens_call_it_as_the_tests_do()
    {
        // The tests open the picker as lnOpen does (refreshHub(), no argument) and give it a profiles
        // frame as renderSettings does (refreshHub(true)).
        Assert.That(Js("wizards.js"),
            Does.Contain("if (document.getElementById('vehtoolhub').classList.contains('open')) refreshHub(true); }"));
        foreach (var file in new[] { "left-nav.js", "field-builder.js" })
            Assert.That(Js(file), Does.Contain("lnOpen('vehtoolhub', 'ln-vehicle', refreshHub)"), file);
        Assert.That(Js("left-nav.js"), Does.Contain("if (onOpen) onOpen();"));
        var all = string.Concat(Directory.GetFiles(Path.Combine(WwwRoot(), "js"), "*.js").Select(File.ReadAllText));
        Assert.That(Regex.Matches(all, @"lnOpen\('vehtoolhub'").Count, Is.EqualTo(2),
            "a new way to open the picker: check it starts on the profiles in use");
    }

    private static string Run(string body)
    {
        var script = new StringBuilder("""
            const sent = [];
            // A select as a browser keeps one: its options, and a value that is one of them or ''.
            function element(id) {
              const el = {
                id, textContent: '', disabled: false, options: [], _value: '', listeners: {},
                set innerHTML(v) { this.options = []; this._value = ''; },
                appendChild(o) { this.options.push(o); if (this.options.length === 1) this._value = o.value; },
                get value() { return this._value; },
                set value(v) { this._value = this.options.length === 0 ? v : (this.options.some(o => o.value === v) ? v : ''); },
                addEventListener(type, fn) { (this.listeners[type] ||= []).push(fn); },
                fire(type) { for (const fn of this.listeners[type] || []) fn({ stopPropagation() {} }); },
              };
              return el;
            }
            const elements = {};
            globalThis.document = {
              getElementById: id => (elements[id] ||= element(id)),
              querySelectorAll: () => [],
              createElement: () => ({ value: '', textContent: '' }),
            };
            globalThis.tr = (s, v) => s.replace(/\{(\w+)\}/g, (_, k) => v && k in v ? v[k] : '');
            globalThis.transport = { send: m => sent.push(m) };
            globalThis.lnOpen = () => {};
            globalThis.lnCloseAll = () => {};
            globalThis.showConfirm = () => {};
            const named = names => names.map(n => ({ name: n, preview: n }));
            let profiles = null;
            const start = { activeVehicle: 'Puma', activeTool: 'Drill', vehicles: ['Puma', 'Maxxum'], tools: ['Drill', 'Boom'] };

            """);
        script.AppendLine(HubCode());
        script.AppendLine("""
            const out = v => process.stdout.write(String(v));
            let last = { ...start };
            const setProfiles = p => { last = { ...last, ...p }; profiles = { ...last, vehicles: named(last.vehicles), tools: named(last.tools) }; };
            setProfiles({});
            const open = () => refreshHub();          // lnOpen calls onOpen() with no argument
            const close = () => {};
            const frame = p => { setProfiles(p || {}); refreshHub(true); };   // a profiles frame, the picker open
            const pick = (kind, name) => { const l = kind === 'veh' ? HUB.vehList : HUB.toolList; l.value = name; l.fire('change'); };
            const show = () => out(`veh=${HUB.vehList.value} tool=${HUB.toolList.value}`);
            const configure = kind => { document.getElementById(kind === 'vehicle' ? 'vth-vehconfig' : 'vth-toolconfig').fire('pointerdown'); out(' sent=' + sent.join(',')); };
            """);
        script.AppendLine(body);
        var path = Path.Combine(Path.GetTempPath(), "aow-hub-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script.ToString());
        try
        {
            var start = new ProcessStartInfo("node", path) { RedirectStandardOutput = true, RedirectStandardError = true };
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

    /// <summary>The picker's code in <c>js/wizards.js</c>, from its heading to the Configure buttons.</summary>
    private static string HubCode()
    {
        var m = Regex.Match(Js("wizards.js"),
            @"\n// ---- Vehicle & Tool picker hub ----\n.*?populateToolCfg\(true\)\);\n\}\);", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, "the picker's code is in js/wizards.js");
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
