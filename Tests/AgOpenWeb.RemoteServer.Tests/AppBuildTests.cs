// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// About's version and commit. On an Android tablet About showed "Version" with nothing after it: the version was read
/// from the process's entry assembly, which an Android app does not have, and the Android and iOS heads' assemblies
/// carried no version of the app (1.0.0).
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

    private static Assembly Assembly(string name, string informationalVersion)
    {
        var attribute = new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor(new[] { typeof(string) })!,
            new object[] { informationalVersion });
        return AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run, new[] { attribute });
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return dir!.FullName;
    }
}
