// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.IO;
using AgOpenWeb.Models;

namespace AgOpenWeb.ViewModels;

/// <summary>Repairing a boundary that crosses itself, after the operator's say (#704): offer, show
/// the repaired boundary on the map unsaved, then save it or put the old one back.</summary>
public partial class MainViewModel
{
    /// <summary>Called when a saved boundary crosses itself. Does nothing when there is nothing to
    /// repair (an inner ring sticking out of the outer one can only be told about).</summary>
    public void OfferBoundaryRepair()
    {
        if (CurrentBoundary is not { } old || string.IsNullOrEmpty(CurrentFieldName)) return;
        if (BoundaryRepairProposer.Propose(old) is not { } p) return;
        ShowConfirmationDialog("Repair the boundary?",
            "The boundary crosses itself. The crossing parts can be cut out; you see the result on the map " +
            "before anything is saved.", "Show repair", "Keep as is", () => PreviewBoundaryRepair(old, p));
    }

    private void PreviewBoundaryRepair(Boundary old, BoundaryRepairProposal p)
    {
        SetCurrentBoundary(p.Draft); // in memory only: the old boundary is what is on disk
        string ha(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
        ShowConfirmationDialog("Save the repaired boundary?",
            $"{p.PointsRemoved} point(s) removed. Area {ha(p.OldHectares)} ha → {ha(p.NewHectares)} ha. " +
            "Check the map: is this the field?", "Save", "Undo",
            () => SaveBoundaryRepair(p.Draft),
            () => { SetCurrentBoundary(old); RefreshBoundaryList(); });
    }

    private void SaveBoundaryRepair(Boundary draft)
    {
        var fieldPath = Path.Combine(_settingsService.Settings.FieldsDirectory, CurrentFieldName!);
        SaveFieldBoundary(draft, fieldPath);
        SetCurrentBoundary(draft);
        RefreshBoundaryList();
        var done = OuterBoundaryChanged();
        StatusMessage = "Boundary repaired" + (done.Length > 0 ? $"; {done}" : "");
    }
}
