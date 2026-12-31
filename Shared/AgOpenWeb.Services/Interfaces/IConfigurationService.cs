// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>
/// Service for managing the unified configuration store.
/// Provides profile and app settings management with persistence.
/// Bridges to existing VehicleProfileService for AgOpenGPS XML compatibility.
/// </summary>
public interface IConfigurationService
{
    /// <summary>
    /// Gets the central configuration store
    /// </summary>
    ConfigurationStore Store { get; }

    /// <summary>
    /// Gets the directory where vehicle profiles are stored
    /// </summary>
    string ProfilesDirectory { get; }

    /// <summary>
    /// Gets the directory where tool profiles are stored (#346).
    /// </summary>
    string ToolsDirectory { get; }

    #region Profile Management

    /// <summary>
    /// Gets a list of available vehicle profile names.
    /// </summary>
    IReadOnlyList<string> GetAvailableProfiles();

    /// <summary>
    /// Gets a list of available tool profile names (#346).
    /// </summary>
    IReadOnlyList<string> GetAvailableToolProfiles();

    /// <summary>
    /// A short multi-line summary of a vehicle profile (type, wheelbase, antenna, …)
    /// for the picker preview. The active profile reads the live store; others read
    /// their file side-effect-free. Used by the picker VM and the web-UI projector.
    /// </summary>
    string GetVehicleProfilePreview(string name);

    /// <summary>Tool-profile counterpart of <see cref="GetVehicleProfilePreview"/>.</summary>
    string GetToolProfilePreview(string name);

    /// <summary>
    /// Loads a vehicle profile and a tool profile by name (#346 split).
    /// Transparently recovers from each file's <c>.bak</c> last-known-good copy
    /// when the primary is damaged; <see cref="LastRecovery"/> reports whether
    /// a recovery occurred.
    /// </summary>
    bool LoadProfiles(string vehicleName, string toolName);

    /// <summary>
    /// Read-only corruption probe of a vehicle+tool pair (no store mutation, no
    /// quarantine). The picker calls this to decide whether to prompt the user
    /// before committing to a switch.
    /// </summary>
    ProfileLoadProbe ProbeProfiles(string vehicleName, string toolName);

    /// <summary>
    /// "New from defaults" in the start-up prompt: what <paramref name="damaged"/> says was damaged goes to its factory
    /// defaults and the pair in use is saved. The AutoSteer settings alone damaged leave the vehicle and the tool as
    /// they are.
    /// </summary>
    void ResetDamagedToDefaults(ProfileLoadProbe damaged);

    /// <summary>
    /// Recovery summary from the most recent <see cref="LoadProfiles"/>, or
    /// <c>null</c> if nothing was damaged.
    /// </summary>
    ProfileLoadProbe? LastRecovery { get; }

    /// <summary>
    /// Saves the current ConfigurationStore to a vehicle profile and a
    /// tool profile (#346 split).
    /// </summary>
    void SaveProfiles(string vehicleName, string toolName);

    /// <summary>
    /// Saves the live settings under these names and makes them the active pair, so the
    /// next changes and saves go to them ("New" in the picker: save as). The profiles in
    /// use before keep what they last saved.
    /// </summary>
    void SaveProfilesAs(string vehicleName, string toolName);

    /// <summary>
    /// Saves the AutoSteer Display tab's settings (line width, nudge, next guidance, cm per
    /// pixel, the guidance bar) into the active vehicle's AutoSteer file at once, leaving the
    /// steering settings there as they were: those wait for Send+Save (#479).
    /// </summary>
    void SaveAutoSteerDisplaySettings();

    /// <summary>
    /// Creates a new profile with default values
    /// </summary>
    /// <param name="name">Profile name</param>
    void CreateProfile(string name);

    /// <summary>Create (or reset) only the vehicle or only the tool profile (#111).</summary>
    void CreateProfile(string name, bool vehicle, bool tool);

    /// <summary>
    /// Deletes a profile (vehicle JSON, paired tool JSON if any, legacy XML, AutoSteer sidecar).
    /// </summary>
    bool DeleteProfile(string name);

    /// <summary>
    /// Renames the vehicle profile. Updates the active pointer if the
    /// renamed profile is the active one. Returns false on collision /
    /// missing source.
    /// </summary>
    bool RenameVehicleProfile(string oldName, string newName);

    /// <summary>
    /// Renames the tool profile (see RenameVehicleProfile).
    /// </summary>
    bool RenameToolProfile(string oldName, string newName);

    /// <summary>
    /// Deletes a vehicle profile. Returns false if the profile is active.
    /// </summary>
    bool DeleteVehicleProfile(string name);

    /// <summary>
    /// Deletes a tool profile. Returns false if the profile is active.
    /// </summary>
    bool DeleteToolProfile(string name);

    /// <summary>
    /// Reloads the current profile, discarding unsaved changes
    /// </summary>
    void ReloadCurrentProfile();

    /// <summary>
    /// One-time v1 → v2 split migration of any pre-#346 combined profiles.
    /// No-op if Tools/ is non-empty.
    /// </summary>
    bool MigrateV1ProfilesIfNeeded();

    /// <summary>
    /// One-way import of AgOpenGPS 6.8.2+ profiles copied into the data folder
    /// (<c>VehicleProfiles</c>, <c>ToolProfiles</c>, <c>Environment</c>): each becomes an
    /// AgOpenWeb vehicle or tool profile unless one of that name exists, and the copied file is
    /// deleted. On a first start the newest pair becomes the one in use. Run after
    /// <see cref="MigrateV1ProfilesIfNeeded"/>.
    /// </summary>
    AgOpenGpsImport ImportAgOpenGpsProfiles();

    #endregion

    #region App Settings Management

    /// <summary>
    /// Loads application settings (window position, NTRIP, etc.)
    /// </summary>
    void LoadAppSettings();

    /// <summary>
    /// Saves application settings
    /// </summary>
    void SaveAppSettings();

    /// <summary>
    /// Reconcile <see cref="AppSettings.IsMetric"/> with the value a
    /// vehicle profile just wrote into the store. One-shot migration on
    /// first call; thereafter AppSettings is authoritative and the
    /// profile's value is overridden.
    /// </summary>
    void ReconcileIsMetricAfterProfileLoad();

    #endregion

    #region Events

    /// <summary>
    /// Raised when a profile is loaded
    /// </summary>
    event EventHandler<string>? ProfileLoaded;

    /// <summary>
    /// Raised when a profile is saved
    /// </summary>
    event EventHandler<string>? ProfileSaved;

    #endregion
}
