// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace AgOpenWeb.Services.DataQuality;

/// <summary>
/// Whether the modules' messages arrive whole. One whose checksum is wrong was damaged on the way
/// (a serial or radio bridge between the module and the network, a module that sends rubbish as it
/// starts) or is sent so by its firmware. It is not used (<c>UdpCommunicationService</c>).
/// <para>
/// A good link gives none: 5 in a minute is a fault, which ends when a whole minute had none
/// (<see cref="RecentEvents"/>).
/// </para>
/// Fed from the receive threads, nothing allocated; read about once a second from the host loop.
/// </summary>
public sealed class RefusedMessageSensor : IDataSensor
{
    private const double SilentSeconds = 2.0;

    private readonly object _lock = new();
    private readonly RecentEvents _refused = new();
    private long _last;
    private bool _any;
    private byte _lastPgn;
    private IPAddress? _lastFrom;
    private DataFinding _finding;

    public RefusedMessageSensor(string name) => Name = name;

    public string Name { get; }

    public string Advice => "Check what is between that module and the network (a serial or radio bridge), then its firmware";

    public string Recovered => "arriving whole again";

    public int Faults { get { lock (_lock) return _refused.Faults; } }

    /// <summary>Damaged messages since the app started.</summary>
    public long Total { get { lock (_lock) return _refused.Total; } }

    /// <summary>One message from a module, of a kind whose checksum is asked for.</summary>
    public void Record(bool whole, byte pgn, IPAddress from, long timestamp)
    {
        lock (_lock)
        {
            _any = true;
            _last = timestamp;
            if (whole) return;
            _lastPgn = pgn;
            _lastFrom = from;
            _refused.Add(timestamp);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _refused.Clear();
            _any = false;
            _finding = DataFinding.NoData;
        }
    }

    public DataReading Read(long now)
    {
        lock (_lock)
        {
            if (!_any || (now - _last) / (double)Stopwatch.Frequency >= SilentSeconds)
            {
                _refused.Clear();
                _finding = DataFinding.NoData;
                return new DataReading(Name, _finding, false, 0, 0, 0);
            }
            int n = _refused.Judge(now);
            _finding = n > 0 ? DataFinding.Damaged : DataFinding.Whole;
            return new DataReading(Name, _finding, _refused.Faulty, 0, 0, n);
        }
    }

    public string Describe()
    {
        lock (_lock)
            return string.Create(CultureInfo.InvariantCulture,
                $"{_refused.InWindow} in the last minute arrived damaged and were not used, the last a PGN {_lastPgn} from {_lastFrom}");
    }

    public string Figures()
    {
        lock (_lock)
        {
            var inv = CultureInfo.InvariantCulture;
            string since = string.Create(inv, $"{_refused.Total} damaged since the start")
                + (_lastFrom == null ? "" : string.Create(inv, $" (the last a PGN {_lastPgn} from {_lastFrom})"));
            return _finding switch
            {
                DataFinding.NoData => "no data; " + since,
                DataFinding.Whole => "whole; " + since,
                _ => string.Create(inv, $"{_refused.InWindow} damaged in the last minute; ") + since,
            };
        }
    }
}
