// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Collections.ObjectModel;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;

namespace AgOpenWeb.Services.Headland;

/// <summary>
/// The open field's headland segments: the lines its headland is built from (Plans/
/// Completed/MAINVIEWMODEL_REFACTOR_PLAN.md item 3). Building the headland from them is
/// <see cref="HeadlandSegmentBuilder"/>'s; selecting one, the preview, and showing and saving them
/// are the view model's.
///
/// The builder's undo (#978): an edit that goes ahead keeps a copy of the list as it was
/// (<see cref="Remember()"/>), and <see cref="Undo"/> puts the last one back. Up to
/// <see cref="UndoDepth"/> edits are kept. There is no redo.
///
/// State: <see cref="Segments"/> and the copies kept for undo. Owned by the host loop: written
/// there only (checked in debug builds), read there and by the web projection on the host loop.
/// One per field session (<c>FieldSessionData</c>): a field's closing drops it with its history.
/// </summary>
public sealed class FieldHeadland
{
    private readonly IUiDispatcher _host;

    public FieldHeadland(IUiDispatcher host) => _host = host;

    public ObservableCollection<HeadlandSegment> Segments { get; } = new();

    /// <summary>The most edits that can be undone; the oldest goes when another is kept.</summary>
    public const int UndoDepth = 20;

    // The lists as they were before each kept edit, the last at the end. Copies: an edit
    // changes segments in place (offset, name, endpoints, the build's offset points).
    private readonly List<List<HeadlandSegment>> _undo = new();

    /// <summary>An edit can be undone.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>A copy of the list as it is now, for an edit that may still be refused
    /// (<see cref="Remember(List{HeadlandSegment})"/> once it goes ahead).</summary>
    public List<HeadlandSegment> Copy()
    {
        var copy = new List<HeadlandSegment>(Segments.Count);
        foreach (var s in Segments) copy.Add(CopyOf(s));
        return copy;
    }

    /// <summary>Keep the list as it is now: an edit is about to change it.</summary>
    public void Remember() => Remember(Copy());

    /// <summary>Keep <paramref name="before"/> (from <see cref="Copy"/>): the edit made since went ahead.</summary>
    public void Remember(List<HeadlandSegment> before)
    {
        OwnerThread.Assert(_host, "Headland segments");
        if (_undo.Count == UndoDepth) _undo.RemoveAt(0);
        _undo.Add(before);
    }

    /// <summary>The list as it was before the last kept edit, put back. False with nothing to undo.</summary>
    public bool Undo()
    {
        OwnerThread.Assert(_host, "Headland segments");
        if (_undo.Count == 0) return false;
        var before = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Segments.Clear();
        foreach (var s in before) Segments.Add(s);
        return true;
    }

    /// <summary>Nothing to undo: the kept lists no longer fit the field (its boundary changed).</summary>
    public void ForgetHistory()
    {
        OwnerThread.Assert(_host, "Headland segments");
        _undo.Clear();
    }

    private static HeadlandSegment CopyOf(HeadlandSegment s) => new()
    {
        Name = s.Name,
        Type = s.Type,
        BoundaryPoints = new List<Vec3>(s.BoundaryPoints),
        OffsetPoints = new List<Vec3>(s.OffsetPoints),
        Offset = s.Offset,
        BoundaryStartIndex = s.BoundaryStartIndex,
        BoundaryEndIndex = s.BoundaryEndIndex,
        BoundaryIndex = s.BoundaryIndex,
        StartExtension = s.StartExtension,
        EndExtension = s.EndExtension,
        IsEffective = s.IsEffective,
    };

    public void Add(HeadlandSegment segment)
    {
        OwnerThread.Assert(_host, "Headland segments");
        Segments.Add(segment);
    }

    public bool Remove(HeadlandSegment segment)
    {
        OwnerThread.Assert(_host, "Headland segments");
        return Segments.Remove(segment);
    }

    public void RemoveAt(int index)
    {
        OwnerThread.Assert(_host, "Headland segments");
        Segments.RemoveAt(index);
    }

    public void Clear()
    {
        OwnerThread.Assert(_host, "Headland segments");
        Segments.Clear();
    }
}
