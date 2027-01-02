// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services;

/// <summary>
/// Logs GPS elevation data to elevation.csv in the field directory: one header row, then a row
/// per sample once the vehicle has moved more than 2.9 m (AgOpenGPS's sampling).
/// </summary>
public class ElevationLogService : IElevationLogService
{
    public const string FileName = "elevation.csv";
    private const string Header = "latitude,longitude,elevation,fixQuality,easting,northing,heading,roll";

    private const double MinDistanceMeters = 2.9;
    private const double MinDistanceSq = MinDistanceMeters * MinDistanceMeters;

    private readonly StringBuilder _buffer = new();
    private double _lastEasting = double.NaN;
    private double _lastNorthing = double.NaN;

    public bool IsEnabled { get; set; }

    public void LogPoint(double latitude, double longitude, double altitude,
        double antennaHeight, int fixQuality,
        double easting, double northing, double heading, double roll)
    {
        if (!IsEnabled) return;

        // Distance gate: only log when moved >2.9m
        if (!double.IsNaN(_lastEasting))
        {
            double dx = easting - _lastEasting;
            double dy = northing - _lastNorthing;
            if (dx * dx + dy * dy < MinDistanceSq)
                return;
        }

        _lastEasting = easting;
        _lastNorthing = northing;

        double elevation = altitude - antennaHeight;

        _buffer.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "{0:F7},{1:F7},{2:F3},{3},{4:F3},{5:F3},{6:F3},{7:F3}",
            latitude, longitude, elevation, fixQuality,
            easting, northing, heading, roll));
    }

    public void Flush(string fieldDirectory)
    {
        if (_buffer.Length == 0) return;
        AppendRows(fieldDirectory, _buffer.ToString());
        _buffer.Clear();
    }

    public void Clear()
    {
        _buffer.Clear();
        _lastEasting = double.NaN;
        _lastNorthing = double.NaN;
    }

    // Plain UTF-8: a byte-order mark shows up as junk before "latitude" in some CSV tools.
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static void AppendRows(string fieldDirectory, string rows)
    {
        var path = Path.Combine(fieldDirectory, FileName);
        if (!File.Exists(path))
            File.WriteAllText(path, Header + Environment.NewLine, Utf8);
        File.AppendAllText(path, rows, Utf8);
    }

    /// <summary>
    /// Import AgOpenGPS's Elevation.txt (field metadata lines, then a
    /// "Latitude,Longitude,Elevation,Quality,Easting,Northing,Heading,Roll" header and rows in
    /// that order) into elevation.csv, then delete it. The rows are known by their eight numbers, so
    /// a file without its header is read too. With a row that can't be read the file is set aside
    /// (<see cref="Fields.AgOpenGpsFile"/>), not deleted.
    /// </summary>
    public static void ImportAgOpenGpsFile(string fieldDirectory)
    {
        var path = Path.Combine(fieldDirectory, "Elevation.txt");
        if (!File.Exists(path))
            return;
        var rows = new StringBuilder();
        bool allRead = true, inRows = false;
        foreach (var line in File.ReadLines(path).Select(l => l.Trim()))
        {
            var fields = line.Split(',');
            bool numbers = fields.All(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
            if (numbers && fields.Length == 8)
            {
                rows.Append(line).Append(Environment.NewLine);
                inRows = true;
            }
            else if (line.StartsWith("Latitude,", StringComparison.OrdinalIgnoreCase))
                inRows = true;
            // Before the rows, the metadata: single values, the offsets and the start position (two
            // numbers). Among the rows, anything else is a row that can't be read, or was cut short.
            else if (inRows ? line.Length > 0 : fields.Length > 1 && !(numbers && fields.Length == 2))
                allRead = false;
        }
        if (rows.Length > 0)
            AppendRows(fieldDirectory, rows.ToString());
        Fields.AgOpenGpsFile.Retire(fieldDirectory, "Elevation.txt", allRead);
    }
}
