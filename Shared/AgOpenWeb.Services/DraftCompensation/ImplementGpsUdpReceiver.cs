// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Services.DataQuality;
using AgOpenWeb.Services.Gps;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AgOpenWeb.Services.DraftCompensation;

public sealed record ImplementGpsFix(DateTime ReceivedUtc, double Latitude, double Longitude,
    int FixQuality, double SpeedMetersPerSecond, double? HeadingDegrees, double? RollDegrees,
    bool HasDualHeading, double? LocalEastingMeters = null, double? LocalNorthingMeters = null)
{
    public bool ImuUnavailable { get; init; }
    public bool IsPanda { get; init; }
    // Null for formats other than PAOGI. On the drill port, legacy PAOGI cannot prove its attitude.
    public bool? PaogiDualAttitudeValid { get; init; }
}

/// <summary>Accepts implement AiO and UM982 NMEA streams over UDP.</summary>
public sealed class ImplementGpsUdpReceiver : IDisposable
{
    // Dedicated implement channel follows the separate-port arrangement in Renato's
    // renatorgr/AgOpenWeb PR #484. This receiver code is independently implemented.
    public const int DefaultPort = 9990;

    private sealed class StandardEpoch
    {
        public int Utc;
        public long Sequence;
        public double Latitude, Longitude;
        public int Quality;
        public double Speed;
        public bool HasPosition, HasSpeed, HasHeading, Emitted;
        public double? Heading, Roll;
    }

    private readonly object _gate = new();
    private UdpClient? _socket;
    private CancellationTokenSource? _stop;
    private ImplementGpsFix? _latestFix;
    private readonly GpsSentenceMonitor _sentences;
    public IReadOnlyList<IDataSensor> DataSensors => _sentences.DataSensors;

    public ImplementGpsUdpReceiver() : this(null) { }

    internal ImplementGpsUdpReceiver(Func<double>? expectedHz) =>
        _sentences = new GpsSentenceMonitor("Implement GPS", expectedHz);

    // The one-second monitor reports quality. Independently latch even a brief
    // unsafe fix between tractor ticks for the sole consumer, passive engagement.
    private int _interrupted;
    internal bool TakeInterruption() => Interlocked.Exchange(ref _interrupted, 0) != 0;

    private void Publish(ImplementGpsFix fix)
    {
        if (fix.FixQuality != 4 || fix.PaogiDualAttitudeValid == false || fix.ImuUnavailable
            || (_latestFix != null && (fix.ReceivedUtc - _latestFix.ReceivedUtc).TotalSeconds > 1.25))
            Interlocked.Exchange(ref _interrupted, 1);
        Volatile.Write(ref _latestFix, fix);
    }
    private readonly Dictionary<int, StandardEpoch> _standardEpochs = new();
    private (double Speed, bool HasValue) _pendingVtg;
    private long _epochSequence;

    public ImplementGpsFix? LatestFix => Volatile.Read(ref _latestFix);
    public string StartupError { get; private set; } = string.Empty;

    public void Start(int port = DefaultPort)
    {
        lock (_gate)
        {
            if (_socket != null) return;
            try
            {
                _socket = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                _stop = new CancellationTokenSource();
                StartupError = string.Empty;
                _ = ReadLoop(_socket, _stop.Token);
            }
            catch (SocketException ex)
            {
                StartupError = $"Implement GPS UDP port {port} is unavailable ({ex.SocketErrorCode}).";
                _socket?.Dispose();
                _socket = null;
                _stop?.Dispose();
                _stop = null;
            }
        }
    }

    private async Task ReadLoop(UdpClient socket, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var packet = await socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                ProcessDatagram(packet.Buffer, DateTime.UtcNow);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) when (cancellationToken.IsCancellationRequested) { }
    }

    public void ProcessDatagram(ReadOnlySpan<byte> packet, DateTime receivedUtc) =>
        ProcessDatagram(packet, receivedUtc, Stopwatch.GetTimestamp());

    internal void ProcessDatagram(ReadOnlySpan<byte> packet, DateTime receivedUtc, long timestamp)
    {
        lock (_gate)
        {
            while (!packet.IsEmpty)
            {
                int end = packet.IndexOfAny((byte)'\r', (byte)'\n');
                var row = (end < 0 ? packet : packet[..end]).Trim(" \t"u8);
                packet = end < 0 ? default : packet[(end + 1)..];
                if (row.IsEmpty || row[0] != '$') continue;
                var line = Encoding.ASCII.GetString(row);
                if (TryDecode(line, receivedUtc, out var fix) || TryDecodeStandard(line, receivedUtc, out fix))
                {
                    // UM982 emits a single fix from several sentences. Time each
                    // member independently, but count only the completed position.
                    _sentences.Record(row, fix == null ? NmeaParseResult.EpochMember : NmeaParseResult.Accepted, timestamp);
                    if (fix != null) Publish(fix);
                }
                else if (Supported(row))
                {
                    int star = line.IndexOf('*');
                    _sentences.Record(row, star < 2 || !HasValidChecksum(line, star)
                        ? NmeaParseResult.BadChecksum : NmeaParseResult.BadFields, timestamp);
                }
            }
        }
    }

    private static bool Supported(ReadOnlySpan<byte> row)
    {
        if (row.StartsWith("$KSXT,"u8) || row.StartsWith("$PANDA,"u8) || row.StartsWith("$PAOGI,"u8)) return true;
        if (row.Length < 7 || row[6] != ',') return false;
        var type = row.Slice(3, 3);
        return type.SequenceEqual("GGA"u8) || type.SequenceEqual("GNS"u8)
            || type.SequenceEqual("HPR"u8) || type.SequenceEqual("VTG"u8);
    }

    public static bool TryDecode(string sentence, DateTime receivedUtc, out ImplementGpsFix? fix)
    {
        fix = null;
        int star = sentence.IndexOf('*');
        if (star < 2 || star + 2 >= sentence.Length || sentence[0] != '$') return false;
        if (!HasValidChecksum(sentence, star)) return false;

        string[] fields = sentence[..star].Split(',');
        if (fields[0] == "$KSXT") return TryDecodeKsxt(fields, receivedUtc, out fix);
        if (fields.Length < 15 || (fields[0] != "$PANDA" && fields[0] != "$PAOGI")) return false;
        if (fields[6] == "0")
        {
            fix = new ImplementGpsFix(receivedUtc, 0, 0, 0, 0, null, null, false);
            return true;
        }
        if (!ReadNumber(fields, 2, out double latRaw) || !ReadNumber(fields, 4, out double lonRaw)
            || !ReadNumber(fields, 6, out double qualityRaw) || !ReadNumber(fields, 11, out double speedKnots))
            return false;
        if (!ParseDdmm(latRaw, 90, out double latitude) || !ParseDdmm(lonRaw, 180, out double longitude))
            return false;

        if (fields[3] == "S") latitude = -latitude;
        else if (fields[3] != "N") return false;
        if (fields[5] == "W") longitude = -longitude;
        else if (fields[5] != "E") return false;
        if (qualityRaw != Math.Truncate(qualityRaw) || Math.Abs(speedKnots) > 100) return false;

        int quality = (int)qualityRaw;
        if (quality < 1 || quality > 8) return false;

        bool isPaogi = fields[0] == "$PAOGI";
        double? heading = null;
        if (ReadNumber(fields, 12, out double rawHeading))
        {
            if (isPaogi && rawHeading >= 0 && rawHeading <= 360) heading = rawHeading;
            else if (!isPaogi && rawHeading != 65535 && rawHeading >= 0 && rawHeading <= 3600)
                heading = rawHeading / 10.0;
        }

        double? roll = null;
        if (ReadNumber(fields, 13, out double rawRoll))
        {
            double degrees = isPaogi ? rawRoll : rawRoll / 10.0;
            if (Math.Abs(degrees) <= 90) roll = degrees;
        }

        // G and A are paired millisecond ages on the implement board. A bad GPS
        // age must supersede the last good fix even on a centered, position-only rig.
        uint? gpsAge = null, attitudeAge = null;
        bool? validFlag = null;
        for (int i = 15; i < fields.Length; i++)
        {
            string token = fields[i];
            if (token.Length == 0) continue;
            switch (token[0])
            {
                case 'G': gpsAge = ReadAge(token, gpsAge); break;
                case 'A': attitudeAge = ReadAge(token, attitudeAge); break;
                case 'D':
                case 'I':
                    validFlag = validFlag == null && token == (isPaogi ? "D1" : "I1");
                    break;
            }
        }
        bool timed = gpsAge.HasValue || attitudeAge.HasValue;
        if (timed && gpsAge is not < 300) quality = 0;
        bool trusted = timed ? gpsAge is < 300 && attitudeAge is < 300 && validFlag == true
            : validFlag ?? !isPaogi; // legacy PANDA, or a dual message with explicit D1
        bool dual = isPaogi && trusted && heading.HasValue && roll is >= -45 and <= 45;
        if (!trusted) heading = roll = null;

        // Keep the fresh position even if attitude is lost. A rejected datagram would instead
        // leave an older, valid correction running until its timeout.
        fix = new ImplementGpsFix(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc), latitude, longitude,
            quality, speedKnots * 0.514444, !isPaogi || dual ? heading : null,
            !isPaogi || dual ? roll : null, dual)
        {
            IsPanda = !isPaogi,
            ImuUnavailable = !isPaogi && (!trusted || (validFlag.HasValue &&
                (!heading.HasValue || roll is not (>= -45 and <= 45)))),
            PaogiDualAttitudeValid = isPaogi ? dual : null
        };
        return true;
    }

    private static uint ReadAge(string token, uint? previous) =>
        previous == null && uint.TryParse(token.AsSpan(1), NumberStyles.None,
            CultureInfo.InvariantCulture, out uint age) ? age : uint.MaxValue;

    private static bool TryDecodeKsxt(string[] fields, DateTime receivedUtc, out ImplementGpsFix? fix)
    {
        fix = null;
        // UM982/Bynav KSXT: time, longitude, latitude, altitude, heading, baseline
        // pitch, ... speed (km/h), ..., position type, heading type.
        if (fields.Length < 14 || string.IsNullOrWhiteSpace(fields[1])
            || !ReadNumber(fields, 2, out double longitude)
            || !ReadNumber(fields, 3, out double latitude)
            || !ReadNumber(fields, 5, out double rawHeading)
            || !ReadNumber(fields, 10, out double positionType)
            || !ReadNumber(fields, 11, out double headingType)
            || positionType != Math.Truncate(positionType) || headingType != Math.Truncate(headingType)
            || Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180
            || rawHeading < 0 || rawHeading > 360) return false;

        int quality = (int)positionType switch { 3 => 4, 2 => 5, 1 => 1, _ => 0 };
        if (quality == 0) return false;
        double? roll = null;
        if ((int)headingType == 3 && ReadNumber(fields, 6, out double rawRoll) && Math.Abs(rawRoll) <= 90)
            roll = rawRoll;
        double speed = 0;
        if (ReadNumber(fields, 8, out double kmh))
        {
            if (Math.Abs(kmh) > 400) return false;
            speed = kmh / 3.6;
        }
        fix = new ImplementGpsFix(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc), latitude,
            longitude, quality, speed, rawHeading, roll, HasDualHeading: true);
        return true;
    }

    private bool TryDecodeStandard(string sentence, DateTime receivedUtc, out ImplementGpsFix? fix)
    {
        fix = null;
        int star = sentence.IndexOf('*');
        if (star < 2 || !HasValidChecksum(sentence, star)) return false;
        string[] fields = sentence[..star].Split(',');
        if (fields.Length == 0) return false;
        string type = fields[0].Length >= 6 ? fields[0][^3..] : string.Empty;

        if (type is "GGA" or "GNS")
        {
            if (fields.Length < 10 || !TryUtc(fields[1], out int utc)
                || !ReadNumber(fields, 2, out double latRaw) || !ParseDdmm(latRaw, 90, out double lat)
                || !ReadNumber(fields, 4, out double lonRaw) || !ParseDdmm(lonRaw, 180, out double lon)) return false;
            if (fields[3] == "S") lat = -lat; else if (fields[3] != "N") return false;
            if (fields[5] == "W") lon = -lon; else if (fields[5] != "E") return false;
            int quality;
            if (type == "GGA")
            {
                if (!ReadNumber(fields, 6, out double q) || q != Math.Truncate(q)) return false;
                quality = (int)q;
            }
            else
            {
                quality = 0;
                foreach (char mode in fields[6])
                    quality = Math.Max(quality, mode switch { 'R' => 4, 'F' => 5, 'D' or 'P' => 2, 'A' => 1, _ => 0 });
            }
            var epoch = GetEpoch(utc);
            epoch.HasPosition = true;
            epoch.Utc = utc; epoch.Latitude = lat; epoch.Longitude = lon; epoch.Quality = quality;
            TryComplete(epoch, receivedUtc, out fix);
            return true;
        }

        if (type == "VTG")
        {
            double speed;
            if (ReadNumber(fields, 7, out double kmh)) speed = kmh / 3.6;
            else if (ReadNumber(fields, 5, out double knots)) speed = knots * 0.514444;
            else return false;
            StandardEpoch? target = null;
            foreach (var candidate in _standardEpochs.Values)
                if (!candidate.HasSpeed && (target == null || candidate.Sequence > target.Sequence)) target = candidate;
            if (target == null) _pendingVtg = (speed, true);
            else { target.Speed = speed; target.HasSpeed = true; TryComplete(target, receivedUtc, out fix); }
            return true;
        }

        if (type == "HPR")
        {
            if (fields.Length < 6 || !TryUtc(fields[1], out int utc)
                || !ReadNumber(fields, 5, out double qf)) return false;
            var epoch = GetEpoch(utc);
            if ((qf == 4 || qf == 5) && ReadNumber(fields, 2, out double heading)
                && heading >= 0 && heading <= 360)
            {
                epoch.Heading = heading;
                epoch.HasHeading = true;
                if (qf == 4 && ReadNumber(fields, 3, out double roll) && Math.Abs(roll) <= 90)
                    epoch.Roll = roll;
            }
            TryComplete(epoch, receivedUtc, out fix);
            return true;
        }
        return false;
    }

    private StandardEpoch GetEpoch(int utc)
    {
        if (!_standardEpochs.TryGetValue(utc, out var epoch))
        {
            epoch = new StandardEpoch { Utc = utc, Sequence = ++_epochSequence };
            _standardEpochs[utc] = epoch;
            if (_pendingVtg.HasValue)
            {
                epoch.Speed = _pendingVtg.Speed;
                epoch.HasSpeed = true;
                _pendingVtg = default;
            }
            if (_standardEpochs.Count > 8)
            {
                int oldest = 0;
                long sequence = long.MaxValue;
                foreach (var pair in _standardEpochs)
                    if (pair.Value.Sequence < sequence) { oldest = pair.Key; sequence = pair.Value.Sequence; }
                _standardEpochs.Remove(oldest);
            }
        }
        return epoch;
    }

    private static void TryComplete(StandardEpoch epoch, DateTime receivedUtc, out ImplementGpsFix? fix)
    {
        fix = null;
        if (epoch.Emitted || !epoch.HasPosition || !epoch.HasSpeed || !epoch.HasHeading) return;
        epoch.Emitted = true;
        fix = new ImplementGpsFix(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc), epoch.Latitude,
            epoch.Longitude, epoch.Quality, epoch.Speed, epoch.Heading, epoch.Roll, HasDualHeading: true);
    }

    private static bool HasValidChecksum(string sentence, int star)
    {
        if (star + 2 >= sentence.Length || !int.TryParse(sentence.AsSpan(star + 1, 2),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int receivedCheck)) return false;
        int check = 0;
        for (int i = 1; i < star; i++) check ^= sentence[i];
        return check == receivedCheck;
    }

    private static bool TryUtc(string text, out int utc)
    {
        utc = 0;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value) || value < 0) return false;
        utc = (int)Math.Round(value * 100, MidpointRounding.AwayFromZero);
        return true;
    }

    private static bool ReadNumber(string[] fields, int index, out double number)
    {
        number = 0;
        return index < fields.Length && double.TryParse(fields[index], NumberStyles.Float,
            CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    private static bool ParseDdmm(double value, double maxDegrees, out double degrees)
    {
        degrees = 0;
        if (!double.IsFinite(value) || value < 0) return false;
        double integral = Math.Floor(value / 100.0);
        double minutes = value - integral * 100.0;
        if (minutes >= 60 || integral > maxDegrees || (integral == maxDegrees && minutes > 0)) return false;
        degrees = integral + minutes / 60.0;
        return true;
    }

    public void Stop()
    {
        lock (_gate)
        {
            _stop?.Cancel();
            _socket?.Dispose();
            _socket = null;
            _stop?.Dispose();
            _stop = null;
            Volatile.Write(ref _latestFix, null);
            foreach (var sensor in DataSensors) sensor.Reset();
            _standardEpochs.Clear();
            _pendingVtg = default;
            _epochSequence = 0;
        }
    }

    public void Dispose() => Stop();
}
