// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;

namespace AgOpenWeb.RemoteWiring;

/// <summary>
/// How long an app that is closing waits for its host: until the open field, the settings and the
/// state are saved, as long as that save may take, and only a moment for what comes after it (#1397:
/// the window waited 5 s for a save that was allowed 15, and the app quit in the middle of it).
/// Thread: <see cref="Done"/> from the stopping host's, <see cref="WaitToClose"/> from the one that closes.
/// </summary>
public sealed class ExitSave
{
    /// <summary>The open field: its worked area, job, tracks and the profiles.</summary>
    public static readonly TimeSpan FieldLimit = TimeSpan.FromSeconds(20);
    /// <summary>The settings written in the background.</summary>
    public static readonly TimeSpan SettingsLimit = TimeSpan.FromSeconds(5);
    /// <summary>The whole save: the two above, and what is written between them.</summary>
    public static readonly TimeSpan SaveLimit = TimeSpan.FromSeconds(30);
    /// <summary>The web server and the services, once all is saved.</summary>
    public static readonly TimeSpan RestLimit = TimeSpan.FromSeconds(5);

    private readonly TaskCompletionSource _saved = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>All is saved; what is left of the stop may be cut off.</summary>
    public void Done() => _saved.TrySetResult();

    /// <summary>Waits for the save, then a moment for the rest of <paramref name="stop"/>. True when it all ended.</summary>
    public bool WaitToClose(Task stop) => WaitToClose(stop, SaveLimit, RestLimit);

    internal bool WaitToClose(Task stop, TimeSpan saveLimit, TimeSpan restLimit)
    {
        Task.WhenAny(_saved.Task, stop).Wait(saveLimit);
        return Task.WhenAny(stop).Wait(restLimit);
    }
}
