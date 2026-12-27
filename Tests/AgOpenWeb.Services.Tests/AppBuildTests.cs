// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// About's version and commit, and the bug report's. On an Android tablet About showed "Version" with nothing after it:
/// the version was read from the process's entry assembly, which an Android app does not have, and the Android and iOS
/// heads' assemblies carried no version of the app (1.0.0). The bug report read its own library's assembly, 1.0.0 in
/// every build (<see cref="BugReportAppVersionTests"/>).
/// </summary>
[TestFixture]
public class AppBuildTests
{
    [Test]
    public void With_no_entry_assembly_the_version_is_the_loaded_heads()
    {
        var android = Assembly("AgOpenWeb.Android", "26.8.1+6a1810de44ede0119fded21dc3145b537006dc72");
        var other = Assembly("AgOpenWeb.Services", "1.0.0+6a1810de44ede0119fded21dc3145b537006dc72");

        Assert.That(AppBuild.Of(null, new[] { other, android }),
            Is.EqualTo(("26.8.1", "6a1810d")), "an Android app has no entry assembly; a whole commit cut to 7");
        Assert.That(AppBuild.Of(null, new[] { other }), Is.EqualTo(("", "")), "a library's 1.0.0 is not the app's version");
    }

    [Test]
    public void The_entry_assembly_is_the_head_where_there_is_one()
    {
        var desktop = Assembly("AgOpenWeb.Desktop", "26.8.1+9e92e46-dirty");
        var android = Assembly("AgOpenWeb.Android", "26.7.0+0000000");

        Assert.That(AppBuild.Of(desktop, new[] { android }), Is.EqualTo(("26.8.1", "9e92e46-dirty")));
        Assert.That(AppBuild.Parse("26.8.1"), Is.EqualTo(("26.8.1", "")));
        Assert.That(AppBuild.Parse(null), Is.EqualTo(("", "")));
    }

    [Test]
    public void The_short_build_cuts_a_whole_commit_and_fits_an_isoxml_file()
    {
        var android = Assembly("AgOpenWeb.Android", "26.8.1+6a1810de44ede0119fded21dc3145b537006dc72");
        var desktop = Assembly("AgOpenWeb.Desktop", "26.8.1+9e92e46-dirty");

        Assert.Multiple(() =>
        {
            Assert.That(AppBuild.ShortOf(AppBuild.Of(null, new[] { android })), Is.EqualTo("26.8.1+6a1810d"));
            Assert.That(AppBuild.ShortOf(AppBuild.Of(desktop, new[] { desktop })), Is.EqualTo("26.8.1+9e92e46-dirty"));
            Assert.That(AppBuild.ShortOf(("26.8.1", "")), Is.EqualTo("26.8.1"), "a head built with no commit");
            Assert.That(AppBuild.ShortOf(AppBuild.Of(null, Array.Empty<Assembly>())), Is.EqualTo("unknown"), "no head loaded");
            Assert.That(AppBuild.ShortOf(AppBuild.Of(null, new[] { android })).Length, Is.LessThanOrEqualTo(32),
                "ISO 11783-10 holds ManagementSoftwareVersion to 32 characters");
        });
    }

    [Test]
    public void An_entry_assembly_that_is_no_head_is_not_the_app()
    {
        var testRunner = Assembly("testhost", "17.14.1+c0ffee1");
        var android = Assembly("AgOpenWeb.Android", "26.8.1+6a1810d");

        Assert.That(AppBuild.Of(testRunner, new[] { testRunner, android }), Is.EqualTo(("26.8.1", "6a1810d")));
        Assert.That(AppBuild.Of(testRunner, new[] { testRunner }), Is.EqualTo(("", "")), "the test runner's version is not the app's");
    }

    [Test]
    public void A_bug_report_names_the_heads_version_and_whole_build()
    {
        var desktop = Assembly("AgOpenWeb.Desktop", "26.8.1+9e92e46");
        var android = Assembly("AgOpenWeb.Android", "26.8.1+6a1810de44ede0119fded21dc3145b537006dc72");
        var library = Assembly("AgOpenWeb.Services", "1.0.0+6a1810de44ede0119fded21dc3145b537006dc72");

        Assert.Multiple(() =>
        {
            Assert.That(AppBuild.ForReportOf(desktop, new[] { library, desktop }), Is.EqualTo(("26.8.1", "26.8.1+9e92e46")));
            Assert.That(AppBuild.ForReportOf(null, new[] { library, android }),
                Is.EqualTo(("26.8.1", "26.8.1+6a1810de44ede0119fded21dc3145b537006dc72")),
                "the whole commit, as the report service and the dump replay read it");
        });
    }

    [Test]
    public void With_no_head_a_bug_report_says_the_version_is_unknown_and_keeps_the_commit()
    {
        var (version, build) = AppBuild.ForReportOf(null, new[] { Assembly("AgOpenWeb.Services", "1.0.0+6a1810d") });

        var own = typeof(AppBuild).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.That(version, Is.EqualTo("unknown"), "a library's 1.0.0 is not the app's version");
        Assert.That(build, Is.EqualTo(string.IsNullOrEmpty(own) ? "unknown" : own),
            "this library's build: its commit is the one the app was built from (a test, a harness rig)");
    }

    [Test]
    public void Looking_for_the_head_allocates_next_to_nothing()
    {
        // About's version is built into a broadcast to the screens (the App Info frame, sent again with every new log
        // line), and the bug report reads it too. Looked for by each loaded assembly's name made anew (GetName), a
        // process with a few hundred assemblies loaded allocated about a kilobyte for each, and a broadcast at a
        // U-turn went past the host loop's budget (HostLoopBudgetTests).
        AppBuild.Read();
        AppBuild.ForReport();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) { AppBuild.Read(); AppBuild.ForReport(); }
        long perLook = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;

        int loaded = AppDomain.CurrentDomain.GetAssemblies().Length;
        TestContext.Out.WriteLine($"{perLook} bytes a look, {loaded} assemblies loaded");
        Assert.That(perLook, Is.LessThan(4096 + 16 * loaded), "the loaded assemblies' list and the attribute, nothing per assembly but its place in the list");
    }

    [Test]
    public void Every_head_is_named_and_carries_the_apps_version()
    {
        var root = RepoRoot();
        foreach (var head in AppBuild.HeadNames)
            Assert.That(File.Exists(Path.Combine(root, "Platforms", head, head + ".csproj")), Is.True, head);

        foreach (var head in new[] { "AgOpenWeb.Android", "AgOpenWeb.iOS" })
        {
            var csproj = File.ReadAllText(Path.Combine(root, "Platforms", head, head + ".csproj"));
            Assert.That(csproj, Does.Contain("<Version>$(ApplicationDisplayVersion)</Version>"),
                head + ": the assembly About reads was 1.0.0");
        }
    }

    /// <summary>An assembly named <paramref name="name"/> carrying <paramref name="informationalVersion"/>, made
    /// without loading anything into this process (a head loaded here would be the app's for every test after it).</summary>
    private static Assembly Assembly(string name, string informationalVersion) => new Stand(name, informationalVersion);

    private sealed class Stand(string name, string informationalVersion) : Assembly
    {
        public override AssemblyName GetName() => new(name);
        public override string FullName => name;

        public override object[] GetCustomAttributes(Type attributeType, bool inherit) =>
            attributeType.IsAssignableFrom(typeof(AssemblyInformationalVersionAttribute))
                ? new[] { new AssemblyInformationalVersionAttribute(informationalVersion) }
                : Array.Empty<Attribute>();

        public override object[] GetCustomAttributes(bool inherit) =>
            new[] { new AssemblyInformationalVersionAttribute(informationalVersion) };

        public override bool IsDefined(Type attributeType, bool inherit) =>
            attributeType.IsAssignableFrom(typeof(AssemblyInformationalVersionAttribute));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
