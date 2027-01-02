// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Small faults of the page's panels (#1384): Escape in a name box, Edit on a hidden track, the steer wizard's Next with a
/// number still being typed, and the mount point list with no caster host. The page's own code is run in node, on stand-in
/// elements that lose the focus as a browser takes it: an element taken away while it has the focus is blurred.
/// </summary>
[TestFixture]
public class PanelSmallFaultsPageTests
{
    [TestCase("track", "Escape", "")]
    [TestCase("track", "Enter", "track.rename|3,New")]
    [TestCase("headland", "Escape", "")]
    [TestCase("headland", "Enter", "headland.rename|3,New")]
    [TestCase("flag", "Escape", "")]
    [TestCase("flag", "Enter", "flag.rename|3,New")]
    public void A_name_is_sent_once_with_Enter_and_not_with_Escape(string what, string key, string sent)
    {
        Assert.That(Rename(what, $"box.on.keydown({{ key: '{key}', stopPropagation() {{}} }});"), Is.EqualTo(sent));
    }

    [TestCase("track")]
    [TestCase("headland")]
    public void The_Rename_button_leaves_the_focus_in_the_name_box(string what) =>
        Assert.That(Rename(what, "sent.push(press.prevented + ' ' + (document.activeElement === box));"), Is.EqualTo("true true"), "with a mouse the button took it, and the box closed");

    [TestCase(-1, "edit A")]
    [TestCase(0, "edit A")]
    [TestCase(1, "told: Hidden track: tick it in Tracks to use it")]
    [TestCase(2, "told: Select/activate a track to edit")]
    public void Edit_opens_the_selected_track_or_says_why_not(int selected, string expected)
    {
        Assert.That(Node($$"""
            const out = [], tr = s => s, showToast = s => out.push('told: ' + s), flashHint = showToast, fbSel = {{selected}};
            let editSession = null;
            const beginEdit = () => out.push('edit ' + scene.trackList[editSession.index].name);
            const scene = { tracks: [{ points: [{ e: 0, n: 0 }, { e: 0, n: 50 }] }], trackList: [
              { index: 0, name: 'A', active: true, visible: true }, { index: 1, name: 'B', active: false, visible: false },
              { index: 2, name: 'C', active: false, visible: true }] };
            """ + "\n" + Between(Js("tracks.js"), "function startTrackEdit()", "function startHeadlandEdit()")
            + "startTrackEdit(); console.log(out.join());"), Is.EqualTo(expected));
    }

    [TestCase("wz-next", "wizard.next")]
    [TestCase("wz-back", "wizard.back")]
    [TestCase("wz-skip", "wizard.skip")]
    public void The_wizard_gets_the_number_being_typed_before_it_leaves_the_step(string button, string command)
    {
        string controls = Js("cfg-controls.js");
        Assert.That(Node(Page + "\n" + (controls.Contains("function leaveField()") ? Between(controls, "function leaveField()", "function saveProfile()") : "")
            + "const wizard = { isLast: false }, wzClose = () => {};\n"
            + Between(Js("wizards.js"), "document.getElementById('wz-skip')", "// The zeros are asked first") + $$"""
            const box = new HTMLInputElement(); box.on.blur = () => sent.push('config.set|vehicle.wheelbase:3.1'); box.focus();
            byId['{{button}}'].on.pointerdown(press);
            console.log(sent.join());
            """), Is.EqualTo("config.set|vehicle.wheelbase:3.1," + command));
    }

    [Test]
    public void Find_with_no_caster_host_says_so_and_clears_the_list_before()
    {
        string network = Js("network.js");
        Assert.That(Node(Page + "\n" + """
            let ntripMounts = { seq: 1, forService: 'main', status: 'ok', items: [{ mount: 'OLD', name: '', country: '' }] }, nteBuf = null;
            const dialog = document.getElementById('dlg-ntmounts'); let open = false;
            dialog.classList = { contains: () => open };
            const openDialog = () => { open = true; };
            document.getElementById('ntm-status').textContent = '1 mount points'; document.getElementById('ntm-list').innerHTML = 'OLD';
            """ + "\n" + Between(network, "let _ntmFor", "document.getElementById('ntm-filter').addEventListener")
            + "findMounts(false); console.log(document.getElementById('ntm-status').textContent + '|' + document.getElementById('ntm-list').innerHTML);"),
            Is.EqualTo("Error: Caster host is required|"));
    }

    private static string Rename(string what, string then)
    {
        string builder = Js("field-builder.js");
        string code = what switch
        {
            "track" => Between(builder, "document.getElementById('fb-trk-rename')", "// ---- Field Builder Headland tab") + "byId['fb-trk-rename'].on.pointerdown(press);",
            "headland" => Between(builder, "document.getElementById('fb-hl-rename')", "// ---- Field Builder Tram tab") + "byId['fb-hl-rename'].on.pointerdown(press);",
            _ => Between(Js("tracks.js"), "function editFlagName(", "document.getElementById('flag-placehere')") + "editFlagName(name, 3);",
        };
        return Node(Page + "\n" + """
            const item = { index: 3, name: 'Old' }, scene = { trackList: [item], headlandSegs: [item] }, fbSel = 0, fbHlSel = 0;
            let box = null;
            const name = { textContent: 'Old', replaceWith(b) { box = b; } };
            const row = { querySelector: () => name };
            document.querySelectorAll = () => [row];
            document.createElement = () => new HTMLInputElement();
            // A list drawn again takes the name box away.
            const renderFbTracks = () => { if (box) box.blur(); }, renderFbHeadland = renderFbTracks, renderFlagList = renderFbTracks;
            """ + "\n" + code + "\nbox.value = 'New';\n" + then + "\nconsole.log(sent.join());");
    }

    private const string Page = """
        const sent = [], tr = s => s, transport = { send: m => sent.push(m) };
        class El {
          constructor() { this.on = {}; this.value = ''; this.textContent = ''; this.innerHTML = ''; this.style = {}; }
          addEventListener(t, f) { this.on[t] = f; }
          focus() { document.activeElement = this; }
          select() {}
          blur() { if (document.activeElement !== this) return; document.activeElement = null; if (this.on.blur) this.on.blur({}); }
        }
        class HTMLInputElement extends El {}
        class HTMLTextAreaElement extends El {}
        const byId = {};
        const document = { activeElement: null, getElementById: id => byId[id] = byId[id] || new El() };
        const press = { prevented: false, preventDefault() { this.prevented = true; }, stopPropagation() {} };
        """;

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
