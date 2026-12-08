// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>A rule a turn breaks, and by how many metres (degrees for LANDS-ACROSS).</summary>
public sealed record Breach(string Rule, double By, string Text)
{
    public override string ToString() => Text;
}

/// <summary>A turn to judge: its path, the pass it leaves and the pass it lands on, each with the way
/// it is driven, where the tractor was when the turn was asked for (when known), and the lengths of the run
/// driven and the run landed on where either is under the landing room.</summary>
public sealed record JudgedTurn(IReadOnlyList<Vec3> Path, int FromPass, Along Way, int ToPass, Along LandWay, Vec3? Tractor = null,
    (double Driven, double Landed)? Runs = null)
{
    /// <summary>The runs at the end a stretch is left by and the end another is landed at, where the table says
    /// both are short of the landing room; otherwise null.</summary>
    public static (double Driven, double Landed)? ShortRuns(Stretch from, Along way, Stretch to, Along landWay) =>
        from.EndAhead(way).WhyNot is { Reason: RefusalReason.NoRoomToLand } driven
        && (landWay == Along.WithTrack ? to.Low : to.High).WhyNot is { Reason: RefusalReason.NoRoomToLand } landed
            ? (driven.Have, landed.Have) : null;
}

/// <summary>What the judge measured of a turn, and the rules it breaks.</summary>
public sealed class Verdict
{
    public List<Breach> Breaches { get; } = new();
    public bool Clean => Breaches.Count == 0;

    /// <summary>The turn itself: from where the path leaves the pass driven to where it joins the pass landed on.</summary>
    public double Length;
    /// <summary>The plain turn between two passes this far apart, with no field in the way.</summary>
    public double PlainLength;
    public double MinFence = double.MaxValue;              // the tractor to the fence; negative outside
    public double MinObstacle = double.MaxValue;           // the tractor to the nearest obstacle; negative on it
    public double MinImplementFence = double.MaxValue;     // the implement to the fence, off the passes
    public double MinImplementObstacle = double.MaxValue;  // the implement to the nearest obstacle, off the passes
    public double MinRadius = double.MaxValue;
    public double MaxGap;
    public double LandOff, LandAcrossDeg, LandRoom;
    /// <summary>Where the path's start along the pass driven ends (what lies before it is left out of <see cref="Length"/>).</summary>
    public Vec2 LeadEnd;
    /// <summary>The path, with the pass ahead of where it lands, goes over its own line (a keyhole turn): measured, not a breach.</summary>
    public bool CrossesItself;
    /// <summary>How many times the plain turn's length the turn is.</summary>
    public double TimesPlain => PlainLength > 0 ? Length / PlainLength : 0;

    public override string ToString() => Clean ? "clean" : string.Join("; ", Breaches);
}

/// <summary>
/// The judge of Plans/UTURN_PLANNER_BUILD_PLAN.md (step 1.1): it takes a field, a rig and any path,
/// whoever made it, and says which rules the path breaks. It shares no code with the planner: its
/// geometry is its own, and where a pass lies and where the implement is behind a tractor it takes
/// from what the app itself steers and draws by (<see cref="CurveProcessing.CurvePass"/>,
/// <see cref="ImplementSweptPath"/>, <see cref="PlannerInputs.SteerOffset"/>).
/// <para>The rules: the path has no gap and does not reverse; the tractor stays in the field, off
/// every obstacle and the U-turn distance from both; off the passes the implement keeps that
/// distance from a hard fence and from every obstacle, and on a pass it stays inside a hard fence;
/// no bend is tighter than the radius; the path starts on the pass driven, not behind the tractor;
/// it ends on the pass landed on, along it, the right way, with the landing room ahead; and the
/// turn is no longer than Max Turn Length.</para>
/// </summary>
public sealed class TurnJudge
{
    /// <summary>What a measured distance may be short by before it is a breach: the paths are points.</summary>
    public const double Tolerance = 0.3;
    private const double OnLine = 0.3, MaxGap = 5.0, BarStep = 0.5, LegAngle = 3 * Math.PI / 180;

    private readonly PlannerInputs _in;
    private readonly double _reach;
    private readonly Dictionary<(int, Along), PassLine> _lines = new();

    public TurnJudge(PlannerInputs inputs)
    {
        _in = inputs;
        double e0 = double.MaxValue, e1 = double.MinValue, n0 = double.MaxValue, n1 = double.MinValue;
        foreach (var p in inputs.Field.Fence)
        {
            e0 = Math.Min(e0, p.Easting); e1 = Math.Max(e1, p.Easting);
            n0 = Math.Min(n0, p.Northing); n1 = Math.Max(n1, p.Northing);
        }
        var a = inputs.Track.Points[0];
        double far = 0;
        foreach (var (e, n) in new[] { (e0, n0), (e0, n1), (e1, n0), (e1, n1) })
            far = Math.Max(far, Math.Sqrt((e - a.Easting) * (e - a.Easting) + (n - a.Northing) * (n - a.Northing)));
        _reach = far + 50;
    }

    /// <summary>The plain turn between two passes <paramref name="apart"/> metres apart: a half circle
    /// and the straight between, or, nearer than twice the radius, the loop of three arcs.</summary>
    public static double PlainTurnLength(double radius, double apart)
    {
        apart = Math.Abs(apart);
        if (apart >= 2 * radius) return Math.PI * radius + (apart - 2 * radius);
        double alpha = Math.Acos((2 * radius + apart) / (4 * radius));
        return radius * (Math.PI + 4 * alpha);
    }

    /// <summary>The line the tractor steers on a pass driven one way, as the app makes it
    /// (<c>GuidanceStep</c>): an AB line carried on past both fences; a curve's pass from
    /// <see cref="CurveProcessing.CurvePass"/> with no bend tighter than the U-turn radius, run on
    /// past its ends (<see cref="CurveProcessing.ExtendPass"/>); a closed track's ring; a pivot's
    /// circle.</summary>
    public PassLine Line(int pass, Along way)
    {
        if (_lines.TryGetValue((pass, way), out var line)) return line;
        double off = _in.SteerOffset(pass, way);
        var pts = _in.Track.Points;
        List<Vec3> made;
        if (_in.Track.IsPivot)
        {
            var (centre, radius) = new Models.Track.Track { Points = pts.ToList(), IsClosed = _in.Track.IsClosed }.PivotCircle();
            made = CurveProcessing.PivotPass(centre, radius, off);
        }
        else if (pts.Count == 2)
        {
            double h = Math.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
            double fe = Math.Sin(h), fn = Math.Cos(h), re = Math.Cos(h), rn = -Math.Sin(h);
            double ae = pts[0].Easting + re * off, an = pts[0].Northing + rn * off;
            made = new List<Vec3> { new(ae - fe * _reach, an - fn * _reach, h), new(ae + fe * _reach, an + fn * _reach, h) };
        }
        else
        {
            // The app offsets a curve by its points' headings; the planner's track carries none, so they are worked out here.
            var headed = CurveProcessing.CalculateHeadings(pts.ToList());
            bool closed = _in.Track.IsClosed;
            var curve = Math.Abs(off) < 0.01 ? CurveProcessing.ReferencePass(headed, closed) : CurveProcessing.CurvePass(headed, off, closed, _in.Settings.Radius);
            made = closed || curve.Points.Count < 2 ? curve.Points : CurveProcessing.ExtendPass(curve);
        }
        return _lines[(pass, way)] = new PassLine(made.Select(p => new Vec2(p.Easting, p.Northing)).ToList());
    }

    public Verdict Judge(JudgedTurn turn)
    {
        var v = new Verdict();
        var p = turn.Path;
        double d = _in.Settings.DistanceFromBoundary;
        void Add(string rule, double by, FormattableString text)
        {
            if (v.Breaches.All(b => b.Rule != rule)) v.Breaches.Add(new Breach(rule, by, rule + ": " + text.ToString(CultureInfo.InvariantCulture)));
        }
        if (p.Count < 3) { Add("NO-PATH", 0, $"{p.Count} points"); return v; }

        var from = Line(turn.FromPass, turn.Way);
        var to = Line(turn.ToPass, turn.LandWay);
        if (from.Count < 2 || to.Count < 2) { Add("NO-PASS", 0, $"pass {(from.Count < 2 ? turn.FromPass : turn.ToPass)} has no line"); return v; }

        // Where the turn itself is: after the leg on the pass driven, before the leg on the pass landed on. A point
        // is on a leg when it is on the line and the path runs along it there: the first metres of an arc out of a
        // pass are still within reach of the line, and are the turn. A step across a corner of the line runs between
        // the line's headings either side of it (G06 slant: a lead-out of 1 m steps over a corner of 11 degrees).
        bool OnLeg(int i, PassLine line, Along way)
        {
            var at = line.Project(p[i].Easting, p[i].Northing);
            if (at.Off > OnLine) return false;
            int a = Math.Min(i, p.Count - 2);
            double h = Math.Atan2(p[a + 1].Easting - p[a].Easting, p[a + 1].Northing - p[a].Northing);
            double turn = way == Along.WithTrack ? 0 : Math.PI;
            double w0 = line.Project(p[a].Easting, p[a].Northing).Heading + turn;
            double w1 = line.Project(p[a + 1].Easting, p[a + 1].Northing).Heading + turn;
            static double Off(double x, double y) => Math.Abs(Math.IEEERemainder(x - y, 2 * Math.PI));
            return Off(h, w0) + Off(h, w1) < Off(w0, w1) + 2 * LegAngle;
        }
        int lead = 0;
        while (lead + 1 < p.Count && OnLeg(lead, from, turn.Way)) lead++;
        int join = p.Count - 1;
        while (join > lead && OnLeg(join - 1, to, turn.LandWay)) join--;

        var cum = new double[p.Count];
        for (int i = 1; i < p.Count; i++)
        {
            double gap = Dist(p[i - 1], p[i]);
            cum[i] = cum[i - 1] + gap;
            v.MaxGap = Math.Max(v.MaxGap, gap);
        }
        if (v.MaxGap > MaxGap) Add("GAP", v.MaxGap, $"{v.MaxGap:F1} m between two points");
        v.Length = cum[join] - cum[lead];
        v.LeadEnd = new Vec2(p[lead].Easting, p[lead].Northing);
        v.PlainLength = PlainTurnLength(_in.Settings.Radius,
            _in.SteerOffset(turn.ToPass, turn.LandWay) - _in.SteerOffset(turn.FromPass, turn.Way));

        // Over its own line: two pieces more than 3 m of path apart that cross, the pass landed on counted for the
        // landing room ahead (a keyhole turn ends short of its own line, and the tractor drives over it on the pass).
        var line = p.Select(pt => new Vec2(pt.Easting, pt.Northing)).ToList();
        var along = new List<double>(cum);
        double landS = to.Project(p[^1].Easting, p[^1].Northing).S;
        for (double ahead = 1; ahead <= _in.Settings.LandingRoom; ahead++)
        {
            double sAhead = landS + (int)turn.LandWay * ahead;
            if (sAhead < 0 || sAhead > to.Length) break;
            var pt = to.PointAt(sAhead);
            line.Add(new Vec2(pt.Easting, pt.Northing)); along.Add(cum[^1] + ahead);
        }
        for (int i = 0; i + 1 < p.Count && !v.CrossesItself; i++)
            for (int j = i + 2; j + 1 < line.Count; j++)
            {
                if (along[j] - along[i + 1] < 3) continue;
                double ax = line[i + 1].Easting - line[i].Easting, ay = line[i + 1].Northing - line[i].Northing;
                double bx = line[j + 1].Easting - line[j].Easting, by = line[j + 1].Northing - line[j].Northing;
                double cx = line[j].Easting - line[i].Easting, cy = line[j].Northing - line[i].Northing, den = ax * by - ay * bx;
                if (Math.Abs(den) < 1e-12) continue;
                double onFirst = (cx * by - cy * bx) / den, onSecond = (cx * ay - cy * ax) / den;
                if (onFirst >= 0 && onFirst <= 1 && onSecond >= 0 && onSecond <= 1) { v.CrossesItself = true; break; }
            }

        // Forward only: no step that turns back on the one before.
        for (int i = 2; i < p.Count; i++)
        {
            double ae = p[i - 1].Easting - p[i - 2].Easting, an = p[i - 1].Northing - p[i - 2].Northing;
            double be = p[i].Easting - p[i - 1].Easting, bn = p[i].Northing - p[i - 1].Northing;
            if (ae * ae + an * an < 1e-6 || be * be + bn * bn < 1e-6) continue;
            if (ae * be + an * bn < 0) { Add("REVERSES", cum[i - 1], $"the path turns back on itself {cum[i - 1]:F1} m along"); break; }
        }

        // The tractor.
        for (int i = 0; i < p.Count; i++)
        {
            v.MinFence = Math.Min(v.MinFence, FenceDistance(p[i].Easting, p[i].Northing));
            v.MinObstacle = Math.Min(v.MinObstacle, ObstacleDistance(p[i].Easting, p[i].Northing));
        }
        if (v.MinFence < 0) Add("LEAVES-FIELD", -v.MinFence, $"the tractor is {-v.MinFence:F1} m outside the fence");
        else if (v.MinFence < d - Tolerance) Add("NEAR-FENCE", d - v.MinFence, $"the tractor comes {v.MinFence:F1} m from the fence, {d:F1} m set");
        if (v.MinObstacle < 0) Add("ON-OBSTACLE", -v.MinObstacle, $"the tractor is {-v.MinObstacle:F1} m inside an obstacle");
        else if (v.MinObstacle < d - Tolerance) Add("NEAR-OBSTACLE", d - v.MinObstacle, $"the tractor comes {v.MinObstacle:F1} m from an obstacle, {d:F1} m set");

        // The implement, where the app itself puts it behind a tractor on this path.
        var swept = ImplementSweptPath.Compute(p, _in.Rig.Tool);
        bool body = swept.FrontLeft.Count == p.Count && swept.RearLeft.Count == p.Count && _in.Rig.Tool.Length > 0;
        double onPassFence = double.MaxValue;
        for (int i = 0; i < p.Count && swept.LeftEdge.Count == p.Count; i++)
        {
            bool onPass = i <= lead || i >= join;
            void Bar(Vec3 a, Vec3 b)
            {
                int n = Math.Max(1, (int)Math.Ceiling(Dist(a, b) / BarStep));
                for (int k = 0; k <= n; k++)
                {
                    double e = a.Easting + (b.Easting - a.Easting) * k / n, nn = a.Northing + (b.Northing - a.Northing) * k / n;
                    if (onPass) { onPassFence = Math.Min(onPassFence, FenceDistance(e, nn)); continue; }
                    v.MinImplementFence = Math.Min(v.MinImplementFence, FenceDistance(e, nn));
                    v.MinImplementObstacle = Math.Min(v.MinImplementObstacle, ObstacleDistance(e, nn));
                }
            }
            if (body) { Bar(swept.FrontLeft[i], swept.FrontRight[i]); Bar(swept.RearLeft[i], swept.RearRight[i]); }
            else Bar(swept.LeftEdge[i], swept.RightEdge[i]);
        }
        if (_in.Field.FenceIsHard)
        {
            if (v.MinImplementFence < 0 || onPassFence < -Tolerance)
                Add("IMPLEMENT-OVER-HARD-FENCE", -Math.Min(v.MinImplementFence, onPassFence), $"the implement is {-Math.Min(v.MinImplementFence, onPassFence):F1} m over the hard fence");
            else if (v.MinImplementFence < d - Tolerance)
                Add("IMPLEMENT-NEAR-HARD-FENCE", d - v.MinImplementFence, $"the implement comes {v.MinImplementFence:F1} m from the hard fence in the turn, {d:F1} m set");
        }
        if (v.MinImplementObstacle < 0) Add("IMPLEMENT-ON-OBSTACLE", -v.MinImplementObstacle, $"the implement is {-v.MinImplementObstacle:F1} m inside an obstacle in the turn");
        else if (v.MinImplementObstacle < d - Tolerance) Add("IMPLEMENT-NEAR-OBSTACLE", d - v.MinImplementObstacle, $"the implement comes {v.MinImplementObstacle:F1} m from an obstacle in the turn, {d:F1} m set");

        // The tightest bend: the heading's change over 4 m of path, a heading being a chord of 1 m or more, so
        // that the points' own scatter and the small kink where two arcs join do not count. The turn's own, from
        // the leg on the pass left to the leg on the pass landed on: the legs follow the passes, whose shape is not
        // the turn's (G12 slant: a lead-out round a bend of the pass tighter than the radius).
        double HeadAt(int i)
        {
            int j = i; while (j + 1 <= join && cum[j] - cum[i] < 1) j++;
            return j == i || cum[j] - cum[i] < 1 ? double.NaN : Math.Atan2(p[j].Easting - p[i].Easting, p[j].Northing - p[i].Northing);
        }
        for (int i = lead, j = lead; i <= join; i++)
        {
            while (j <= join && cum[j] - cum[i] < 4) j++;
            if (j > join) break;
            double h1 = HeadAt(i), h2 = HeadAt(j);
            if (double.IsNaN(h1) || double.IsNaN(h2)) break;
            double dh = Math.Abs(Math.IEEERemainder(h2 - h1, 2 * Math.PI));
            if (dh > 1e-6) v.MinRadius = Math.Min(v.MinRadius, (cum[j] - cum[i]) / dh);
        }
        if (v.MinRadius < _in.Settings.Radius * 0.85)
            Add("TIGHTER-THAN-RADIUS", _in.Settings.Radius - v.MinRadius, $"a bend of {v.MinRadius:F1} m radius, {_in.Settings.Radius:F1} m set");

        // Where it starts.
        // Beside the pass carried on past its end: a turn may be taken up just past the end of the pass's line (G27).
        var start = from.Project(p[0].Easting, p[0].Northing);
        double startOff = from.Beside(p[0].Easting, p[0].Northing);
        if (startOff > OnLine) Add("STARTS-OFF-PASS", startOff, $"the path starts {startOff:F2} m beside pass {turn.FromPass}");
        if (turn.Tractor is { } t)
        {
            double behind = (from.Project(t.Easting, t.Northing).S - start.S) * (int)turn.Way;
            if (behind > 0.5) Add("STARTS-BEHIND", behind, $"the path starts {behind:F1} m behind the tractor");
        }

        // Where it lands.
        var end = to.Project(p[^1].Easting, p[^1].Northing);
        v.LandOff = end.Off;
        if (end.Off > OnLine) Add("LANDS-OFF-PASS", end.Off, $"the path ends {end.Off:F2} m beside pass {turn.ToPass}");
        int back = p.Count - 2;
        while (back > 0 && Dist(p[back], p[^1]) < 1) back--;
        double endH = Math.Atan2(p[^1].Easting - p[back].Easting, p[^1].Northing - p[back].Northing);
        // The pass's way at both ends of that last step: a step over a corner of the pass's line runs between the two,
        // as the pass itself does, and is across only by as much as it is outside them.
        double landTurn = turn.LandWay == Along.WithTrack ? 0 : Math.PI;
        double want0 = to.Project(p[back].Easting, p[back].Northing).Heading + landTurn, want1 = end.Heading + landTurn;
        static double Apart(double x, double y) => Math.Abs(Math.IEEERemainder(x - y, 2 * Math.PI));
        double across = Apart(endH, want0) + Apart(endH, want1) <= Apart(want0, want1) + 1e-9 ? 0 : Math.Min(Apart(endH, want0), Apart(endH, want1));
        v.LandAcrossDeg = across * 180 / Math.PI;
        if (v.LandAcrossDeg > 10) Add("LANDS-ACROSS", v.LandAcrossDeg, $"the path ends {v.LandAcrossDeg:F0} degrees off the way pass {turn.ToPass} is driven");
        double s0 = to.Project(p[join].Easting, p[join].Northing).S, room = 0;
        for (; room < 10 * _in.Settings.LandingRoom; room += 0.5)
        {
            double s = s0 + (int)turn.LandWay * room;
            if (s < 0 || s > to.Length) break;
            var q = to.PointAt(s);
            if (FenceDistance(q.Easting, q.Northing) < d - Tolerance || ObstacleDistance(q.Easting, q.Northing) < d - Tolerance) break;
        }
        v.LandRoom = room;
        // A corner that widens: with less than the landing room on the run driven, a longer run may be landed on
        // though it is short too, with half of it ahead of the landing. The two runs are the table's (a run can end
        // where the implement does not fit, which the tractor's line does not show).
        bool widens = turn.Runs is { } runs && runs.Driven < _in.Settings.LandingRoom && runs.Landed > runs.Driven && room >= runs.Landed / 2 - 1.5;
        if (room < _in.Settings.LandingRoom - 0.5 && !widens)
            Add("LANDS-WITHOUT-ROOM", _in.Settings.LandingRoom - room, $"{room:F0} m of pass {turn.ToPass} ahead of the landing, {_in.Settings.LandingRoom:F0} m needed");

        if (v.Length > _in.Settings.MaxTurnLength + 1)
            Add("LONGER-THAN-MAX", v.Length - _in.Settings.MaxTurnLength, $"the turn is {v.Length:F0} m, Max Turn Length {_in.Settings.MaxTurnLength:F0} m");
        return v;
    }

    // ── The judge's own geometry ────────────────────────────────────────────────────────────────

    /// <summary>Metres to the fence: negative outside the field.</summary>
    public double FenceDistance(double e, double n)
    {
        double dist = ToRing(_in.Field.Fence, e, n);
        return InRing(_in.Field.Fence, e, n) ? dist : -dist;
    }

    /// <summary>Metres to the nearest obstacle: negative on one. <see cref="double.MaxValue"/> with none.</summary>
    public double ObstacleDistance(double e, double n)
    {
        double best = double.MaxValue;
        foreach (var ring in _in.Field.Obstacles)
        {
            double dist = ToRing(ring, e, n);
            best = Math.Min(best, InRing(ring, e, n) ? -dist : dist);
        }
        return best;
    }

    private static bool InRing(IReadOnlyList<Vec2> ring, double e, double n)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if ((ring[i].Northing > n) != (ring[j].Northing > n)
                && e < (ring[j].Easting - ring[i].Easting) * (n - ring[i].Northing) / (ring[j].Northing - ring[i].Northing) + ring[i].Easting)
                inside = !inside;
        return inside;
    }

    private static double ToRing(IReadOnlyList<Vec2> ring, double e, double n)
    {
        double best = double.MaxValue;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Count];
            best = Math.Min(best, PassLine.ToSegment(a.Easting, a.Northing, b.Easting, b.Northing, e, n).Dist2);
        }
        return Math.Sqrt(best);
    }

    private static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));
}

/// <summary>A line of points, measured along: the judge's and the plain walk's idea of a pass.</summary>
public sealed class PassLine
{
    private readonly List<Vec2> _pts;
    private readonly double[] _cum;

    public PassLine(List<Vec2> points)
    {
        _pts = points;
        _cum = new double[Math.Max(1, points.Count)];
        for (int i = 1; i < points.Count; i++)
            _cum[i] = _cum[i - 1] + Math.Sqrt(Math.Pow(points[i].Easting - points[i - 1].Easting, 2) + Math.Pow(points[i].Northing - points[i - 1].Northing, 2));
    }

    public int Count => _pts.Count;
    public double Length => _cum[^1];

    /// <summary>The nearest point of the line: how far along it is, how far beside it the point lies,
    /// and the line's heading there (radians, clockwise from north).</summary>
    public (double S, double Off, double Heading) Project(double e, double n)
    {
        double best = double.MaxValue, s = 0, h = 0;
        for (int i = 0; i + 1 < _pts.Count; i++)
        {
            var (d2, t) = ToSegment(_pts[i].Easting, _pts[i].Northing, _pts[i + 1].Easting, _pts[i + 1].Northing, e, n);
            if (d2 >= best) continue;
            best = d2;
            s = _cum[i] + t * (_cum[i + 1] - _cum[i]);
            h = Math.Atan2(_pts[i + 1].Easting - _pts[i].Easting, _pts[i + 1].Northing - _pts[i].Northing);
        }
        return (s, Math.Sqrt(best), h);
    }

    /// <summary>How far beside the line a point lies, the line carried on straight past its ends: a point ahead of
    /// an end, along the line's way there, is beside it by as much as it is off that way, not by its distance from
    /// the end.</summary>
    public double Beside(double e, double n)
    {
        var at = Project(e, n);
        if (_pts.Count < 2) return at.Off;
        foreach (var (a, b, past) in new[] { (_pts[0], _pts[1], at.S <= 0), (_pts[^1], _pts[^2], at.S >= Length) })
        {
            double de = b.Easting - a.Easting, dn = b.Northing - a.Northing, len = Math.Sqrt(de * de + dn * dn);
            if (!past || len == 0 || (e - a.Easting) * de + (n - a.Northing) * dn >= 0) continue;
            return Math.Abs((e - a.Easting) * dn - (n - a.Northing) * de) / len;
        }
        return at.Off;
    }

    /// <summary>The point <paramref name="s"/> metres along, with the line's heading there.</summary>
    public Vec3 PointAt(double s)
    {
        s = Math.Clamp(s, 0, Length);
        int i = Array.BinarySearch(_cum, s);
        if (i < 0) i = ~i - 1;
        i = Math.Clamp(i, 0, _pts.Count - 2);
        double seg = _cum[i + 1] - _cum[i], t = seg > 0 ? (s - _cum[i]) / seg : 0;
        return new Vec3(_pts[i].Easting + (_pts[i + 1].Easting - _pts[i].Easting) * t, _pts[i].Northing + (_pts[i + 1].Northing - _pts[i].Northing) * t,
            Math.Atan2(_pts[i + 1].Easting - _pts[i].Easting, _pts[i + 1].Northing - _pts[i].Northing));
    }

    internal static (double Dist2, double T) ToSegment(double ae, double an, double be, double bn, double e, double n)
    {
        double de = be - ae, dn = bn - an, len2 = de * de + dn * dn;
        double t = len2 > 0 ? Math.Clamp(((e - ae) * de + (n - an) * dn) / len2, 0, 1) : 0;
        double xe = ae + t * de - e, xn = an + t * dn - n;
        return (xe * xe + xn * xn, t);
    }
}
