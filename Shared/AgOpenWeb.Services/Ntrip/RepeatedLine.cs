// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services;

/// <summary>
/// Whether a log line that comes round on a timer or with every retry is written this time. A line that
/// says something new always is; one that says what the last one said is written once in
/// <see cref="Every"/>, so hours without a network cost a few lines and not the log: a bug report carries
/// its last 2000 lines, and the NTRIP lines were 6 in 10 of them (#1362).
/// <para>Not thread safe: each is asked from one place (the health timer, or under the session lock).</para>
/// </summary>
internal sealed class RepeatedLine
{
    private readonly int _every;
    private string? _said;
    private int _same;

    /// <param name="every">With nothing new, one line in this many.</param>
    public RepeatedLine(int every) => _every = every;

    public int Every => _every;

    /// <summary>How many times the line was left out since the last one written.</summary>
    public int LeftOut { get; private set; }

    /// <summary><paramref name="what"/> is what the line says, less the parts that change by themselves
    /// (an age, the wait before the next try).</summary>
    public bool Write(string what)
    {
        if (what != _said)
        {
            _said = what;
            _same = 0;
            LeftOut = 0;
            return true;
        }
        if (++_same % _every == 0)
        {
            LeftOut = 0;
            return true;
        }
        LeftOut++;
        return false;
    }

    /// <summary>The next line is written whatever it says (a new session).</summary>
    public void Forget()
    {
        _said = null;
        _same = 0;
        LeftOut = 0;
    }
}
