// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Coverage;

/// <summary>
/// The direction markers of a job's worked area (#1304): as AgOpenGPS, a mark now and then along
/// each painted strip that points the way it was driven. A strip is a run of sections side by
/// side that paint together (AgOpenGPS paints such a run as one strip, from its first section's
/// left end to its last one's right end, and marks that: a tool of eleven 1 m sections gets one
/// mark 11 m wide, not eleven specks); with a colour for each section, each section is a strip of
/// its own, as there. When the run changes (a section goes off or comes on) its strips start again.
/// AgOpenGPS puts a mark in each patch of a strip (62 steps of a metre or more, the mark at step
/// 19, none in a patch under 21 steps); here a strip gets its first after <see cref="FirstAfter"/>
/// metres and one every <see cref="Every"/> metres from there, so a short dab of paint has none.
///
/// The way driven is taken from where the strip's middle went (so a strip painted backing up
/// points backwards), over at least <see cref="Step"/> metres: the 100 Hz tick moves it a few
/// centimetres at a time.
///
/// Threads: no lock of its own. It belongs to <see cref="CoverageMapService"/>, which calls
/// every member under its coverage lock (the 100 Hz control tick paints; the broadcaster and the
/// save read).
/// </summary>
internal sealed class DirectionMarks
{
    public const double FirstAfter = 20.0, Every = 60.0, Step = 1.0;
    /// <summary>No more marks are made past this many: 5 MB of them, more than any field's.</summary>
    public const int Most = 250_000;
    public const string FileName = "directions.csv";
    private const string Header = "easting,northing,heading,width,color";

    // A strip being painted: the sections First..Last.
    private sealed class Strip
    {
        public int First, Last;
        public double E, N;      // the strip's middle where it was last measured
        public double ToNext;    // metres still to paint before the next mark
        public long Tick;        // the tick it was last painted in
    }

    private readonly Func<int, uint> _colourOf;       // a section's paint, 0xRRGGBB
    private readonly Func<bool> _eachSectionAlone;    // a colour for each section: no runs
    private readonly List<Strip> _strips = new();
    private readonly List<DirectionMark> _marks = new();

    // What was painted in the tick that is not closed yet, by section.
    private bool[] _painted = new bool[16];
    private double[] _edges = new double[16 * 4];     // left E, left N, right E, right N
    private int _highest = -1;                        // the highest section painted in it
    private long _tick;

    public DirectionMarks(Func<int, uint> colourOf, Func<bool> eachSectionAlone)
    {
        _colourOf = colourOf;
        _eachSectionAlone = eachSectionAlone;
    }

    public int Count => _marks.Count;

    /// <summary>Raised each time the marks stop being the ones before with more added: cleared or loaded.</summary>
    public int Generation { get; private set; }

    /// <summary>True when the marks differ from the file last written or read.</summary>
    public bool Unsaved { get; set; }

    /// <summary>The strips that are being painted start again from where they are (the paint was cleared).</summary>
    public void RestartStrips()
    {
        _strips.Clear();
        Array.Clear(_painted);
        _highest = -1;
    }

    /// <summary>
    /// Section <paramref name="zone"/> painted up to these edges in this tick. A section painted a
    /// second time is the next tick's (a caller that never says <see cref="EndTick"/>).
    /// </summary>
    public void Painted(int zone, double leftE, double leftN, double rightE, double rightN)
    {
        if (zone < 0) return;
        if (zone < _painted.Length && _painted[zone])
            EndTick();
        if (zone >= _painted.Length)
        {
            int size = Math.Max(zone + 1, _painted.Length * 2);
            Array.Resize(ref _painted, size);
            Array.Resize(ref _edges, size * 4);
        }
        _painted[zone] = true;
        int k = zone * 4;
        _edges[k] = leftE; _edges[k + 1] = leftN; _edges[k + 2] = rightE; _edges[k + 3] = rightN;
        if (zone > _highest) _highest = zone;
    }

    /// <summary>
    /// Section <paramref name="zone"/> starts or stops painting: a strip it is part of ends here
    /// (the section may paint again somewhere else before a tick without it is seen).
    /// </summary>
    public void StartsOrStops(int zone)
    {
        if (_highest >= 0)
            EndTick();
        for (int i = _strips.Count - 1; i >= 0; i--)
            if (_strips[i].First <= zone && zone <= _strips[i].Last) _strips.RemoveAt(i);
    }

    /// <summary>The tick's painting is all in: its runs of sections are measured, and marked where one is due.</summary>
    public void EndTick()
    {
        if (_highest < 0)
        {
            _strips.Clear();   // nothing painted: every strip has ended
            return;
        }
        _tick++;
        bool alone = _eachSectionAlone();
        for (int first = 0; first <= _highest; first++)
        {
            if (!_painted[first]) continue;
            int last = first;
            while (!alone && last < _highest && _painted[last + 1]) last++;
            Measure(first, last);
            first = last;
        }
        // A strip not painted in this tick has ended: the same sections painting again start a new one.
        for (int i = _strips.Count - 1; i >= 0; i--)
            if (_strips[i].Tick != _tick) _strips.RemoveAt(i);
        Array.Clear(_painted, 0, _highest + 1);
        _highest = -1;
    }

    private void Measure(int first, int last)
    {
        double leftE = _edges[first * 4], leftN = _edges[first * 4 + 1];
        double rightE = _edges[last * 4 + 2], rightN = _edges[last * 4 + 3];
        double midE = (leftE + rightE) * 0.5, midN = (leftN + rightN) * 0.5;
        Strip? s = null;
        foreach (var known in _strips)
            if (known.First == first && known.Last == last) { s = known; break; }
        if (s == null)
        {
            _strips.Add(new Strip { First = first, Last = last, E = midE, N = midN, ToNext = FirstAfter, Tick = _tick });
            return;
        }
        s.Tick = _tick;
        double dE = midE - s.E, dN = midN - s.N, d2 = dE * dE + dN * dN;
        if (d2 < Step * Step)
            return;
        s.E = midE;
        s.N = midN;
        s.ToNext -= Math.Sqrt(d2);
        if (s.ToNext > 0)
            return;
        s.ToNext += Every;   // from where it was due, so the steps' overshoot does not add up
        double width = Math.Sqrt((rightE - leftE) * (rightE - leftE) + (rightN - leftN) * (rightN - leftN));
        if (_marks.Count >= Most || !(width > 0))
            return;
        _marks.Add(new DirectionMark((float)midE, (float)midN, (float)Math.Atan2(dE, dN), (float)width,
            _colourOf(first) & 0xFFFFFF));
        Unsaved = true;
    }

    /// <summary>No marks (the worked area was cleared). The strips being painted go on.</summary>
    public void Clear()
    {
        if (_marks.Count > 0)
            Unsaved = true;
        _marks.Clear();
        RestartStrips();
        Generation++;
    }

    /// <summary>The marks from <paramref name="from"/> on, copied.</summary>
    public DirectionMark[] From(int from)
    {
        if (from < 0) from = 0;
        if (from >= _marks.Count)
            return Array.Empty<DirectionMark>();
        var copy = new DirectionMark[_marks.Count - from];
        _marks.CopyTo(from, copy, 0, copy.Length);
        return copy;
    }

    /// <summary>These marks in place of the ones held (a job's, read from its file).</summary>
    public void Replace(IReadOnlyList<DirectionMark> marks)
    {
        _marks.Clear();
        _marks.AddRange(marks);
        RestartStrips();
        Generation++;
        Unsaved = false;
    }

    // ---- the file: coverage/directions.csv ----

    public static string PathIn(string coverageDirectory) => Path.Combine(coverageDirectory, FileName);

    /// <summary>Writes the file whole, or removes it when there are no marks.</summary>
    public static void Write(string coverageDirectory, DirectionMark[] marks)
    {
        string path = PathIn(coverageDirectory);
        if (marks.Length == 0)
        {
            foreach (var p in new[] { path, path + ".bak" })
                if (File.Exists(p)) File.Delete(p);
            return;
        }
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder(marks.Length * 40 + Header.Length + 1);
        text.Append(Header).Append('\n');
        foreach (var m in marks)
            text.Append(m.Easting.ToString("0.00", inv)).Append(',')
                .Append(m.Northing.ToString("0.00", inv)).Append(',')
                .Append(m.Heading.ToString("0.0000", inv)).Append(',')
                .Append(m.Width.ToString("0.00", inv)).Append(',')
                .Append(m.Rgb.ToString("X6", inv)).Append('\n');
        AtomicJsonFile.WriteAtomic(path, text.ToString());
    }

    /// <summary>
    /// Reads the file. A row that does not read is left out (a mark lost, not the job); no file
    /// is no marks.
    /// </summary>
    public static List<DirectionMark> Read(string coverageDirectory)
    {
        var marks = new List<DirectionMark>();
        string path = PathIn(coverageDirectory);
        if (!File.Exists(path))
            return marks;
        var inv = CultureInfo.InvariantCulture;
        const NumberStyles num = NumberStyles.Float;
        foreach (var line in AtomicJsonFile.ReadAllText(path).Split('\n'))
        {
            var f = line.Trim().Split(',');
            if (f.Length < 5 || marks.Count >= Most)
                continue;
            if (float.TryParse(f[0], num, inv, out float e) && float.TryParse(f[1], num, inv, out float n)
                && float.TryParse(f[2], num, inv, out float h) && float.TryParse(f[3], num, inv, out float w)
                && uint.TryParse(f[4], NumberStyles.HexNumber, inv, out uint rgb)
                && float.IsFinite(e) && float.IsFinite(n) && float.IsFinite(h) && float.IsFinite(w) && w > 0)
                marks.Add(new DirectionMark(e, n, h, w, rgb & 0xFFFFFF));
        }
        return marks;
    }
}
