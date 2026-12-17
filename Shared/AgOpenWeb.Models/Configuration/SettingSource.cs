// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.Configuration;

/// <summary>A value the store refused: the setting, the value, why, and where it came from (a file, a
/// command; null for the app's own code).</summary>
public sealed record SettingRefusal(string Setting, string Name, string Value, string Reason, string? Source);

/// <summary>
/// Where the values being written now come from, so a refusal is reported where it can be acted on
/// (#1098):
/// <list type="bullet">
/// <item>a file (a profile, <c>appsettings.json</c>, an import, <see cref="File"/>): the refusals are
/// collected and the store raises <see cref="ConfigurationStore.FileSettingsRefused"/> once, at the
/// end, for the operator and the log;</item>
/// <item>a command (<c>config.set</c>, the steer wizard, <see cref="Command"/>): the refusals go back
/// to the sender (<see cref="Refused"/>);</item>
/// <item>no source, the app's own code: the log, and in a debug build (the tests) an exception, so
/// the test that does it fails.</item>
/// </list>
/// Every refusal is also raised as <see cref="ConfigurationStore.SettingRefused"/>, for the log. The
/// source follows the code that opened it (an async-local), so a write on another thread meanwhile
/// is not taken for the file's.
/// </summary>
public sealed class SettingSource : IDisposable
{
    private static readonly AsyncLocal<SettingSource?> CurrentSource = new();

    private readonly ConfigurationStore _store;
    private readonly SettingSource? _outer;
    private readonly bool _file;
    private readonly Action<IReadOnlyList<SettingRefusal>>? _onRefused;
    private bool _disposed;

    private SettingSource(ConfigurationStore store, string name, bool file, Action<IReadOnlyList<SettingRefusal>>? onRefused = null)
    {
        _store = store;
        Name = name;
        _file = file;
        _onRefused = onRefused;
        _outer = CurrentSource.Value;
        CurrentSource.Value = this;
    }

    /// <summary>The file or command, for the operator ("tool profile 'Sprayer'").</summary>
    public string Name { get; }

    /// <summary>What was refused while this source was open, in order.</summary>
    public List<SettingRefusal> Refused { get; } = new();

    /// <summary>Values read from a file: the operator is told once what was refused, when it is disposed.</summary>
    public static SettingSource File(ConfigurationStore store, string name) => new(store, name, file: true);

    /// <summary>Values a sender asked for: what was refused is in <see cref="Refused"/>, for the reply,
    /// and given to <paramref name="refused"/> when it is disposed.</summary>
    public static SettingSource Command(ConfigurationStore store, string name, Action<IReadOnlyList<SettingRefusal>>? refused = null) =>
        new(store, name, file: false, refused);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CurrentSource.Value = _outer;
        if (Refused.Count == 0) return;
        if (_file) _store.OnFileSettingsRefused(Name, Refused);
        else _onRefused?.Invoke(Refused);
    }

    internal static void Refuse(ConfigurationStore? store, SettingRule rule, double value, string why)
    {
        var source = CurrentSource.Value;
        if (source != null && store != null && source._store != store) source = null;
        var refusal = new SettingRefusal(rule.Path, rule.Name, SettingRules.Text(value), why, source?.Name);
        store?.OnSettingRefused(refusal);
        if (source != null)
        {
            source.Refused.Add(refusal);
            return;
        }
#if DEBUG
        // The app's own code wrote a value no setting takes: a bug to fix where it is written.
        throw new InvalidOperationException($"Setting refused: {rule.Path}: {why}");
#endif
    }
}
