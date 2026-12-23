// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services;

/// <summary>
/// Says what the <see cref="ConfigurationStore"/> refused (#1098). Every refusal goes to the log
/// (<c>[Settings]</c>); the values a file gave (a profile, <c>appsettings.json</c>, an AgOpenGPS
/// import) are told to the operator once, one notice per file, naming each setting, the value and
/// the file. A notice raised before anyone listens (a profile read at startup, before the web
/// server) waits for the first listener (<see cref="Tell"/>). A command's refusals go back to its
/// sender (<see cref="SettingSource.Command"/>), not here.
/// <para>Thread: the store raises its events on the thread that wrote it (the host loop, for every
/// file read and command). The notices not yet told are under a lock, so the listener may be
/// attached from any thread.</para>
/// </summary>
public sealed class SettingRefusalReporter
{
    /// <summary>The most refusals one notice names; the rest are in the log.</summary>
    private const int MostNamed = 3;

    private readonly ILogger<SettingRefusalReporter> _logger;
    private readonly object _lock = new();
    private readonly List<string> _untold = new();
    private Action<string>? _tell;

    public SettingRefusalReporter(ConfigurationStore store, ILogger<SettingRefusalReporter> logger)
    {
        _logger = logger;
        store.SettingRefused += OnRefused;
        store.FileSettingsRefused += OnFileRefused;
    }

    /// <summary>
    /// Where the operator's notices go (the web server's toast). The ones raised before are told
    /// now, in order.
    /// </summary>
    public void Tell(Action<string> tell)
    {
        List<string> untold;
        lock (_lock)
        {
            _tell = tell;
            untold = new List<string>(_untold);
            _untold.Clear();
        }
        foreach (var notice in untold) tell(notice);
    }

    /// <summary>The notice for a file's refusals, as the operator reads it.</summary>
    public static string Notice(string source, IReadOnlyList<SettingRefusal> refused)
    {
        var named = refused.Take(MostNamed).Select(r => r.Reason);
        string more = refused.Count > MostNamed ? $"; and {refused.Count - MostNamed} more (see the log)" : "";
        string kept = refused.Count == 1 ? "This setting keeps the value it had" : "These settings keep the values they had";
        return $"{source}: {string.Join("; ", named)}{more}. {kept}.";
    }

    private void OnRefused(SettingRefusal r) =>
        _logger.LogWarning("[Settings] Refused {Setting} = {Value} from {Source}: {Reason}",
            r.Setting, r.Value, r.Source ?? "the app", r.Reason);

    private void OnFileRefused(string source, IReadOnlyList<SettingRefusal> refused)
    {
        string notice = Notice(source, refused);
        Action<string>? tell;
        lock (_lock)
        {
            tell = _tell;
            if (tell == null) _untold.Add(notice);
        }
        tell?.Invoke(notice);
    }
}
