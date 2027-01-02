// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.ViewModels;

namespace AgOpenWeb.RemoteWiring;

/// <summary>Offering to repair an outer boundary that crosses itself (#704): ask, repair, then ask
/// again whether it is right, with Undo putting the old ring back. Built on what the view model
/// already offers (the confirmation dialog, replacing the outer boundary), so it adds nothing to it.
/// Runs on the host loop. An inner ring is only reported (the toast), not repaired.</summary>
internal static class BoundaryRepairFlow
{
    public static void Offer(MainViewModel vm)
    {
        if (vm.OuterBoundaryPoints() is not { } oldRing) return;
        var ring = oldRing.Select(p => new BoundaryPoint(p.E, p.N, 0)).ToList();
        if (BoundaryRepair.Repair(ring) is not { } repaired) return;

        string ha(System.Collections.Generic.List<BoundaryPoint> r) =>
            new BoundaryPolygon { Points = r }.AreaHectares.ToString("F2", CultureInfo.InvariantCulture);
        vm.ShowConfirmationDialog("Repair the boundary?",
            $"The boundary crosses itself. Cutting the crossing out removes {ring.Count - repaired.Count} point(s) " +
            $"and changes the area from {ha(ring)} ha to {ha(repaired)} ha.",
            "Repair", "Keep as is", () =>
            {
                vm.RemoteCreateBoundaryFromMapPoints(repaired.Select(p => (p.Easting, p.Northing)).ToList());
                // The repaired boundary is on the map now. Keep is the safe answer: a tap beside the dialog keeps it.
                vm.ShowConfirmationDialog("Is the repaired boundary right?",
                    "Look at the map. Undo puts the old boundary back.", "Undo repair", "Keep",
                    () => vm.RemoteCreateBoundaryFromMapPoints(oldRing));
            });
    }
}
