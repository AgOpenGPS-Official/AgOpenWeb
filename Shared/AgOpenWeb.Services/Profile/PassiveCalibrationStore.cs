// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Storage;
using System.Text.Json;
using Calibration = AgOpenWeb.Models.Configuration.SimulatorConfig.Calibration;

namespace AgOpenWeb.Services.Profile;

/// <summary>Host-only persistence. Keep calibration data out of exported equipment profiles.</summary>
public static class PassiveCalibrationStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string FileName(string directory) => Path.Combine(directory, "Calibrations", "passive.json");

    private static bool Valid(Calibration? c) => c is { Seconds: >= .1 and <= 5, Settings: { } s }
        && !string.IsNullOrWhiteSpace(s.Vehicle) && !string.IsNullOrWhiteSpace(s.Tool)
        && c.LeftDriftSeconds is 0 or (>= .1 and <= 5)
        && c.RightDriftSeconds is 0 or (>= .1 and <= 5);

    private static List<Calibration> Read(string directory, bool writing)
    {
        var result = AtomicJsonFile.Read<List<Calibration>>(FileName(directory), Options,
            rows => rows.All(Valid), quarantineOnFailure: false);
        if (writing && !result.Loaded && result.Outcome != LoadOutcome.Missing)
            throw new InvalidDataException("The calibration file is damaged. Restore it before saving.");
        return result.Value ?? new();
    }

    private static void Write(string directory, List<Calibration> rows)
    {
        string path = FileName(directory);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicJsonFile.WriteJson(path, rows, Options);
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Pair(Calibration c, string vehicle, string tool) =>
        Same(c.Settings.Vehicle, vehicle) && Same(c.Settings.Tool, tool);

    internal static void Load(string directory, ConfigurationStore store, Calibration? legacy)
    {
        var rows = Read(directory, false);
        var sim = store.Simulator;
        sim.LegacyCalibration = null;
        // The old tool file names the original tractor, even if another tractor opened it.
        if (legacy?.Settings is { } settings)
        {
            var imported = legacy with { Settings = settings with { Tool = store.ActiveToolProfileName } };
            if (Valid(imported) && !rows.Any(c => Pair(c, settings.Vehicle, store.ActiveToolProfileName)))
            {
                sim.LegacyCalibration = imported;
                rows.Add(imported);
            }
        }
        var saved = rows.Find(c => Pair(c, store.ActiveVehicleProfileName, store.ActiveToolProfileName));
        // Use the exact spelling selected by the host for the case-sensitive snapshot comparison.
        sim.SavedCalibration = saved == null ? null : saved with
        {
            Settings = saved.Settings with { Vehicle = store.ActiveVehicleProfileName, Tool = store.ActiveToolProfileName }
        };
    }

    internal static void Migrate(string directory, ConfigurationStore store)
    {
        if (store.Simulator.LegacyCalibration is not { } old) return;
        var rows = Read(directory, true);
        if (!rows.Any(c => Pair(c, old.Settings.Vehicle, old.Settings.Tool!)))
        {
            rows.Add(old);
            Write(directory, rows);
        }
        store.Simulator.LegacyCalibration = null;
    }

    public static void Save(string directory, ConfigurationStore store, Calibration value)
    {
        if (!Valid(value) || !value.Matches(store))
            throw new InvalidDataException("Calibration does not match the active equipment.");
        Migrate(directory, store);
        var rows = Read(directory, true);
        rows.RemoveAll(c => Pair(c, store.ActiveVehicleProfileName, store.ActiveToolProfileName));
        rows.Add(value);
        Write(directory, rows);
        store.Simulator.SavedCalibration = value;
    }

    internal static void ChangeProfile(string directory, ConfigurationStore store, bool vehicle,
        string oldName, string? newName)
    {
        Migrate(directory, store);
        var rows = Read(directory, false);
        bool Affected(Calibration c) => Same(vehicle ? c.Settings.Vehicle : c.Settings.Tool, oldName);
        if (!rows.Any(Affected)) return;
        var moved = rows.Where(Affected).ToList();
        rows.RemoveAll(Affected);
        if (newName != null)
        {
            foreach (var c in moved)
            {
                var s = vehicle ? c.Settings with { Vehicle = newName } : c.Settings with { Tool = newName };
                rows.RemoveAll(other => Pair(other, s.Vehicle, s.Tool!));
                rows.Add(c with { Settings = s });
            }
        }
        Write(directory, rows);
        var active = store.Simulator.SavedCalibration;
        if (active != null && Affected(active))
            store.Simulator.SavedCalibration = newName == null ? null : rows.Find(c => Pair(c,
                vehicle ? newName : active.Settings.Vehicle, vehicle ? active.Settings.Tool! : newName));
    }
}
