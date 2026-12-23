// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Projects the coverage display layer (RGB cells) into the wire contract.
//
// Deltas come from the service's incremental drain (GetNewCoverageBitmapCellsServer),
// which this projector is the only consumer of. Detection layer never leaves the host (§6).

using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.RemoteServer;

public sealed class CoverageProjector
{
    private readonly ICoverageMapService _cov;

    private bool[]? _sent;   // width*height; cells already broadcast to all clients
    private int _w, _h;

    public CoverageProjector(ICoverageMapService cov) => _cov = cov;

    public CoverageInitDto? BuildInit()
    {
        if (_cov.DisplayDimensions is not { } dim || _cov.DisplayBoundsWorld is not { } bnd)
            return null;
        return new CoverageInitDto(dim.CellSize, bnd.MinE, bnd.MinN, dim.Width, dim.Height);
    }

    /// <summary>Full current coverage — for seeding a newly-connected client / server re-init.
    /// Enumerates ONLY painted display cells (O(painted area), not an O(whole-field) scan) so a
    /// large field with little worked ground rebuilds cheaply. Non-draining; ignores the sent bitset.
    /// Sent as runs along each row (#1105): one entry per cell made a job of 40 ha at 0.25 m cells
    /// one 77 MB message, which nothing else got past; the screen dropped the link and lost control,
    /// and was sent the same again on reconnecting. As runs it is about 1 MB.</summary>
    public CoverageRunsDto? Snapshot()
    {
        var cells = _cov.GetPaintedDisplayCells();
        if (cells.Count == 0) return null;
        var runs = new List<int>();
        int runX = 0, runY = 0, len = 0, argb = 0;
        foreach (var (x, y, c, a) in cells)
        {
            int v = Argb(c, a);
            if (len > 0 && y == runY && x == runX + len && v == argb) { len++; continue; }
            if (len > 0) { runs.Add(runX); runs.Add(runY); runs.Add(len); runs.Add(argb); }
            runX = x; runY = y; len = 1; argb = v;
        }
        runs.Add(runX); runs.Add(runY); runs.Add(len); runs.Add(argb);
        return new CoverageRunsDto(runs.ToArray());
    }

    /// <summary>
    /// Cells painted since the last broadcast — diffed from the NON-draining
    /// snapshot against a sent-bitset, so the app's own delta drain is untouched.
    /// </summary>
    public CoverageCellsDto? Delta()
    {
        if (_cov.DisplayDimensions is not { } dim || _cov.DisplayBoundsWorld is not { } bnd)
            return null;

        if (_sent is null || _w != dim.Width || _h != dim.Height)
        {
            _w = dim.Width; _h = dim.Height;
            _sent = new bool[(long)_w * _h];
        }

        var flat = new List<int>();
        foreach (var (x, y, c) in _cov.GetCoverageBitmapCells(dim.CellSize, bnd.MinE, bnd.MaxE, bnd.MinN, bnd.MaxN))
        {
            if (x < 0 || x >= _w || y < 0 || y >= _h) continue;
            long idx = (long)y * _w + x;
            if (_sent[idx]) continue;
            _sent[idx] = true;
            Add(flat, x, y, c, _cov.GetDisplayCellAlpha255(x, y));
        }
        return flat.Count == 0 ? null : new CoverageCellsDto(flat.ToArray());
    }

    /// <summary>
    /// Cells painted since the last call — drained from the service's SERVER-dedicated
    /// incremental stream (O(new cells), not an O(whole-grid) scan). Used for steady-state
    /// deltas so coverage keeps pace without the full-scan stall. Independent of the native
    /// map's drain.
    /// </summary>
    public CoverageCellsDto? IncrementalDelta()
    {
        if (_cov.DisplayDimensions is not { } dim) return null;
        var flat = new List<int>();
        foreach (var (x, y, c) in _cov.GetNewCoverageBitmapCellsServer(dim.CellSize))
            Add(flat, x, y, c, _cov.GetDisplayCellAlpha255(x, y));
        return flat.Count == 0 ? null : new CoverageCellsDto(flat.ToArray());
    }

    /// <summary>Drain + discard the server incremental stream (after a full Snapshot, so the
    /// next IncrementalDelta carries only post-snapshot cells).</summary>
    public void DiscardIncremental()
    {
        if (_cov.DisplayDimensions is { } dim)
            foreach (var _ in _cov.GetNewCoverageBitmapCellsServer(dim.CellSize)) { }
    }

    /// <summary>Forget what's been sent (on bounds/cell-size change → clients re-init).</summary>
    public void ResetSent() => _sent = null;

    // Pack alpha into the high byte: the client reads (a<<24)|(r<<16)|(g<<8)|b. Alpha is the
    // display cell's coverage fraction (255 = full/interior): the page cuts the painted area where
    // it is half painted (COV_HALF in js/map-layers.js, a sharp edge), and a screen that draws on
    // the CPU fades the edge cells instead.
    private static void Add(List<int> flat, int x, int y, CoverageColor c, int a)
    {
        flat.Add(x);
        flat.Add(y);
        flat.Add(Argb(c, a));
    }

    private static int Argb(CoverageColor c, int a) => (a << 24) | (c.R << 16) | (c.G << 8) | c.B;
}
