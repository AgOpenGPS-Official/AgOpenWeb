// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A field's name is the operator's words, so the page never translates it (Docs/TRANSLATIONS.md:
/// <c>translate="no"</c> on a list of field names). <c>i18n.js</c> swaps any text that is a key of
/// <c>en.json</c>, so a field named "New" read "Neu" on a German screen and "Nieuw" on a Dutch one
/// in Fields and Jobs, Drive In, From Existing and the field card: a name the field folder does not
/// have, on the screen the operator picks it from.
/// </summary>
[TestFixture]
public class FieldNamePageTests
{
    [Test]
    public void I18n_leaves_an_element_marked_translate_no_alone()
    {
        var i18n = File.ReadAllText(Path.Combine(WwwRoot(), "i18n.js"));
        Assert.That(Body(i18n, "skipped", "el"), Does.Contain("el.closest('[translate=\"no\"]') !== null"));
        // The two functions that change the page's words return on it before they change anything.
        Assert.That(Body(i18n, "applyText", "node"), Does.Match(@"^\s*const parent = node\.parentElement;\s*if \(skipped\(parent\)\) return;"));
        Assert.That(Body(i18n, "applyAttrs", "el, only"), Does.Match(@"^\s*if \(skipped\(el\)\) return;"));
    }

    [Test]
    public void Every_list_of_field_names_is_marked()
    {
        var js = FieldsJs();
        Assert.Multiple(() =>
        {
            Assert.That(Function(js, "showDrivePick", "fields"), Does.Contain(@"<span class=""dp-name"" translate=""no"">"), "Drive In");
            Assert.That(Function(js, "renderFieldsAndJobs", ""), Does.Contain(@"<span class=""fj-fname"" translate=""no"">"), "Fields and Jobs");
            Assert.That(Function(js, "renderResumeJob", ""), Does.Contain(@"<span class=""fj-jwt"" translate=""no"">"), "Resume Job: the job's field");
            Assert.That(Function(js, "fillSelect", "sel, items"), Does.Contain("o.translate = false;"), "From Existing (and the KML and ISO-XML file lists)");
            Assert.That(Function(js, "renderAgUpload", ""), Does.Contain("nm.translate = false;"), "AgShare upload");
            Assert.That(Function(js, "renderAgDownload", ""), Does.Contain(@"<span class=""fj-jname"" translate=""no"">"), "AgShare download");
            var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
            Assert.That(html, Does.Contain(@"id=""fc-name"" translate=""no"""), "the field card's field and job");
        });
    }

    [Test]
    public void Every_field_name_a_row_shows_sits_in_a_marked_span()
    {
        // A list of field names added later is held to the same rule: the span a row puts the name in is marked.
        var js = FieldsJs();
        var rows = Regex.Matches(js, @"row\.querySelector\('\.([\w-]+)'\)\.textContent = (?:f\.name|j\.fieldName);");
        Assert.That(rows, Has.Count.EqualTo(4), "Drive In, Fields and Jobs, Resume Job, AgShare download");
        foreach (Match m in rows)
        {
            var before = js[..m.Index];
            var row = before[before.LastIndexOf("row.innerHTML = ", StringComparison.Ordinal)..];
            Assert.That(row, Does.Contain($"<span class=\"{m.Groups[1].Value}\" translate=\"no\">"), m.Value);
        }
    }

    private static string FieldsJs() => File.ReadAllText(Path.Combine(WwwRoot(), "js", "fields.js"));

    /// <summary>The body of a top-level <c>function name(args) {</c> ... <c>}</c> in <c>js/fields.js</c>.</summary>
    private static string Function(string js, string name, string args)
    {
        var m = Regex.Match(js, @"\nfunction " + name + @"\(" + Regex.Escape(args) + @"\) \{(.*?)\n\}", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, name + " is in js/fields.js");
        return m.Groups[1].Value;
    }

    /// <summary>The body of <c>function name(args) {</c> ... <c>}</c> at two spaces in <c>i18n.js</c>.</summary>
    private static string Body(string js, string name, string args)
    {
        var m = Regex.Match(js, @"\n  function " + name + @"\(" + Regex.Escape(args) + @"\) \{(.*?)\n  \}", RegexOptions.Singleline);
        Assert.That(m.Success, Is.True, name + " is in i18n.js");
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
