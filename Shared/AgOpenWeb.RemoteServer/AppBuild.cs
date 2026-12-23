// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AgOpenWeb.RemoteServer;

/// <summary>
/// The app's version and commit for About, from the head's own assembly (its <c>AssemblyInformationalVersion</c>,
/// "26.x.y+&lt;commit&gt;"). The desktop head is the process's entry assembly. An Android app has no managed
/// <c>Main</c>, so it has no entry assembly, and About showed "Version" with nothing after it: the head is then the one
/// of the app's heads that is loaded, found by its name.
/// </summary>
internal static class AppBuild
{
    /// <summary>The heads' assembly names (the projects in <c>Platforms/</c>).</summary>
    internal static readonly string[] HeadNames = { "AgOpenWeb.Desktop", "AgOpenWeb.Android", "AgOpenWeb.iOS" };

    /// <summary>The version and commit of the app running.</summary>
    public static (string Version, string Git) Read() =>
        Of(Assembly.GetEntryAssembly(), AppDomain.CurrentDomain.GetAssemblies());

    /// <summary>The version and commit of <paramref name="entry"/>, or with none, of the first head among
    /// <paramref name="loaded"/>; empty when neither gives one.</summary>
    internal static (string Version, string Git) Of(Assembly? entry, IEnumerable<Assembly> loaded)
    {
        var head = entry ?? loaded.FirstOrDefault(a => HeadNames.Contains(a.GetName().Name, StringComparer.Ordinal));
        return Parse(head?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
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
}
