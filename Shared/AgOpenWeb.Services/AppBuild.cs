// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AgOpenWeb.Services;

/// <summary>
/// The app's version and commit, from the head's own assembly (its <c>AssemblyInformationalVersion</c>,
/// "26.x.y+&lt;commit&gt;"), for About, the bug report and the ISOXML export. Only a head carries the app's version:
/// the libraries (this one, the view models, the web server) are built as 1.0.0, and a bug report that read its own
/// assembly said "App Version: 1.0.0.0" and "Build Info: 1.0.0+&lt;commit&gt;" for every build of the app (the ISOXML
/// export wrote the view models' "1.0.0+&lt;commit&gt;").
/// The desktop head is the process's entry assembly. An Android app has no managed <c>Main</c>, so it has no entry
/// assembly, and About showed "Version" with nothing after it: the head is then the one of the app's heads that is
/// loaded, found by its name. An entry assembly that is no head (a test runner) is not the app either.
/// </summary>
public static class AppBuild
{
    /// <summary>The heads' assembly names (the projects in <c>Platforms/</c>).</summary>
    internal static readonly string[] HeadNames = { "AgOpenWeb.Desktop", "AgOpenWeb.Android", "AgOpenWeb.iOS" };

    /// <summary>The version and commit of the app running, for About ("26.8.1", "9e92e46").</summary>
    public static (string Version, string Git) Read() =>
        Of(Assembly.GetEntryAssembly(), AppDomain.CurrentDomain.GetAssemblies());

    /// <summary>The version and the whole build of the app running, for a bug report ("26.8.1", "26.8.1+9e92e46").
    /// With no head loaded (a test, a harness rig) the version is "unknown" and the build is this library's: its
    /// version is not the app's, but its commit is the one it was built from.</summary>
    public static (string Version, string Build) ForReport() =>
        ForReportOf(Assembly.GetEntryAssembly(), AppDomain.CurrentDomain.GetAssemblies());

    /// <summary>The version and commit in one short string, the commit as About shows it ("26.8.1+9e92e46",
    /// "26.8.1+9e92e46-dirty"), for a file the app writes that names the program that wrote it. An ISOXML task data
    /// file's <c>ManagementSoftwareVersion</c> holds at most 32 characters (ISO 11783-10), and the Android and iOS
    /// heads' whole commit made the whole build 47. With no head loaded, "unknown".</summary>
    public static string Short() => ShortOf(Read());

    /// <summary><see cref="Short"/> of a version and commit.</summary>
    internal static string ShortOf((string Version, string Git) build) =>
        build.Version.Length == 0 ? "unknown" : build.Git.Length == 0 ? build.Version : build.Version + "+" + build.Git;

    /// <summary>The head: <paramref name="entry"/> when it is one of the app's heads, else the first head among
    /// <paramref name="loaded"/>; null when there is none.</summary>
    internal static Assembly? Head(Assembly? entry, IEnumerable<Assembly> loaded) =>
        IsHead(entry) ? entry : loaded.FirstOrDefault(IsHead);

    /// <summary>The version and commit of the head among <paramref name="entry"/> and <paramref name="loaded"/>;
    /// empty when there is none.</summary>
    internal static (string Version, string Git) Of(Assembly? entry, IEnumerable<Assembly> loaded) =>
        Parse(InfoOf(Head(entry, loaded)));

    /// <summary><see cref="ForReport"/> for the given assemblies.</summary>
    internal static (string Version, string Build) ForReportOf(Assembly? entry, IEnumerable<Assembly> loaded)
    {
        var info = InfoOf(Head(entry, loaded));
        if (info is { Length: > 0 }) return (Parse(info).Version, info);
        var own = InfoOf(typeof(AppBuild).Assembly);
        return ("unknown", own is { Length: > 0 } ? own : "unknown");
    }

    /// <summary>"26.8.1+9e92e46" as its version and its commit. A commit written whole (the 40 characters the .NET
    /// build adds on the Android and iOS heads; the desktop head's build writes git's short one) is cut to its first
    /// 7, as GitHub shows a commit.</summary>
    internal static (string Version, string Git) Parse(string? info)
    {
        if (string.IsNullOrEmpty(info)) return ("", "");
        var parts = info.Split('+', 2);
        var git = parts.Length > 1 ? parts[1] : "";
        if (git.Length == 40 && git.All(Uri.IsHexDigit)) git = git[..7];
        return (parts[0], git);
    }

    /// <summary>Whether <paramref name="a"/> is one of the app's heads, by the simple name at the start of its full name
    /// ("AgOpenWeb.Desktop, Version=..."). Not by <c>GetName()</c>, which makes a new name for each assembly looked at:
    /// About's version is built into a broadcast to the screens, and that was some 600 bytes for every assembly loaded.</summary>
    private static bool IsHead(Assembly? a)
    {
        var full = a?.FullName;
        if (full == null) return false;
        foreach (var head in HeadNames)
            if (full.StartsWith(head, StringComparison.Ordinal) && (full.Length == head.Length || full[head.Length] == ','))
                return true;
        return false;
    }

    private static string? InfoOf(Assembly? a) =>
        a?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
}
