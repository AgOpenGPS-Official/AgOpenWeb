// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using System.Linq;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// The end of an AgOpenGPS field file's import (<see cref="FieldService.LoadField"/>): deleted once
/// what it held is in AgOpenWeb's own files. One that holds data the import did not read is set
/// aside beside it as <c>&lt;name&gt;.unread</c> instead: it is not imported again, and nothing of
/// the operator's is lost (#1391).
/// </summary>
internal static class AgOpenGpsFile
{
    public const string UnreadSuffix = ".unread";

    /// <summary>Delete the file, or set it aside when <paramref name="wasRead"/> is false and it holds data.</summary>
    public static void Retire(string fieldDirectory, string name, bool wasRead)
    {
        var path = Path.Combine(fieldDirectory, name);
        if (!File.Exists(path)) return;
        if (!wasRead && HoldsData(path)) SetAside(path);
        else File.Delete(path);
    }

    /// <summary>Rename the file to <c>&lt;name&gt;.unread</c> (<c>.unread2</c>, ... when there is one).</summary>
    public static void SetAside(string path)
    {
        var to = path + UnreadSuffix;
        for (int n = 2; File.Exists(to); n++) to = path + UnreadSuffix + n;
        File.Move(path, to);
    }

    // AgOpenGPS makes these files with the field, with a header and a zero at most. Every row of data
    // in them (a point, a line, a flag) has commas.
    private static bool HoldsData(string path) => File.ReadLines(path).Any(l => l.Contains(','));
}
