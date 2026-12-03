// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// SPIKE (Plans/UTURN_PLANNER_PLAN.md). Not for develop. The search planner behind the app's own turn
/// builder: with AGOPENWEB_UTURN_PLANNER=search, <see cref="YouTurnCreationService.CreateTurnPath"/> asks
/// here for the path, and everything about the operator stays the state machine's (which pass, when,
/// the trigger, the messages, following the turn). The field and the pass table are made once for a
/// track, a boundary and the turn settings, and kept; a turn found is kept until the tractor reaches
/// its start, a turn refused until something changes. Not covered, so today's builder makes those
/// turns: a tool offset, a trailed tool, a closed track or a pivot.
/// </summary>
public sealed class SearchTurnBuilder
{
    public static bool Enabled => Environment.GetEnvironmentVariable("AGOPENWEB_UTURN_PLANNER") == "search";

    static SearchTurnBuilder()
    {
        // The limits the offline walks settled on, unless the run sets its own.
        if (Environment.GetEnvironmentVariable("SPIKE_MAX_POSES") == null) Environment.SetEnvironmentVariable("SPIKE_MAX_POSES", "5000");
        if (Environment.GetEnvironmentVariable("SPIKE_MAX_LEN") == null) Environment.SetEnvironmentVariable("SPIKE_MAX_LEN", "250");
    }

    public readonly record struct Built(List<Vec3>? Path, Vec3? ArcStart, string? Reason, bool Unsupported);

    private readonly record struct Key(Models.Track.Track Track, List<Vec3> Points, int Count, Boundary Boundary, int Fence, int Holes,
        bool Hard, double Width, double Nudge, double FromBoundary, double Radius, double Reach);

    private Key _key;
    private TurnPlanning.Field? _field;
    private TurnSearchSpike.Sdf? _sdf;
    private double _aE, _aN, _h;
    private readonly Dictionary<(int K, PassTables.Piece Piece, int Dir, int K2), TurnPlanning.Plan> _plans = new();
    public readonly TurnSearchSpike.Stats Stats = new();
    public double TableMs;

    private double Across(double e, double n) => (e - _aE) * Math.Cos(_h) - (n - _aN) * Math.Sin(_h);
    private double Along(double e, double n) => (e - _aE) * Math.Sin(_h) + (n - _aN) * Math.Cos(_h);
    private (double E, double N) World(double x, double y) =>
        (_aE + x * Math.Cos(_h) + y * Math.Sin(_h), _aN - x * Math.Sin(_h) + y * Math.Cos(_h));

    private int _lastPass;

    /// <summary>
    /// Made ready for this track, boundary and settings (the field and the pass table built when any of them
    /// changed). False when the planner does not cover the set-up: today's code then answers.
    /// </summary>
    public bool Observe(Models.Track.Track track, Boundary? boundary, GuidanceWorkingState guidance, ConfigurationStore config)
    {
        if (!Enabled || boundary?.OuterBoundary is not { IsValid: true } outer || track.Points.Count < 2 || track.IsClosed || track.IsPivot
            || Math.Abs(config.Tool.Offset) > 0.001 || config.Tool.IsToolTrailing)
        { _field = null; return false; }
        double width = config.ActualToolWidth - config.Tool.Overlap;
        var reachSides = PassEnds.RigSides(config, onToolLine: true);
        var key = new Key(track, track.Points, track.Points.Count, boundary, outer.Points.Count, boundary.InnerBoundaries.Sum(b => b.Points.Count),
            outer.IsHard, width, guidance.NudgeOffset, config.Guidance.UTurnDistanceFromBoundary, config.Guidance.UTurnRadius,
            Math.Max(reachSides.Left, reachSides.Right));
        if (_field == null || key != _key) Prepare(key, track, boundary, outer);
        Last = this;
        _lastPass = guidance.HowManyPathsAway;
        return true;
    }

    private bool For(Models.Track.Track track) => _field != null && ReferenceEquals(track, _key.Track);

    /// <summary>The piece of pass k the point is on, and how far along the pass.</summary>
    private (PassTables.Piece? Piece, double S) On(Position p, int k)
    {
        if (_field!.Lines.Get(k) == null) return (null, 0);
        double s = _field.Lines.Nearest(k, Across(p.Easting, p.Northing), Along(p.Easting, p.Northing)).S;
        return (_field.Table.Pieces.GetValueOrDefault(k)?.FirstOrDefault(q => s >= q.From - 5 && s <= q.To + 5), s);
    }

    /// <summary>The pass table's answer to "how far to the end of this pass": to the end of the piece the tractor is on;
    /// <see cref="double.MaxValue"/> past it or on no piece. Null: the planner is not in use for this track.</summary>
    public double? DistanceToEnd(Models.Track.Track track, Position p, int k, bool sameWay)
    {
        if (!For(track)) return null;
        var (piece, s) = On(p, k);
        int dir = sameWay ? 1 : -1;
        if (piece == null) { Ahead = null; return double.MaxValue; }
        double d = (piece.End(dir) - s) * dir;
        if (_aheadOf != (k, piece, dir)) { _aheadOf = (k, piece, dir); _aheadCause = CauseOfEnd(k, piece, dir); }
        Ahead = d >= 0 ? new PassEnd(k, d, piece.To - piece.From, _aheadCause) : null;
        return d >= 0 ? d : double.MaxValue;
    }

    /// <summary>The way pass k runs where the tractor is (towards the track's last point), as a compass heading in
    /// radians. A pass far from a curved track does not run the way the track does at its nearest point. Null: the
    /// planner is not in use for this track, or there is no such pass.</summary>
    public double? PassHeading(Models.Track.Track track, Position p, int k)
    {
        if (!For(track) || _field!.Lines.Get(k) == null) return null;
        double s = _field.Lines.Nearest(k, Across(p.Easting, p.Northing), Along(p.Easting, p.Northing)).S;
        double th = _field.Lines.Pose(k, s).Th, c = Math.Cos(th), sn = Math.Sin(th);
        return Math.Atan2(c * Math.Cos(_h) + sn * Math.Sin(_h), -c * Math.Sin(_h) + sn * Math.Cos(_h));
    }

    /// <summary>What ends a stretch of pass.</summary>
    public enum EndCause { Boundary, Obstacle, EndOfLine }

    /// <summary>The end ahead of the tractor on the pass it drives: the data a warning needs. How far it is, how long
    /// the stretch of pass is (so a share of it left can be told), and what ends it.</summary>
    public readonly record struct PassEnd(int Pass, double Distance, double Length, EndCause Cause)
    {
        public double ShareLeft => Length > 0 ? Math.Clamp(Distance / Length, 0, 1) : 0;
    }

    /// <summary>The end ahead, from the last <see cref="DistanceToEnd"/> (every GPS cycle on a pass); null on no stretch of pass.</summary>
    public PassEnd? Ahead { get; private set; }
    /// <summary>SPIKE: the builder in use, for the walker to read <see cref="Ahead"/>.</summary>
    public static SearchTurnBuilder? Last;
    private (int, PassTables.Piece?, int) _aheadOf; private EndCause _aheadCause;

    private EndCause CauseOfEnd(int k, PassTables.Piece piece, int dir)
    {
        var f = _field!; var line = f.Lines.Get(k)!;
        // Just past the end: an obstacle nearer than the U-turn distance to the tractor or the implement, the line's own
        // end, or else the boundary (its turn line, or a hard fence the implement would reach over).
        for (double a = 0.25; a <= 1; a += 0.25)
        {
            double at = piece.End(dir) + dir * a;
            if (at < line.Lo || at > line.Hi) return EndCause.EndOfLine;
            var q = f.Lines.Pose(k, at);
            if (_sdf!.Holes != null && TurnSearchSpike.ObstacleBlocks(f, _sdf, q.X, q.Y, q.Th)) return EndCause.Obstacle;
        }
        return EndCause.Boundary;
    }


    public bool? HasPass(Models.Track.Track track, int k) => For(track) ? _field!.Table.Pieces.ContainsKey(k) : null;

    /// <summary>The turn from where the tractor is on pass k onto pass k2: kept until the tractor reaches its start;
    /// a turn refused stays refused at this end.</summary>
    private TurnPlanning.Plan PlanFor(Position p, int k, bool sameWay, int k2)
    {
        var f = _field!; int dir = sameWay ? 1 : -1;
        if (f.Lines.Get(k) == null || f.Lines.Get(k2) == null || !f.Table.Pieces.ContainsKey(k2)) return new TurnPlanning.Plan { Miss = "there is no pass there" };
        var (piece, s) = On(p, k);
        if (piece == null) return new TurnPlanning.Plan { Miss = "the tractor is not on a stretch of pass that can be worked" };
        if (!_plans.TryGetValue((k, piece, dir, k2), out var plan) || plan.Found && (plan.StartS - s) * dir < 2)
            _plans[(k, piece, dir, k2)] = plan = TurnSearchSpike.Search(f, _sdf!, k, piece, dir, k2, s, Stats);
        return plan;
    }

    /// <summary>Can a turn at the end ahead land on pass k2: a turn is found. One answer for the state machine's
    /// question and for the turn itself. Null: the planner is not in use for this track.</summary>
    public bool? Landable(Models.Track.Track track, Position p, int? fromPass, bool sameWay, int k2) =>
        For(track) ? PlanFor(p, fromPass ?? _lastPass, sameWay, k2).Found : null;

    /// <summary>Why not, in the planner's words.</summary>
    public string? WhyNot(Models.Track.Track track, Position p, int? fromPass, bool sameWay, int k2) =>
        For(track) ? PlanFor(p, fromPass ?? _lastPass, sameWay, k2).Miss : null;

    public Built Build(Position position, Models.Track.Track track, Boundary? boundary, GuidanceWorkingState guidance,
        YouTurnWorkingState turn, ConfigurationStore config)
    {
        if ((turn.ReturnPassTargetPath ?? turn.PlannedNextPath) is not { } k2 || !Observe(track, boundary, guidance, config))
            return new Built(null, null, null, Unsupported: true);
        var lines = _field!.Lines;
        int k = guidance.HowManyPathsAway, dir = guidance.IsHeadingSameWay ? 1 : -1;
        var plan = PlanFor(position, k, guidance.IsHeadingSameWay, k2);
        if (!plan.Found) return new Built(null, null, plan.Miss, false);

        // The path the state machine takes: a leg on the pass driven, the turn, a leg on the next pass.
        var pts = new List<(double X, double Y)>();
        for (double a = 4; a > 0.2; a -= 0.4) { var q = lines.Pose(k, plan.StartS - dir * a); pts.Add((q.X, q.Y)); }
        int arcAt = pts.Count;
        pts.AddRange(plan.Path!);
        for (double a = 0.4; a <= 12; a += 0.4) { var q = lines.Pose(k2, plan.EndS - dir * a); pts.Add((q.X, q.Y)); }
        var path = new List<Vec3>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            int j = i + 1 < pts.Count ? i + 1 : i, i0 = j == i ? i - 1 : i;
            var (e, n) = World(pts[i].X, pts[i].Y); var (e0, n0) = World(pts[i0].X, pts[i0].Y); var (e1, n1) = World(pts[j].X, pts[j].Y);
            path.Add(new Vec3(e, n, Math.Atan2(e1 - e0, n1 - n0)));
        }
        return new Built(path, path[arcAt], null, false);
    }

    private void Prepare(Key key, Models.Track.Track track, Boundary boundary, BoundaryPolygon outer)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _key = key; _plans.Clear();
        var a = track.Points[0]; var b = track.Points[^1];
        _aE = a.Easting; _aN = a.Northing; _h = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
        double edge = Models.Track.PassGeometry.Offset(track, 0, key.Width, key.Nudge);
        var f = new TurnPlanning.Field
        {
            Fence = outer.Points.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList(),
            Holes = boundary.InnerBoundaries.Where(h => h.IsValid && !h.IsDriveThrough)
                .Select(h => h.Points.Select(p => (Across(p.Easting, p.Northing), Along(p.Easting, p.Northing))).ToList()).ToList(),
            FromBoundary = key.FromBoundary, Width = key.Width, Radius = key.Radius, Hard = key.Hard, Edge = edge,
        };
        f.Lines = track.Points.Count == 2 ? PassLines.Straight(key.Width, edge) : new PassLines(k =>
        {
            var pass = CurveProcessing.CurvePass(track.Points, Models.Track.PassGeometry.Offset(track, k, key.Width, key.Nudge), false, key.Radius);
            return pass.Points.Count < 2 ? null
                : CurveProcessing.ExtendPass(pass).Select(q => (Across(q.Easting, q.Northing), Along(q.Easting, q.Northing))).ToList();
        });
        _sdf = TurnSearchSpike.BuildSdf(f);
        int lo = int.MaxValue, hi = int.MinValue;
        foreach (var p in f.Fence)
        {
            int k = track.Points.Count == 2 ? (int)Math.Floor((p.X - edge) / key.Width + 0.5) : f.Lines.NearestPass(p.X, p.Y, key.Width);
            lo = Math.Min(lo, k); hi = Math.Max(hi, k);
        }
        f.Table = TurnSearchSpike.TableFor(f, _sdf, lo - 3, hi + 3, key.Reach);
        _field = f;
        TableMs = sw.Elapsed.TotalMilliseconds;
    }
}
