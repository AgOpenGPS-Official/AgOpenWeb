// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// What a field session owns (Plans/Completed/MAINVIEWMODEL_REFACTOR_PLAN.md, item 6, stage 2): made when a
/// session starts (a field opened, or closed: no field is a session too) and dropped when the next
/// one starts, so nothing of one field outlives it by a reset forgotten on close. Each domain's
/// data moves in with its own commit. Owned by the host loop, as the view model is.
/// </summary>
internal sealed class FieldSessionData(IUiDispatcher host)
{
    /// <summary>The field's marker flags: the list and its numbering.</summary>
    public FieldFlags Flags { get; } = new(host);

    /// <summary>The field's headland segments, the lines the headland is built from.</summary>
    public Services.Headland.FieldHeadland Headland { get; } = new(host);

    /// <summary>The headland builder's selected segment: one of <see cref="Headland"/>'s, so it goes
    /// with them. Left on the view model, it outlived its field and showed in the next one.</summary>
    public Models.Headland.HeadlandSegment? SelectedHeadlandSegment { get; set; }

    private volatile IReadOnlyList<BoundaryListItem> _boundaryItems = System.Array.Empty<BoundaryListItem>();
    /// <summary>The boundary list's rows, read from the field's boundary when the list is shown.
    /// Replaced whole, never cleared and refilled: the web projector reads it on the broadcaster
    /// thread. Left on the view model, the last field's rows outlived it and showed in the next.</summary>
    public IReadOnlyList<BoundaryListItem> BoundaryItems { get => _boundaryItems; set => _boundaryItems = value; }

    /// <summary>The row selected in the boundary list, -1 for none.</summary>
    public int SelectedBoundaryIndex { get; set; } = -1;

    /// <summary>The field's tracks (AB lines and curves), mirrored into <c>State.Field.Tracks</c>
    /// for the page and the guidance by the view model.</summary>
    public ObservableCollection<Track> Tracks { get; } = new();

    /// <summary>The field's file has tracks, or may have, that could not be read: <see cref="Tracks"/> is
    /// not what the file holds, so it is not saved over it. The next open reads them again.</summary>
    public bool TracksNotRead { get; set; }

    /// <summary>The same for the field's flags.</summary>
    public bool FlagsNotRead { get; set; }

    /// <summary>The field is being closed: its saves run with the field still the active one. Work begun for the
    /// session that waited meanwhile (a copy of the field) is not gone on with.</summary>
    public bool IsClosing { get; set; }
}
