// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// AgOpenWeb's own documentation is docs.agopenweb.org. The Bug Report panel's docs button sent
/// the operator to the AgOpenGPS docs (docs.agopengps.com), whose screens and settings are
/// AgOpenGPS's, and the Help panel had no link to any documentation.
/// </summary>
public class DocsLinkTests
{
    private const string Docs = "https://docs.agopenweb.org/";

    [Test]
    public void The_bug_report_docs_button_opens_the_AgOpenWeb_docs()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        Assert.That(html, Does.Contain(">Open the AgOpenWeb Docs</button>"));
        var menu = File.ReadAllText(Path.Combine(WwwRoot(), "js", "app-menu.js"));
        var handler = Regex.Match(menu, @"getElementById\('br-docs'\)\.addEventListener\('pointerdown',.*?\n\}\);", RegexOptions.Singleline);
        Assert.That(handler.Success, Is.True, "the br-docs handler");
        Assert.That(handler.Value, Does.Contain("openExternal('" + Docs + "')"));
    }

    [Test]
    public void Help_links_the_AgOpenWeb_docs_first()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var help = Regex.Match(html, "<div id=\"help\" class=\"ln-panel fm-panel\">(.*?)\n  </div>", RegexOptions.Singleline);
        Assert.That(help.Success, Is.True, "the Help panel");
        var first = Regex.Match(help.Groups[1].Value, "<button class=\"fo-btn help-link\" data-url=\"([^\"]*)\">([^<]*)</button>");
        Assert.That(first.Success, Is.True, "a link in Help");
        Assert.That(first.Groups[1].Value, Is.EqualTo(Docs));
        Assert.That(first.Groups[2].Value, Is.EqualTo("Documentation"));
    }

    [Test]
    public void No_page_links_the_AgOpenGPS_docs()
    {
        var files = new[] { "index.html" }.Concat(Directory.GetFiles(Path.Combine(WwwRoot(), "js"), "*.js").Select(f => Path.Combine("js", Path.GetFileName(f))));
        foreach (var f in files)
            Assert.That(File.ReadAllText(Path.Combine(WwwRoot(), f)), Does.Not.Contain("docs.agopengps.com"), f);
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
