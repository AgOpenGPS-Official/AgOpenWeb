// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services
{
    /// <summary>
    /// Service for loading and saving track lines (AB lines and curves) to TrackLines.txt.
    /// Format matches AgOpenGPS WinForms for field compatibility.
    /// </summary>
    public static class TrackFilesService
    {
        public const string FileName = "TrackLines.txt";
        private const string Header = "$TrackLines";

        /// <summary>
        /// Map legacy TrackMode (file format) to TrackType (runtime model).
        /// </summary>
        private static TrackType MapTrackMode(TrackMode mode) => mode switch
        {
            TrackMode.AB => TrackType.ABLine,
            TrackMode.Curve => TrackType.Curve,
            TrackMode.BndTrackOuter => TrackType.BoundaryOuter,
            TrackMode.BndTrackInner => TrackType.BoundaryInner,
            TrackMode.BndCurve => TrackType.BoundaryCurve,
            TrackMode.WaterPivot => TrackType.WaterPivot,
            TrackMode.RecordedPath => TrackType.RecordedPath,
            TrackMode.Contour => TrackType.Contour,
            _ => TrackType.ABLine
        };

        /// <summary>
        /// Map TrackType (runtime model) to legacy TrackMode (file format).
        /// </summary>
        private static TrackMode MapTrackType(TrackType type) => type switch
        {
            TrackType.ABLine => TrackMode.AB,
            TrackType.Curve => TrackMode.Curve,
            TrackType.BoundaryOuter => TrackMode.BndTrackOuter,
            TrackType.BoundaryInner => TrackMode.BndTrackInner,
            TrackType.BoundaryCurve => TrackMode.BndCurve,
            TrackType.WaterPivot => TrackMode.WaterPivot,
            TrackType.RecordedPath => TrackMode.RecordedPath,
            TrackType.Contour => TrackMode.Contour,
            _ => TrackMode.AB
        };

        /// <summary>
        /// Load tracks from TrackLines.txt file as unified Track objects.
        /// </summary>
        /// <param name="fieldDirectory">Path to the field directory</param>
        /// <returns>List of Track objects</returns>
        public static List<TrackModel> Load(string fieldDirectory)
        {
            if (string.IsNullOrWhiteSpace(fieldDirectory))
                throw new ArgumentNullException(nameof(fieldDirectory));

            var result = new List<TrackModel>();
            var path = Path.Combine(fieldDirectory, FileName);

            if (!File.Exists(path))
                return result;

            using (var reader = new StreamReader(path))
            {
                // Require header
                var header = reader.ReadLine();
                if (header == null || !header.TrimStart().StartsWith("$", StringComparison.Ordinal))
                    throw new InvalidDataException("TrackLines.txt missing $ header.");

                // Twol writes the same layout plus two lines per track (inner/outer flag and
                // half tool width) under a $TwolTracks header (AgOpenGPS a7bf2cbeb, c34526efc).
                bool isTwolTrackFile = header.Trim() == "$TwolTracks";

                while (!reader.EndOfStream)
                {
                    // --- Name ---
                    var name = reader.ReadLine();
                    if (name == null) break;
                    name = name.Trim();
                    if (name.Length == 0) continue;

                    // --- Heading (in radians) ---
                    var headingLine = reader.ReadLine();
                    if (headingLine == null) throw new InvalidDataException("Unexpected EOF after track name.");
                    var headingRadians = double.Parse(headingLine.Trim(), CultureInfo.InvariantCulture);

                    // --- A point (easting,northing) ---
                    var aLine = reader.ReadLine();
                    if (aLine == null) throw new InvalidDataException("Unexpected EOF reading point A.");
                    var aParts = aLine.Split(',');
                    var aEasting = double.Parse(aParts[0], CultureInfo.InvariantCulture);
                    var aNorthing = double.Parse(aParts[1], CultureInfo.InvariantCulture);

                    // --- B point (easting,northing) ---
                    var bLine = reader.ReadLine();
                    if (bLine == null) throw new InvalidDataException("Unexpected EOF reading point B.");
                    var bParts = bLine.Split(',');
                    var bEasting = double.Parse(bParts[0], CultureInfo.InvariantCulture);
                    var bNorthing = double.Parse(bParts[1], CultureInfo.InvariantCulture);

                    // --- Nudge ---
                    var nudgeLine = reader.ReadLine();
                    if (nudgeLine == null) throw new InvalidDataException("Unexpected EOF reading nudge.");
                    var nudgeDistance = double.Parse(nudgeLine.Trim(), CultureInfo.InvariantCulture);

                    // --- Mode ---
                    var modeLine = reader.ReadLine();
                    if (modeLine == null) throw new InvalidDataException("Unexpected EOF reading mode.");
                    var modeInt = int.Parse(modeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
                    var mode = (TrackMode)modeInt;

                    // --- Visibility ---
                    var visLine = reader.ReadLine();
                    if (visLine == null) throw new InvalidDataException("Unexpected EOF reading visibility.");
                    var isVisible = bool.Parse(visLine.Trim());

                    // --- Curve count ---
                    var countLine = reader.ReadLine();
                    if (countLine == null) throw new InvalidDataException("Unexpected EOF reading curve count.");
                    var curveCount = int.Parse(countLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);

                    // --- Curve points ---
                    var curvePoints = new List<Vec3>();
                    for (int i = 0; i < curveCount; i++)
                    {
                        var line = reader.ReadLine();
                        if (line == null) throw new InvalidDataException("Unexpected EOF in curve points.");
                        var parts = line.Split(',');
                        var easting = double.Parse(parts[0], CultureInfo.InvariantCulture);
                        var northing = double.Parse(parts[1], CultureInfo.InvariantCulture);
                        var pointHeading = double.Parse(parts[2], CultureInfo.InvariantCulture);
                        curvePoints.Add(new Vec3(easting, northing, pointHeading));
                    }

                    if (isTwolTrackFile)
                    {
                        reader.ReadLine(); // inner/outer flag
                        reader.ReadLine(); // half tool width
                    }

                    // Build Track directly from file fields
                    var track = new TrackModel
                    {
                        Name = name,
                        Type = MapTrackMode(mode),
                        IsVisible = isVisible,
                        NudgeDistance = nudgeDistance,
                        IsClosed = mode == TrackMode.WaterPivot
                    };

                    // Use curve points if available, otherwise use A/B points. A water pivot has
                    // only its centre (A); the field load makes its circle, which needs the tool.
                    if (mode == TrackMode.WaterPivot && curvePoints.Count == 0)
                    {
                        track.Points = new List<Vec3> { new(aEasting, aNorthing, 0), new(aEasting, aNorthing, 0) };
                    }
                    else if (curvePoints.Count > 0)
                    {
                        track.Points = new List<Vec3>(curvePoints);
                        // AgOpenGPS keeps the A and the B picked beside the curve, which it runs on past them
                        if (!track.IsClosed) track.PlacedAt(new Vec3(aEasting, aNorthing, 0), new Vec3(bEasting, bNorthing, 0));
                    }
                    else
                    {
                        // AgOpenGPS's A+ line puts B 1 m from A: moved out along the
                        // line's heading, or AgOpenWeb has no pass on it.
                        track.Points = TrackModel.LengthenShortABLine(new List<Vec3>
                        {
                            new Vec3(aEasting, aNorthing, headingRadians),
                            new Vec3(bEasting, bNorthing, headingRadians)
                        }, headingRadians);
                    }

                    result.Add(track);
                }
            }

            return result;
        }

        /// <summary>
        /// Save tracks to TrackLines.txt file. Overwrites existing file.
        /// </summary>
        /// <param name="fieldDirectory">Path to the field directory</param>
        /// <param name="tracks">List of Track objects to save</param>
        // AgOpenWeb never writes AgOpenGPS files: they are imported into field.geojson once and
        // deleted (FieldService.LoadField). Internal so tests can build AgOpenGPS fixtures.
        internal static void Save(string fieldDirectory, IReadOnlyList<TrackModel> tracks)
        {
            if (string.IsNullOrWhiteSpace(fieldDirectory))
                throw new ArgumentNullException(nameof(fieldDirectory));

            var filename = Path.Combine(fieldDirectory, FileName);

            using (var writer = new StreamWriter(filename, false))
            {
                writer.WriteLine(Header);

                if (tracks == null || tracks.Count == 0)
                    return;

                foreach (var track in tracks)
                {
                    // Name
                    writer.WriteLine(track.Name ?? string.Empty);

                    // Heading in radians (Track.Heading already returns radians)
                    writer.WriteLine(track.Heading.ToString(CultureInfo.InvariantCulture));

                    // Point A (easting,northing) - first point
                    if (track.Points.Count >= 2)
                    {
                        writer.WriteLine($"{FormatDouble(track.Points[0].Easting, 3)},{FormatDouble(track.Points[0].Northing, 3)}");
                        writer.WriteLine($"{FormatDouble(track.Points[^1].Easting, 3)},{FormatDouble(track.Points[^1].Northing, 3)}");
                    }
                    else
                    {
                        writer.WriteLine("0.000,0.000");
                        writer.WriteLine("0.000,0.000");
                    }

                    // Nudge distance
                    writer.WriteLine(track.NudgeDistance.ToString(CultureInfo.InvariantCulture));

                    // Mode (as integer, mapped from TrackType)
                    writer.WriteLine(((int)MapTrackType(track.Type)).ToString(CultureInfo.InvariantCulture));

                    // Visibility
                    writer.WriteLine(track.IsVisible.ToString());

                    // Curve points - for non-AB-line tracks, store all points
                    if (track.Points.Count > 2 || track.Type != TrackType.ABLine)
                    {
                        writer.WriteLine(track.Points.Count.ToString(CultureInfo.InvariantCulture));
                        foreach (var p in track.Points)
                        {
                            writer.WriteLine($"{FormatDouble(p.Easting, 3)},{FormatDouble(p.Northing, 3)},{FormatDouble(p.Heading, 5)}");
                        }
                    }
                    else
                    {
                        writer.WriteLine("0");
                    }
                }
            }
        }

        /// <summary>
        /// Check if a TrackLines.txt file exists in the field directory
        /// </summary>
        /// <summary>File name of AgOpenGPS's older AB-line file (one line per AB line).</summary>
        public const string AbLinesFileName = "ABLines.txt";

        /// <summary>
        /// Read AgOpenGPS's older ABLines.txt: <c>name,headingDeg,eastingA,northingA[,eastingB,northingB]</c>
        /// per line. Without a point B, B is 100 m from A along the heading.
        /// </summary>
        public static List<TrackModel> LoadAbLines(string fieldDirectory)
        {
            var result = new List<TrackModel>();
            var path = Path.Combine(fieldDirectory, AbLinesFileName);
            if (!File.Exists(path))
                return result;
            var inv = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadAllLines(path))
            {
                var parts = line.Split(',');
                if (parts.Length < 4 ||
                    !double.TryParse(parts[1], NumberStyles.Any, inv, out var heading) ||
                    !double.TryParse(parts[2], NumberStyles.Any, inv, out var eastingA) ||
                    !double.TryParse(parts[3], NumberStyles.Any, inv, out var northingA))
                    continue;
                double headingRad = heading * Math.PI / 180.0;
                if (parts.Length < 6 ||
                    !double.TryParse(parts[4], NumberStyles.Any, inv, out var eastingB) ||
                    !double.TryParse(parts[5], NumberStyles.Any, inv, out var northingB))
                {
                    eastingB = eastingA + Math.Sin(headingRad) * 100.0;
                    northingB = northingA + Math.Cos(headingRad) * 100.0;
                }
                var abLine = TrackModel.FromABLine(parts[0],
                    new Vec3(eastingA, northingA, headingRad),
                    new Vec3(eastingB, northingB, headingRad));
                abLine.Points = TrackModel.LengthenShortABLine(abLine.Points, headingRad);
                result.Add(abLine);
            }
            return result;
        }


        private static string FormatDouble(double value, int decimalPlaces)
        {
            return value.ToString($"F{decimalPlaces}", CultureInfo.InvariantCulture);
        }
    }
}
