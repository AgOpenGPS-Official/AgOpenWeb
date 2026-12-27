// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Remote actuation authority (Phase 2 safety layer). A single client may hold
// "control" at a time; only the fresh holder's commands are honored by the hub
// (everyone else is an observer). Presence must be refreshed (heartbeat) within the
// deadman window or the hold is revoked. A socket drop or a stale hold fires
// Revoked → the host runs its failsafe (Phase 3: disengage what the remote
// actuated). All state behind a lock; touched from the hub (per-connection) and
// the broadcaster sweep.

namespace AgOpenWeb.RemoteServer;

public sealed class ControlAuthority
{
    // No presence for this long (ms) while holding → deadman revoke. The client
    // heartbeats at ~2 Hz, so 1.5 s tolerates a missed beat without nuisance loss.
    private const long DeadmanMs = 1500;

    // The seat kept for a screen that lost control by accident, at most this long (ms): the host frees it sooner,
    // when the work it left on has ended (ControlLossGrace: a 10 s grace, a U-turn landing). A bound for a host
    // that never does.
    private const long KeptSeatMaxMs = 90_000;

    private readonly object _lock = new();
    private Guid? _holder;
    private string _holderName = "";
    private long _lastPresenceTicks;
    // Each connection's screen (a browser tab, kept over a reload: control.screen), once it has said it.
    private readonly Dictionary<Guid, string> _screens = new();
    private string? _keptFor;
    private long _keptAt;

    /// <summary>Authority state changed (acquired / released / revoked). Carries the
    /// new state so the host can broadcast it and drive the native banner.</summary>
    public event Action<ControlStateDto>? Changed;

    /// <summary>Authority lost involuntarily (disconnect / deadman). The host runs
    /// its failsafe. Not raised on a voluntary Release.</summary>
    public event Action<string>? Revoked;

    /// <summary>The seat kept for a screen was freed (<see cref="FreeKeptSeat"/>, or it lapsed): any screen may take
    /// it now. Carries the state, to tell the screens; not a change of holder.</summary>
    public event Action<ControlStateDto>? SeatFreed;

    /// <summary>The screen the empty seat is kept for, or null.</summary>
    public string? KeptFor
    {
        get { lock (_lock) return _keptFor; }
    }

    /// <summary>The deadman revoked this connection's hold: no presence for this many ms.
    /// Raised before <see cref="Revoked"/>, for the log (the hub adds the link's state).</summary>
    public event Action<Guid, long>? DeadmanTripped;

    /// <summary>True when <paramref name="conn"/> holds control, fresh or not.</summary>
    public bool IsHolder(Guid conn)
    {
        lock (_lock) return _holder == conn;
    }

    public ControlStateDto Snapshot()
    {
        lock (_lock)
            return new ControlStateDto(_holder.HasValue, _holder?.ToString() ?? "", _holderName);
    }

    /// <summary>True only when <paramref name="conn"/> holds control AND its presence
    /// is fresh — the gate the hub applies to every restricted command.</summary>
    public bool HoldsFresh(Guid conn)
    {
        lock (_lock)
            return _holder == conn && (Environment.TickCount64 - _lastPresenceTicks) <= DeadmanMs;
    }

    /// <summary>Take control. Granted if free or already held by this connection;
    /// denied if another connection holds it (first-come, single authority), or the empty seat is kept for
    /// another screen (#1221: the work its screen left on goes on, and only that screen picks it up).</summary>
    public bool Acquire(Guid conn, string name)
    {
        ControlStateDto? snap = null;
        lock (_lock)
        {
            if (_holder.HasValue && _holder != conn) return false;
            if (_holder == null && _keptFor != null)
            {
                if (!_screens.TryGetValue(conn, out var screen) || screen != _keptFor) return false;
                _keptFor = null;
            }
            _holder = conn;
            _holderName = string.IsNullOrWhiteSpace(name) ? "Remote" : name.Trim();
            _lastPresenceTicks = Environment.TickCount64;
            snap = new ControlStateDto(true, _holder.ToString()!, _holderName);
        }
        Changed?.Invoke(snap);
        return true;
    }

    /// <summary>The screen this connection belongs to (a browser tab; the same over its reloads and new links). The
    /// seat kept for that screen goes to it: returns true when it took control so.</summary>
    public bool SetScreen(Guid conn, string screen)
    {
        if (string.IsNullOrEmpty(screen)) return false;
        lock (_lock)
        {
            _screens[conn] = screen;
            if (_holder.HasValue || _keptFor != screen) return false;
        }
        return Acquire(conn, "Browser");
    }

    /// <summary>The work the lost screen left on has ended: free its seat for any screen.</summary>
    public void FreeKeptSeat()
    {
        lock (_lock)
        {
            if (_keptFor == null) return;
            _keptFor = null;
        }
        SeatFreed?.Invoke(Snapshot());
    }

    /// <summary>Heartbeat — keeps a hold alive (deadman reset). No-op for non-holders.</summary>
    public void Refresh(Guid conn)
    {
        lock (_lock) { if (_holder == conn) _lastPresenceTicks = Environment.TickCount64; }
    }

    /// <summary>Voluntary release. No failsafe (the holder chose to let go).</summary>
    public void Release(Guid conn)
    {
        if (ClearIfHolder(conn)) Changed?.Invoke(Snapshot());
    }

    /// <summary>Socket dropped. If it held control, fire the failsafe.</summary>
    public void Drop(Guid conn)
    {
        bool held = ClearIfHolder(conn, keep: true);
        lock (_lock) _screens.Remove(conn);
        if (held)
        {
            Revoked?.Invoke("client disconnected");
            Changed?.Invoke(Snapshot());
        }
    }

    /// <summary>Called periodically by the broadcaster. Revokes a stale holder
    /// (deadman) and fires the failsafe. Returns true if it revoked one.</summary>
    public bool SweepStale()
    {
        bool revoked, lapsed;
        Guid holder = default;
        long silent = 0;
        lock (_lock)
        {
            long now = Environment.TickCount64;
            silent = now - _lastPresenceTicks;
            revoked = _holder.HasValue && silent > DeadmanMs;
            if (revoked) { holder = _holder!.Value; Keep(holder, now); _holder = null; _holderName = ""; }
            lapsed = !revoked && _keptFor != null && now - _keptAt > KeptSeatMaxMs;
        }
        if (lapsed) FreeKeptSeat();
        if (revoked)
        {
            DeadmanTripped?.Invoke(holder, silent);
            Revoked?.Invoke("presence lost (deadman)");
            Changed?.Invoke(Snapshot());
        }
        return revoked;
    }

    /// <param name="keep">Lost by accident: the seat is kept for its screen.</param>
    private bool ClearIfHolder(Guid conn, bool keep = false)
    {
        lock (_lock)
        {
            if (_holder != conn) return false;
            if (keep) Keep(conn, Environment.TickCount64);
            _holder = null; _holderName = "";
            return true;
        }
    }

    /// <summary>Keep the seat for the screen of <paramref name="conn"/>, if it said which (under the lock). A connection
    /// that never did leaves the seat to any screen.</summary>
    private void Keep(Guid conn, long now)
    {
        _keptFor = _screens.TryGetValue(conn, out var screen) ? screen : null;
        _keptAt = now;
    }
}
