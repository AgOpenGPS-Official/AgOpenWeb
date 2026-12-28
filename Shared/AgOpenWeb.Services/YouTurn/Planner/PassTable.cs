// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The pass table (Plans/UTURN_PLANNER_BUILD_PLAN.md, step 1.3): every pass of a track cut once
/// into the stretches that can be worked. It answers the planner's first two questions: the
/// passes, and where a point is on one and where the pass ends ahead of it.
/// <para><b>A pass is a line of any shape.</b> It is the line the app makes for that pass: an AB
/// line carried on past both fences, a curve's pass from <see cref="CurveProcessing.CurvePass"/>
/// with no bend tighter than the U-turn radius and run on past its ends
/// (<see cref="CurveProcessing.ExtendPass"/>: not past an end that is the line's real end), a
/// closed track's ring, a pivot's circle. A place on it is a distance along it, <c>s</c>: on an AB
/// line from abreast of A, so that the same <c>s</c> on two passes is abreast; on any other line
/// from its first point. Nothing below knows straight from curved.</para>
/// <para><b>What a stretch is</b>, as the present method has it (<c>PassEnds</c>). Walking the
/// pass every quarter metre:
/// <list type="bullet">
/// <item>it can be <i>driven</i> where the tractor is inside the fence, beside a hard fence the
/// whole implement is too, the tractor is the U-turn distance from every obstacle and the
/// implement is off them (the implement where <see cref="RigFit"/> puts it behind a tractor
/// driving the pass: a trailed tool is carried along it, so in a bend it is where the bend has put it);</item>
/// <item>it is <i>inside the turn line</i> where the tractor is the U-turn distance inside the
/// fence. Only there can a turn begin or land.</item>
/// </list>
/// A stretch runs from the first place inside the turn line to the last, over ground that can be
/// driven all the way: where the pass comes nearer the fence than the U-turn distance and goes
/// back in, it is driven through, not turned at. A run inside the turn line shorter than the
/// landing room at the outer end of a stretch is left off it (a wiggle of the fence, field job
/// J14): the stretch ends before it.</para>
/// <para><b>A tool to one side.</b> The tractor steers beside the pass, on one side going with
/// the track and on the other coming back. A stretch is ground that can be worked either way: the
/// tractor's place on both sides is asked, and the implement's behind it each way.</para>
/// <para><b>Thread.</b> A table does not change once built: any thread may read it, and two at
/// once. <see cref="Build"/> uses the thread pool and is called off the GPS cycle. No answer
/// allocates but <see cref="Locate"/>'s one <see cref="Place"/>.</para>
/// </summary>
public sealed class PassTable
{
    /// <summary>How far apart a pass is looked at, metres.</summary>
    public const double Step = 0.25;

    /// <summary>A pass is driven where the tractor is this far inside the fence. Not on it: a pass
    /// that cuts a corner of the fence by centimetres between two looks is then still seen.</summary>
    public const double InsideFence = 0.5;

    /// <summary>A pass that runs along the turn line is on it, and so inside it, where it reads this far outside,
    /// metres: half of what a turn's own readings are given (<see cref="TurnSearch.Give"/>), so a turn may begin and
    /// land there. Along the line: within this of it <see cref="AlongFor"/> on as well, or before. A pass that
    /// crosses the line ends where it crosses, as it did. A track made of an edge of the field with a tool twice the
    /// U-turn distance wide has its first pass along the turn line itself, read a centimetre or two either side of
    /// it: counted out, 0.8 m of 300 m was a stretch and the pass along the edge was never turned onto (a bug report
    /// of 15 Dec 2026).</summary>
    public const double OnTurnLine = TurnSearch.Give / 2;

    /// <summary>How far on a pass is still by the turn line for it to run along it, metres (a pass that crosses at
    /// 3 degrees or more is further from it by then).</summary>
    public const double AlongFor = 1.0;

    private const double RunOn = 10.0;        // an AB line is carried this far past the fence

    private readonly int _first;
    private readonly Line?[] _lines;
    private readonly Stretch[][] _stretches;
    private static readonly Stretch[] None = Array.Empty<Stretch>();

    public PlannerInputs Inputs { get; }
    public AllowedArea Area { get; }

    /// <summary>The lowest and highest pass with a stretch; null when no pass has one.</summary>
    public (int Lowest, int Highest)? PassRange { get; }

    private PassTable(PlannerInputs inputs, AllowedArea area, int first, Line?[] lines, Stretch[][] stretches)
    {
        Inputs = inputs; Area = area; _first = first; _lines = lines; _stretches = stretches;
        int lo = Array.FindIndex(stretches, s => s.Length > 0), hi = Array.FindLastIndex(stretches, s => s.Length > 0);
        PassRange = lo < 0 ? null : (first + lo, first + hi);
    }

    /// <summary>The table of a track in a field, for a rig and the operator's settings.</summary>
    public static PassTable Build(PlannerInputs inputs, AllowedArea area)
    {
        var maker = new LineMaker(inputs);
        // The passes beside which a point of the fence lies. Each on its own: the result does not
        // depend on how they are shared out between threads.
        var (first, last) = maker.Passes();
        var middle = new (Line? Line, Stretch[] Stretches, bool InField)[Math.Max(0, last - first + 1)];
        Parallel.For(0, middle.Length, PlannerThreads.Options, i => middle[i] = One(maker, inputs, area, first + i));

        // Then outwards either way while passes still have ground in the field: a field is one piece,
        // so they come without a gap, but a track can lie where no point of the fence is beside its
        // furthest passes (a ring in the middle of the field has all the fence on its outside). Five
        // passes running with no ground in the field end it.
        var below = Outwards(maker, inputs, area, first - 1, -1);
        var above = Outwards(maker, inputs, area, last + 1, +1);
        below.Reverse();
        var all = below.Concat(middle).Concat(above).ToArray();
        return new PassTable(inputs, area, first - below.Count, all.Select(p => p.Line).ToArray(), all.Select(p => p.Stretches).ToArray());
    }

    private const int NoGroundEnds = 5, MostPasses = 4000;

    private static List<(Line? Line, Stretch[] Stretches, bool InField)> Outwards(LineMaker maker, PlannerInputs inputs, AllowedArea area, int from, int step)
    {
        var found = new List<(Line? Line, Stretch[] Stretches, bool InField)>();
        for (int pass = from, none = 0; none < NoGroundEnds && found.Count < MostPasses; pass += step)
        {
            var one = One(maker, inputs, area, pass);
            found.Add(one);
            none = one.InField ? 0 : none + 1;
        }
        found.RemoveRange(found.Count - Math.Min(NoGroundEnds, found.Count), Math.Min(NoGroundEnds, found.Count));
        return found;
    }

    private static (Line? Line, Stretch[] Stretches, bool InField) One(LineMaker maker, PlannerInputs inputs, AllowedArea area, int pass)
    {
        var line = maker.Make(pass);
        if (line == null) return (null, None, false);
        var stretches = Cut(inputs, area, pass, line, out bool inField);
        return (line, stretches, inField);
    }

    /// <summary>The stretches of a pass, the way the track runs; empty when it has none. With a tool to one
    /// side some may be for one way only (<see cref="Stretch.Allows"/>).</summary>
    public IReadOnlyList<Stretch> Stretches(int pass) =>
        pass < _first || pass >= _first + _stretches.Length ? None : _stretches[pass - _first];

    /// <summary>Whether the track has a line for this pass at all (an inner pass of a tight curve has none).</summary>
    public bool HasLine(int pass) => LineOf(pass) != null;

    /// <summary>The point <paramref name="s"/> metres along a pass, on the line the tractor steers
    /// driving it <paramref name="way"/>, heading that way (radians, clockwise from north).</summary>
    public Vec3 PointOn(int pass, double s, Along way)
    {
        var line = LineOf(pass) ?? throw new ArgumentException($"The track has no pass {pass}.", nameof(pass));
        var (e, n, h) = line.At(s);
        double shift = Inputs.SteerOffset(pass, way) - Inputs.PassOffset(pass);
        double heading = way == Along.WithTrack ? h : h + Math.PI;
        if (heading >= 2 * Math.PI) heading -= 2 * Math.PI;
        return new Vec3(e + PlannerMath.Cos(h) * shift, n - PlannerMath.Sin(h) * shift, heading);
    }

    /// <summary>Where a point is on a pass driven <paramref name="way"/>, and where the pass ends
    /// ahead of it. The point is taken to the nearest place on the pass.</summary>
    public Place Locate(Vec2 position, int pass, Along way)
    {
        var line = LineOf(pass);
        var all = line == null ? None : _stretches[pass - _first];
        if (Array.Exists(all, st => !st.Allows(way))) all = Array.FindAll(all, st => st.Allows(way));
        if (line == null || all.Length == 0)
            return new Place(PlaceKind.NoStretch, null, line?.Project(position.Easting, position.Northing) ?? 0, 0, 0, null);
        double s = line.Project(position.Easting, position.Northing);
        bool with = way == Along.WithTrack;
        if (all[0].Low.Cause == EndCause.NoEnd)
            return new Place(PlaceKind.OnStretch, all[0].Id, s, double.PositiveInfinity, 0, EndCause.NoEnd);

        // A closed pass comes round again: each stretch is also a lap behind and a lap ahead.
        double lap = line.Closed ? line.Length : 0;
        Stretch? ahead = null; double toAhead = double.MaxValue, aheadLap = 0;
        for (int turn = line.Closed ? -1 : 0; turn <= (line.Closed ? 1 : 0); turn++)
            foreach (var st in all)
            {
                double from = st.From + turn * lap, to = st.To + turn * lap;
                if (s >= from && s <= to)
                    return new Place(PlaceKind.OnStretch, st.Id, s, with ? to - s : s - from, 0, st.EndAhead(way).Cause);
                double gap = with ? from - s : s - to;
                if (gap > 0 && gap < toAhead) { toAhead = gap; ahead = st; aheadLap = turn * lap; }
            }
        if (ahead == null) return new Place(PlaceKind.PastLastStretch, null, s, 0, 0, null);
        double toEnd = with ? ahead.To + aheadLap - s : s - (ahead.From + aheadLap);
        return new Place(PlaceKind.BeforeStretch, ahead.Id, s, toEnd, toAhead, ahead.EndAhead(way).Cause);
    }

    private Line? LineOf(int pass) => pass < _first || pass >= _first + _lines.Length ? null : _lines[pass - _first];

    // ── Cutting a pass ──────────────────────────────────────────────────────────────────────────

    private enum Block : byte { None, Fence, Obstacle }

    // The two ways' stretches are one when they share this much of the longer.
    private const double SameStretch = 0.8;

    /// <summary>
    /// The stretches of one pass. With the tool behind the tractor a stretch is the same both ways.
    /// With a tool to one side the tractor is on one side of the pass going and the other coming
    /// back, so each way is cut on its own; where the two agree it is one stretch, and where they do
    /// not (a tip of fence or an obstacle on one side that cuts the pass for one way) each way has its own.
    /// </summary>
    private static Stretch[] Cut(PlannerInputs inputs, AllowedArea area, int pass, Line line, out bool inField)
    {
        if (inputs.Rig.Tool.Offset == 0) return Cut(inputs, area, pass, line, null, out inField);
        var with = Cut(inputs, area, pass, line, Along.WithTrack, out bool inWith);
        var against = Cut(inputs, area, pass, line, Along.AgainstTrack, out bool inAgainst);
        inField = inWith || inAgainst;
        // Where the two ways have all but the same stretch (the turn line is crossed a little sooner one way
        // than the other) it is one stretch, as far as both go. Where they do not, each way has its own.
        var all = new List<Stretch>(with.Length + against.Length);
        var used = new bool[against.Length];
        foreach (var w in with)
        {
            int same = -1;
            for (int i = 0; i < against.Length && same < 0; i++)
                if (!used[i] && Math.Min(w.To, against[i].To) - Math.Max(w.From, against[i].From) >= SameStretch * Math.Max(w.Length, against[i].Length)) same = i;
            if (same < 0) { all.Add(w); continue; }
            var a = against[same]; used[same] = true;
            all.Add(new Stretch(w.Id, Math.Max(w.From, a.From), Math.Min(w.To, a.To), w.From >= a.From ? w.Low : a.Low, w.To <= a.To ? w.High : a.High));
        }
        for (int i = 0; i < against.Length; i++) if (!used[i]) all.Add(against[i]);
        all.Sort(static (a, b) => a.From != b.From ? a.From.CompareTo(b.From) : a.To != b.To ? a.To.CompareTo(b.To) : Nullable.Compare(a.Only, b.Only));
        for (int i = 0; i < all.Count; i++) all[i] = all[i] with { Id = new StretchId(pass, i) };
        return all.ToArray();
    }

    /// <summary>The stretches of one pass driven one way, or (<paramref name="only"/> null) either.</summary>
    private static Stretch[] Cut(PlannerInputs inputs, AllowedArea area, int pass, Line line, Along? only, out bool inField)
    {
        inField = false;
        bool goes = only != Along.AgainstTrack, comes = only != Along.WithTrack;
        double step = Step, length = line.Length;
        int count = line.Closed ? (int)Math.Ceiling(length / step) : (int)Math.Floor(length / step) + 1;
        if (count < 2) return None;
        var block = new Block[count];
        var margin = new float[count];   // metres inside the turn line; negative outside it
        var near = new bool[count];      // the tractor may be there, and the implement has to be asked about

        double fromBoundary = inputs.Settings.DistanceFromBoundary;
        double side = inputs.Rig.Tool.Offset;
        bool hard = inputs.Field.FenceIsHard, obstacles = inputs.Field.Obstacles.Count > 0;
        var rig = new RigFit(inputs, area);
        double reach = rig.Reach + 1;
        // Driving a pass the implement is inside a hard fence and off every obstacle; how far, a turn's matter.
        double offFence = hard ? AllowedArea.ReadsTooFarBy : double.NegativeInfinity;
        double offObstacle = obstacles ? AllowedArea.ReadsTooFarBy : double.NegativeInfinity;
        bool anyBlocked = false;

        // The tractor going with the track and coming back: on the pass, or with a tool to one side beside it.
        (Vec3 With, Vec3 Against) Tractor(int i)
        {
            var (e, n, h) = line.At(line.S0 + i * step);
            double re = PlannerMath.Cos(h), rn = -PlannerMath.Sin(h);   // a metre to the right of the pass
            return (new Vec3(e - re * side, n - rn * side, h), new Vec3(e + re * side, n + rn * side, h + Math.PI));
        }

        for (int i = 0; i < count; i++)
        {
            var (with, against) = Tractor(i);
            double fence = Math.Min(goes ? area.ToFence(with.Easting, with.Northing) : double.MaxValue, comes ? area.ToFence(against.Easting, against.Northing) : double.MaxValue);
            double obstacle = Math.Min(goes ? area.ToObstacle(with.Easting, with.Northing) : double.MaxValue, comes ? area.ToObstacle(against.Easting, against.Northing) : double.MaxValue);
            margin[i] = (float)(fence - fromBoundary);
            inField |= fence > 0;
            var b = fence <= InsideFence ? Block.Fence : obstacle < fromBoundary ? Block.Obstacle : Block.None;

            // The implement is not asked about where the nearest fence or obstacle is further off than any of it reaches.
            near[i] = b == Block.None && ((hard && fence < reach) || (obstacles && obstacle < reach));
            block[i] = b;
            anyBlocked |= b != Block.None;
        }

        // The implement behind the tractor, driven each way it goes. A trailed tool is carried along the pass from look
        // to look: in a bend it cuts in. Drawn straight behind the tractor instead, a 3 m drill's rear corner was 0.8 m
        // further out in a 22.5 m bend than it is ever driven, and a pass 2 m from a hard fence was ended before the bend
        // (#1237); its inner side was a metre short of where the drill cuts in to. The carrying begins with the tool
        // straight behind, far enough back for that to be forgotten (round a closed pass: on the lap before).
        int settle = (int)Math.Ceiling(rig.SettlesIn / step);
        void Drive(Along way)
        {
            bool isWith = way == Along.WithTrack;
            int Look(int j) => isWith ? j : count - 1 - j;   // the j-th look the way it is driven
            Vec3 Pose(int j)
            {
                var (with, against) = Tractor(Look((j % count + count) % count));
                return isWith ? with : against;
            }
            var tool = default(RigState);
            int carriedTo = int.MinValue;
            for (int j = 0; j < count; j++)
            {
                int i = Look(j);
                if (!near[i] || block[i] == Block.Fence) continue;
                int from = line.Closed ? j - settle : Math.Max(0, j - settle);
                if (carriedTo < from) { carriedTo = from; tool = rig.Start(Pose(from)); }
                while (carriedTo < j) tool = rig.Step(tool, Pose(++carriedTo));
                var pose = Pose(j);
                if (hard && !rig.ImplementKeeps(pose, tool, offFence, double.NegativeInfinity)) block[i] = Block.Fence;
                else if (obstacles && !rig.ImplementKeeps(pose, tool, double.NegativeInfinity, offObstacle)) block[i] = Block.Obstacle;
                anyBlocked |= block[i] != Block.None;
            }
        }
        if (goes) Drive(Along.WithTrack);
        if (comes) Drive(Along.AgainstTrack);

        // A pass along the turn line is on it (OnTurnLine): where it reads just outside, and is by the line a metre on
        // or before as well, it is inside.
        int along = (int)Math.Round(AlongFor / step);
        bool[]? onLine = null;
        for (int i = 0; i < count; i++)
        {
            if (margin[i] >= 0 || margin[i] < -OnTurnLine) continue;
            if ((i >= along && Math.Abs(margin[i - along]) <= OnTurnLine) || (i + along < count && Math.Abs(margin[i + along]) <= OnTurnLine))
                (onLine ??= new bool[count])[i] = true;
        }
        if (onLine != null) for (int i = 0; i < count; i++) if (onLine[i]) margin[i] = 0;

        // A ring that can be driven all the way round has no end. One that cannot is cut where it
        // cannot, and walked from there: no stretch then lies over the place the ring is counted from.
        int start = 0;
        if (line.Closed)
        {
            if (!anyBlocked)
            {
                var none = new StretchEnd(EndCause.NoEnd, false);
                return new[] { new Stretch(new StretchId(pass, 0), line.S0, line.S0 + length, none, none, only) };
            }
            start = Array.FindIndex(block, b => b != Block.None);
        }

        var found = new List<Stretch>();
        var runs = new List<(double From, double To)>();
        double landing = inputs.Settings.LandingRoom;
        int at = 0;
        while (at < count)
        {
            // The next piece that can be driven: samples first..last (counted from start, round a ring).
            while (at < count && block[(start + at) % count] != Block.None) at++;
            if (at >= count) break;
            int first = at;
            while (at < count && block[(start + at) % count] == Block.None) at++;
            int last = at - 1;
            double S(int j) => line.S0 + (start + j) * step;
            float M(int j) => margin[(start + j) % count];

            // Its runs inside the turn line, each end where the turn line is crossed, read between two looks.
            runs.Clear();
            double runFrom = double.NaN;
            for (int j = first; j <= last; j++)
            {
                bool inside = M(j) >= 0;
                if (inside && double.IsNaN(runFrom))
                    runFrom = j == first ? S(j) : S(j - 1) + step * (0 - M(j - 1)) / (M(j) - M(j - 1));
                bool ends = !double.IsNaN(runFrom) && (!inside || j == last);
                if (!ends) continue;
                double runTo = inside ? S(j) : S(j - 1) + step * (0 - M(j - 1)) / (M(j) - M(j - 1));
                if (runTo - runFrom > 0.05) runs.Add((runFrom, runTo));
                runFrom = double.NaN;
            }
            if (runs.Count == 0) continue;

            // What ends the piece at each side: the line itself, or what cannot be driven there.
            EndCause Beyond(int j) => !line.Closed && (j < 0 || j >= count) ? EndCause.LineEnd
                : block[(start + j + count) % count] == Block.Obstacle ? EndCause.Obstacle : EndCause.Fence;
            bool lowAtPieceEnd = runs[0].From <= S(first) + 1e-9, highAtPieceEnd = runs[^1].To >= S(last) - 1e-9;

            // A short run at the outer end is left off: the stretch ends at the turn line before it.
            while (runs.Count > 1 && runs[0].To - runs[0].From < landing) { runs.RemoveAt(0); lowAtPieceEnd = false; }
            while (runs.Count > 1 && runs[^1].To - runs[^1].From < landing) { runs.RemoveAt(runs.Count - 1); highAtPieceEnd = false; }

            found.Add(new Stretch(new StretchId(pass, found.Count), runs[0].From, runs[^1].To,
                End(lowAtPieceEnd ? Beyond(first - 1) : EndCause.Fence, runs[0].To - runs[0].From, landing),
                End(highAtPieceEnd ? Beyond(last + 1) : EndCause.Fence, runs[^1].To - runs[^1].From, landing), only));
        }
        return found.ToArray();
    }

    private static StretchEnd End(EndCause cause, double room, double landing) => room >= landing
        ? new StretchEnd(cause, true)
        : new StretchEnd(cause, false, new TurnRefusal(RefusalReason.NoRoomToLand, room, landing));

    // ── The lines ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A pass: a row of points, and distances along it.</summary>
    private sealed class Line
    {
        private readonly Vec2[] _p;
        private readonly double[] _cum;
        public readonly double S0;
        public readonly bool Closed;
        public double Length => _cum[^1];

        public Line(List<Vec2> points, double s0, bool closed)
        {
            _p = points.ToArray(); S0 = s0; Closed = closed;
            _cum = new double[_p.Length];
            for (int i = 1; i < _p.Length; i++)
                _cum[i] = _cum[i - 1] + Math.Sqrt(Sq(_p[i].Easting - _p[i - 1].Easting) + Sq(_p[i].Northing - _p[i - 1].Northing));
        }

        private static double Sq(double v) => v * v;

        /// <summary>The place s along, and the way the line runs there. Past an end of an open line: the end.</summary>
        public (double E, double N, double H) At(double s)
        {
            double d = s - S0;
            if (Closed) { d %= Length; if (d < 0) d += Length; }
            else d = Math.Clamp(d, 0, Length);
            int i = Array.BinarySearch(_cum, d);
            if (i < 0) i = ~i - 1;
            i = Math.Clamp(i, 0, _p.Length - 2);
            // Over points that lie on each other, on to the next piece with a length.
            while (i < _p.Length - 2 && _cum[i + 1] - _cum[i] < 1e-9) i++;
            double span = _cum[i + 1] - _cum[i], t = span < 1e-9 ? 0 : (d - _cum[i]) / span;
            double de = _p[i + 1].Easting - _p[i].Easting, dn = _p[i + 1].Northing - _p[i].Northing;
            return (_p[i].Easting + t * de, _p[i].Northing + t * dn, PlannerMath.Atan2(de, dn));
        }

        /// <summary>How far along the line the place nearest a point is.</summary>
        public double Project(double e, double n)
        {
            double best = double.MaxValue, s = S0;
            for (int i = 0; i + 1 < _p.Length; i++)
            {
                double de = _p[i + 1].Easting - _p[i].Easting, dn = _p[i + 1].Northing - _p[i].Northing, len2 = de * de + dn * dn;
                if (len2 < 1e-18) continue;
                double t = Math.Clamp(((e - _p[i].Easting) * de + (n - _p[i].Northing) * dn) / len2, 0, 1);
                double xe = _p[i].Easting + t * de - e, xn = _p[i].Northing + t * dn - n, d = xe * xe + xn * xn;
                if (d < best) { best = d; s = S0 + _cum[i] + t * (_cum[i + 1] - _cum[i]); }
            }
            return s;
        }
    }

    /// <summary>Makes the line of each pass as the app makes it, and says which passes can be in the field.</summary>
    private sealed class LineMaker
    {
        private readonly PlannerInputs _in;
        private readonly List<Vec3>? _curve;            // a curve's points, with their headings
        private readonly (Vec3 Centre, double Radius)? _pivot;
        private readonly double _ae, _an, _fe, _fn;     // an AB line: A, and a metre along it
        private readonly double _sLow, _sHigh;          // an AB line: the fence's extent along it, from A

        public LineMaker(PlannerInputs inputs)
        {
            _in = inputs;
            var pts = inputs.Track.Points;
            if (pts.Count < 2) throw new ArgumentException("A track has two points or more.", nameof(inputs));
            if (inputs.Track.IsPivot)
                _pivot = new Models.Track.Track { Points = pts.ToList(), IsClosed = inputs.Track.IsClosed }.PivotCircle();
            else if (pts.Count > 2)
                // The app offsets a curve by its points' headings; the planner's track carries none.
                _curve = CurveProcessing.CalculateHeadings(pts.ToList());
            else
            {
                double h = PlannerMath.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
                _ae = pts[0].Easting; _an = pts[0].Northing; _fe = PlannerMath.Sin(h); _fn = PlannerMath.Cos(h);
                _sLow = double.MaxValue; _sHigh = double.MinValue;
                foreach (var p in inputs.Field.Fence)
                {
                    double s = (p.Easting - _ae) * _fe + (p.Northing - _an) * _fn;
                    _sLow = Math.Min(_sLow, s); _sHigh = Math.Max(_sHigh, s);
                }
            }
        }

        /// <summary>The passes a point of the fence lies beside: from how far to either side of the
        /// track the fence's points reach.</summary>
        public (int First, int Last) Passes()
        {
            double low = double.MaxValue, high = double.MinValue;
            foreach (var p in _in.Field.Fence)
            {
                double c = Across(p.Easting, p.Northing);
                low = Math.Min(low, c); high = Math.Max(high, c);
            }
            // A pivot's circles past its centre are the ones on this side again.
            if (_pivot is { } pivot) high = Math.Min(high, pivot.Radius);
            double spacing = _in.Rig.PassSpacing, zero = _in.PassOffset(0);
            if (!(spacing > 0) || low > high) return (0, -1);
            return ((int)Math.Floor((low - zero) / spacing), (int)Math.Ceiling((high - zero) / spacing));
        }

        /// <summary>How far to the right of the track a point lies.</summary>
        private double Across(double e, double n)
        {
            if (_pivot is { } pivot)
                return pivot.Radius - Math.Sqrt((e - pivot.Centre.Easting) * (e - pivot.Centre.Easting) + (n - pivot.Centre.Northing) * (n - pivot.Centre.Northing));
            if (_curve == null) return (e - _ae) * _fn - (n - _an) * _fe;
            // A curve: from its nearest piece, an open curve's end pieces carried on without end.
            double best = double.MaxValue, across = 0;
            int pieces = _curve.Count - 1;
            for (int i = 0; i < pieces; i++)
            {
                double de = _curve[i + 1].Easting - _curve[i].Easting, dn = _curve[i + 1].Northing - _curve[i].Northing, len2 = de * de + dn * dn;
                if (len2 < 1e-18) continue;
                double t = ((e - _curve[i].Easting) * de + (n - _curve[i].Northing) * dn) / len2;
                bool open = !_in.Track.IsClosed;
                t = Math.Clamp(t, open && i == 0 ? double.NegativeInfinity : 0, open && i == pieces - 1 ? double.PositiveInfinity : 1);
                double xe = e - (_curve[i].Easting + t * de), xn = n - (_curve[i].Northing + t * dn), d = xe * xe + xn * xn;
                if (d < best) { best = d; across = (xe * dn - xn * de >= 0 ? 1 : -1) * Math.Sqrt(d); }
            }
            return across;
        }

        public Line? Make(int pass)
        {
            double off = _in.PassOffset(pass);
            if (_pivot is { } pivot)
            {
                if (off >= pivot.Radius) return null;
                return Ring(CurveProcessing.PivotPass(pivot.Centre, pivot.Radius, off));
            }
            if (_curve == null)
            {
                double be = _ae + _fn * off, bn = _an - _fe * off, lo = _sLow - RunOn, hi = _sHigh + RunOn;
                return new Line(new List<Vec2> { new(be + _fe * lo, bn + _fn * lo), new(be + _fe * hi, bn + _fn * hi) }, lo, false);
            }
            bool closed = _in.Track.IsClosed;
            var made = Math.Abs(off) < 0.01
                ? CurveProcessing.ReferencePass(_curve, closed)
                : CurveProcessing.CurvePass(_curve, off, closed, _in.Settings.Radius);
            if (made.Points.Count < 2) return null;
            if (closed) return Ring(made.Points);
            var points = CurveProcessing.ExtendPass(made);
            return points.Count < 2 ? null : new Line(points.Select(p => new Vec2(p.Easting, p.Northing)).ToList(), 0, false);
        }

        private static Line? Ring(List<Vec3> points)
        {
            if (points.Count < 3) return null;
            var ring = points.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
            var a = ring[0]; var z = ring[^1];
            if (Math.Abs(a.Easting - z.Easting) > 1e-6 || Math.Abs(a.Northing - z.Northing) > 1e-6) ring.Add(a);
            return new Line(ring, 0, true);
        }
    }
}
