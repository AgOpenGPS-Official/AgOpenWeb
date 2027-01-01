// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Storage;
using System;
using System.IO;
using System.Text.Json;

namespace AgOpenWeb.Services
{
    /// <summary>
    /// Service for managing application settings persistence using JSON
    /// </summary>
    public class SettingsService : ISettingsService
    {
        private const string SettingsFileName = "appsettings.json";
        private readonly string _settingsDirectory;
        private readonly string _settingsFilePath;

        public AppSettings Settings { get; private set; }

        public LoadOutcome LastLoadStatus { get; private set; } = LoadOutcome.Missing;

        public DateTime? RecoveredBackupTime { get; private set; }

        public event EventHandler<AppSettings>? SettingsLoaded;
        public event EventHandler<AppSettings>? SettingsSaved;

        // The settings file is written off the caller's thread (#1245): the page's setting commands save on
        // the host loop, and on an SD card the write and its fsync can take a second, the loop doing nothing
        // else meanwhile (no frames, no commands, AutoSteer off included). The content is serialized on the
        // caller's thread, so the writer never reads Settings; a newer save replaces one still waiting.
        private readonly Fields.FieldFileWriter _writer = new();

        /// <inheritdoc/>
        public bool FlushWrites(TimeSpan timeout) => _writer.Flush(timeout);

        public SettingsService() : this(ResolveDefaultDirectory()) { }

        /// <summary>
        /// Test-friendly constructor. Tests should pass an isolated temp
        /// directory so they don't clobber the user's real
        /// <c>~/Documents/AgOpenWeb/appsettings.json</c>.
        /// </summary>
        public SettingsService(string settingsDirectory)
        {
            _settingsDirectory = settingsDirectory;
            _settingsFilePath = Path.Combine(_settingsDirectory, SettingsFileName);

            // Initialize with defaults
            Settings = new AppSettings();
        }

        private static string ResolveDefaultDirectory()
        {
            // Single resolver (AGOPENWEB_DATA env override → MyDocuments → …). NEVER the
            // CWD, which on the daemon is the program dir wiped on upgrade. See AppDataRoot.
            return AppDataRoot.Documents;
        }

        public bool Load()
        {
            _writer.Flush(TimeSpan.FromSeconds(10)); // the file as last saved
            // Use same options as Save to match camelCase property names and handle NaN/Infinity.
            // PreferredObjectCreationHandling = Populate ensures that properties missing from
            // the JSON file keep their C# default initializer values (e.g. FieldTextureVisible = true)
            // rather than being reset to CLR defaults (false for bool, 0 for int, etc.).
            var options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
                PreferredObjectCreationHandling = System.Text.Json.Serialization.JsonObjectCreationHandling.Populate
            };

            // Crash-safe load: a truncated/zero-length primary (the classic
            // power-loss-during-shutdown outcome) transparently recovers from
            // the .bak last-known-good copy instead of silently resetting to
            // defaults. The outcome is recorded so the UI can prompt the user.
            var result = AtomicJsonFile.Read<AppSettings>(_settingsFilePath, options);
            LastLoadStatus = result.Outcome;
            RecoveredBackupTime = result.BackupTimestamp;

            if (result.Outcome == LoadOutcome.Missing)
            {
                // First run - use defaults and set up fields directory.
                // (First-run / last-run tracking lives in PersistentAppState.)
                Settings = new AppSettings();
                InitializeFieldsDirectory();
                return false;
            }

            if (result.Loaded && result.Value != null)
            {
                Settings = result.Value;

                // Ensure fields directory is set and points to the current data root.
                // On iOS the app container path can change on reinstall; on the daemon the
                // AGOPENWEB_DATA root governs — either way reinit if the saved path is stale.
                var currentDocuments = AppDataRoot.Documents;
                var needsReinit = string.IsNullOrEmpty(Settings.FieldsDirectory) ||
                                  !Directory.Exists(Settings.FieldsDirectory);

                // Also reinit if the saved path is not under the current data root.
                if (!needsReinit && !string.IsNullOrEmpty(currentDocuments) &&
                    !Settings.FieldsDirectory.StartsWith(currentDocuments, StringComparison.OrdinalIgnoreCase))
                {
                    needsReinit = true;
                }

                if (needsReinit)
                {
                    InitializeFieldsDirectory();
                }

                SettingsLoaded?.Invoke(this, Settings);
                return true;
            }

            // CorruptNoBackup: the file existed but neither it nor a backup was
            // usable. Fall back to defaults (not a fresh install) and let the UI
            // inform the user via LastLoadStatus.
            Settings = new AppSettings();
            InitializeFieldsDirectory();
            return false;
        }

        /// <summary>
        /// Initialize fields directory to default location
        /// </summary>
        private void InitializeFieldsDirectory()
        {
            // Default to <data root>/AgOpenWeb/Fields (honors AGOPENWEB_DATA).
            Settings.FieldsDirectory = Path.Combine(AppDataRoot.Documents, "Fields");

            // Create the directory if it doesn't exist
            if (!Directory.Exists(Settings.FieldsDirectory))
            {
                Directory.CreateDirectory(Settings.FieldsDirectory);
            }
        }

        public bool Save()
        {
            try
            {
                // Ensure directory exists
                if (!Directory.Exists(_settingsDirectory))
                {
                    Directory.CreateDirectory(_settingsDirectory);
                }

                // Serialize with indentation for readability
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
                };

                // Atomic write: scratch file flushed to disk, then promoted over
                // the primary while rolling the prior good copy into .bak. A
                // crash mid-write can never leave a truncated primary. Serialized here, written by the writer.
                var json = AtomicJsonFile.SerializeChecked(_settingsFilePath, Settings, options);
                var path = _settingsFilePath;
                _writer.Write(path, () =>
                {
                    try { AtomicJsonFile.WriteAtomic(path, json); }
                    catch (Exception ex) { WriteSaveError(ex); }
                });

                SettingsSaved?.Invoke(this, Settings);
                return true;
            }
            catch (Exception ex)
            {
                WriteSaveError(ex);
                return false;
            }
        }

        // Write error to a debug file for diagnosis
        private void WriteSaveError(Exception ex)
        {
            try
            {
                var errorPath = Path.Combine(_settingsDirectory, "save_error.txt");
                File.WriteAllText(errorPath, $"Path: {_settingsFilePath}\nError: {ex.Message}\n{ex.StackTrace}");
            }
            catch { }
        }

        public void ResetToDefaults()
        {
            Settings = new AppSettings();
        }

        public string GetSettingsFilePath()
        {
            return _settingsFilePath;
        }
    }
}
