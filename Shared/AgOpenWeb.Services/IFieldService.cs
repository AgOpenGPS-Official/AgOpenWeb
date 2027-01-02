// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services;

/// <summary>
/// Service interface for field management (loading, saving, listing fields)
/// </summary>
public interface IFieldService
{
    /// <summary>
    /// Event fired when the active field changes
    /// </summary>
    event EventHandler<Field?>? ActiveFieldChanged;

    /// <summary>
    /// Raised by <see cref="SaveField"/> with the wording for the operator when the boundary it
    /// saved crosses itself or an inner one sticks out; once per change, the boundary is kept.
    /// </summary>
    event Action<string>? BoundaryProblemFound;

    /// <summary>
    /// Currently active field
    /// </summary>
    Field? ActiveField { get; }

    /// <summary>
    /// Get list of available field names
    /// </summary>
    List<string> GetAvailableFields(string fieldsRootDirectory);

    /// <summary>
    /// Load a complete field (metadata, boundary, background image) from field.geojson,
    /// first importing (and deleting) any AgOpenGPS field files in the folder.
    /// </summary>
    Field LoadField(string fieldDirectory);

    /// <summary>
    /// Read a field without changing its folder: field.geojson, or the AgOpenGPS files if it
    /// hasn't been imported yet. For callers that only look at a field (lists, origins).
    /// </summary>
    Field PeekField(string fieldDirectory);

    /// <summary>A field's tracks, read like <see cref="PeekField"/> (either format, no changes).</summary>
    List<Models.Track.Track> PeekTracks(string fieldDirectory);

    /// <summary>A field's flags, read like <see cref="PeekField"/>.</summary>
    List<Flag> PeekFlags(string fieldDirectory);

    /// <summary>A field's headland lines, read like <see cref="PeekField"/>.</summary>
    Models.Guidance.HeadlandLine PeekHeadlandLine(string fieldDirectory);

    /// <summary>A field's background image placement, read like <see cref="PeekField"/>.</summary>
    FieldBackground? PeekBackground(string fieldDirectory);

    /// <summary>
    /// Save a complete field (metadata, boundary, background image)
    /// </summary>
    void SaveField(Field field);

    /// <summary>
    /// Create a new empty field
    /// </summary>
    Field CreateField(string fieldsRootDirectory, string fieldName, Position originPosition);

    /// <summary>
    /// Delete a field
    /// </summary>
    void DeleteField(string fieldDirectory);

    /// <summary>
    /// Check if a field exists
    /// </summary>
    bool FieldExists(string fieldDirectory);

    /// <summary>
    /// Set the active field
    /// </summary>
    void SetActiveField(Field? field);

    /// <summary>Write a field file off the host loop (#1245): queued and returns at once, written in
    /// order on the writer's own thread; a write with the same key still waiting is replaced.
    /// See <see cref="Fields.FieldFileWriter"/>.</summary>
    void WriteInBackground(string? key, Action write);

    /// <summary>A save of the field made now and written off the host loop (#1245): its content was taken when
    /// <paramref name="write"/> was made. <paramref name="failed"/> is told, on the writer's thread, if it fails.
    /// The field's reads, its whole save and its delete wait for the writes queued before them.</summary>
    void WriteInBackground(GeoJson.GeoJsonFieldService.FieldWrite write, Action<Exception> failed);

    /// <summary>Wait until the field writes given so far are done (a field closing, the app
    /// stopping). False when <paramref name="timeout"/> ran out first.</summary>
    bool FlushWrites(TimeSpan timeout);

    /// <summary>
    /// List fields within <paramref name="maxKm"/> kilometres of
    /// (<paramref name="latitude"/>, <paramref name="longitude"/>),
    /// ordered ascending by distance. Powers the Distance column on the
    /// StartWorkSession dialog and the InField shortcut.
    /// </summary>
    /// <remarks>
    /// Reads each field's origin with <see cref="PeekField"/> (field.geojson, or the AgOpenGPS
    /// files of a field not yet imported), without changing the folder.
    /// Fields with a (0,0) origin or unreadable metadata are skipped.
    /// </remarks>
    IReadOnlyList<NearbyField> FindFieldsNear(
        string fieldsRootDirectory,
        double latitude,
        double longitude,
        double maxKm);
}
