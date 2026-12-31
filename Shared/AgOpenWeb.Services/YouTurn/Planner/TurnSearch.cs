// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// A turn found by search (Plans/UTURN_PLANNER_BUILD_PLAN.md, step 1.5): from one stretch of pass
/// onto another, with no turn shapes and no rule for any kind of field, only what is true of every
/// turn and a cost.
/// <para><b>What is true.</b> The tractor drives forward and bends no tighter than the U-turn
/// radius; at every pose the rig fits (<see cref="RigFit.FitsInTurn"/>: the tractor the U-turn
/// distance from fence and obstacles, the implement too from every obstacle and from a hard fence,
/// a trailed tool where this very path has swung it, and between two poses where a wide implement's end moves
/// further than the tractor); the turn leaves the stretch driven ahead of
/// the tractor, and joins the other stretch along it with the landing room ahead; it is no longer
/// than the operator's Max Turn Length; and it is a turn a driver makes: it does not come round over the pass
/// it left or the pass it lands on beside where it left or landed, nor over itself, and it swings out no further
/// than the plain turn does and <see cref="SearchOptions.MostSwingOut"/> more (where it is that tight the
/// operator skips passes).</para>
/// <para><b>The cost.</b> The turn's length, a metre in the body of the field counted
/// <see cref="SearchOptions.BodyCost"/> times (a turn is made at the edge when it can be, across
/// the crop when nothing else will do), the pass left unworked at either end counted once, and turning
/// beyond what the plain turn between the two passes turns at <see cref="SearchOptions.ExcessTurnCost"/> metres
/// a radian (a turn is one a driver would make: the half circle or the loop, begun earlier where the end of the
/// pass has no room for it, before a way round that works more of the pass and turns the tractor further).</para>
/// <para><b>The search</b> is Hybrid A* (Dolgov, Thrun, Montemerlo and Diebel, 2008): poses are
/// moved on by a short straight or the tightest bend either way, one kept per cell of ground and
/// heading, and from each pose the direct curve onto the other stretch is tried
/// (<see cref="DubinsCurve"/>), so the ordinary turn is found at the first pose and the search
/// only works where the field makes it. Five things it does not search for: a landing in ground
/// the tractor cannot get to; a landing nothing can arrive at; a landing further off than the
/// longest turn; what is longer than the longest turn; and, far from the landing, any way but
/// towards it.</para>
/// <para><b>The same question has the same answer</b> on every machine and under any load: the
/// budget is counted in poses, never in time, and nothing here is random or shared.</para>
/// <para><b>Thread.</b> Nothing changes once made: any thread may ask, and two at once. A
/// question may take seconds and is asked off the GPS cycle, with a cancellation.</para>
/// </summary>
public sealed class TurnSearch
{
    /// <summary>How much short of the U-turn distance a pose of a turn may read. The distances
    /// are read from a grid (<see cref="AllowedArea.ReadsShortBy"/>), and a turn begins and lands
    /// on the turn line itself.</summary>
    public const double Give = 0.1;

    /// <summary>A turn's poses are this far apart, metres.</summary>
    public const double PointSpacing = 0.5;

    /// <summary>A turn begins no more than this far before the end of its pass, metres.</summary>
    public const double StartBack = 80;

    // Where on the stretch a turn may land: this far in from the end it is entered at.
    private static readonly double[] LandBack = { 0, 2, 4, 6, 8, 10, 12, 16, 20, 25, 30, 40, 50, 60 };
    // One pose is kept per cell of this size and this many headings.
    private const double CellXy = 0.75;
    private const int Bins = 72;
    // The direct curve is tried from every pose on the pass and every fourth off it, to the nearest landings.
    private const int ShootEvery = 4, NearLandings = 5, CurvesTried = 8, SpareCurvesTried = 16, SpareEvery = 16;
    private const double MostTurning = 2.5 * Math.PI;
    // How many times over a turn found is straightened: the second time joins what the first left in two.
    private const int StraightenRounds = 3;
    // A path is on a pass, driving along it, this near its line and this near its heading (the judge's own measure).
    private const double OnPassLine = 0.3, AlongPassLine = 3 * Math.PI / 180;
    // The ground in rooms, and the way to the landing priced, on cells of this size.
    private const double Coarse = 2.0;
    // With no turn yet after this many poses: the way is priced; it is asked whether anything can arrive.
    private const int PriceWayAt = 100, AskArrivalAt = 300, ArrivalPoses = 400;

    private readonly PassTable _table;
    private readonly PlannerInputs _in;
    private readonly AllowedArea _area;
    private readonly RigFit _rig;
    private readonly bool _trailed;
    private readonly double _r, _fromBoundary, _band, _longest;

    // The rooms: the ground the tractor may be on, cut where it cannot pass. 0 is no ground.
    private readonly double _e0, _n0;
    private readonly int _cnx, _cny;
    private readonly int[] _room;

    public TurnSearch(PassTable table) : this(table, table.Inputs.Settings.MaxTurnLength) { }

    // With another longest turn than the setting: what a turn refused for its length would need (NoLimit).
    private TurnSearch(PassTable table, double longest)
    {
        _longest = longest;
        _table = table;
        _in = table.Inputs;
        _area = table.Area;
        _rig = new RigFit(_in, _area);
        _trailed = _in.Rig.Tool.Mount is Models.Tool.ToolMount.Trailing or Models.Tool.ToolMount.TBT;
        _r = _in.Settings.Radius;
        _fromBoundary = _in.Settings.DistanceFromBoundary;
        // The edge of the field, where a turn is made: as deep as a turn of this rig reaches.
        _band = _fromBoundary + 2 * _r + _in.Rig.PassSpacing / 2;

        double e1 = double.MinValue, n1 = double.MinValue;
        _e0 = _n0 = double.MaxValue;
        foreach (var p in _in.Field.Fence)
        {
            _e0 = Math.Min(_e0, p.Easting); e1 = Math.Max(e1, p.Easting);
            _n0 = Math.Min(_n0, p.Northing); n1 = Math.Max(n1, p.Northing);
        }
        _e0 -= Coarse; _n0 -= Coarse;
        _cnx = (int)Math.Ceiling((e1 + Coarse - _e0) / Coarse) + 1;
        _cny = (int)Math.Ceiling((n1 + Coarse - _n0) / Coarse) + 1;
        _room = Rooms();
    }

    /// <summary>
    /// The ground sorted into rooms, once: cells joined to their eight neighbours. A landing in
    /// another room than the tractor's cannot be reached (the far side of a neck too narrow to
    /// drive, or of an obstacle against the fence) and is not searched for. On the safe side: a
    /// cell is ground when any place in it could be (the distance at its middle, and its half
    /// diagonal).
    /// </summary>
    private int[] Rooms()
    {
        var label = new int[_cnx * _cny];   // 0 no ground, -1 ground in no room yet, else the room
        double need = _fromBoundary - Give - Coarse * 0.71;
        for (int iy = 0; iy < _cny; iy++)
            for (int ix = 0; ix < _cnx; ix++)
                if (_area.Clearance(_e0 + (ix + 0.5) * Coarse, _n0 + (iy + 0.5) * Coarse) >= need) label[iy * _cnx + ix] = -1;
        int rooms = 0;
        var stack = new Stack<int>();
        for (int i = 0; i < label.Length; i++)
        {
            if (label[i] != -1) continue;
            label[i] = ++rooms; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), cx = c % _cnx, cy = c / _cnx;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = cx + dx, qy = cy + dy;
                        if (qx < 0 || qy < 0 || qx >= _cnx || qy >= _cny || label[qy * _cnx + qx] != -1) continue;
                        label[qy * _cnx + qx] = rooms; stack.Push(qy * _cnx + qx);
                    }
            }
        }
        return label;
    }

    private int CoarseCell(double x, double y)
    {
        int ix = (int)Math.Floor((x - _e0) / Coarse), iy = (int)Math.Floor((y - _n0) / Coarse);
        return ix < 0 || iy < 0 || ix >= _cnx || iy >= _cny ? -1 : iy * _cnx + ix;
    }

    /// <summary>The plain turn between two passes <paramref name="apart"/> metres apart, with no
    /// field in the way: a half circle and the straight between, or, nearer than twice the radius,
    /// the loop of three arcs.</summary>
    public static double PlainTurnLength(double radius, double apart)
    {
        apart = Math.Abs(apart);
        if (apart >= 2 * radius) return Math.PI * radius + (apart - 2 * radius);
        return radius * PlainTurnTurning(radius, apart);
    }

    /// <summary>How far the plain turn between two passes <paramref name="apart"/> metres apart turns the tractor,
    /// radians, either way counted alike: half a turn, or, nearer than twice the radius, what the loop of three
    /// arcs turns (the swing out, the loop and the swing back).</summary>
    public static double PlainTurnTurning(double radius, double apart)
    {
        apart = Math.Abs(apart);
        return apart >= 2 * radius ? Math.PI : Math.PI + 4 * PlannerMath.Acos((2 * radius + apart) / (4 * radius));
    }

    /// <summary>
    /// The turn from the end of stretch <paramref name="from"/>, driven <paramref name="way"/>, onto stretch
    /// <paramref name="to"/>, to be driven <paramref name="landWay"/>; or why there is none. The stretch is worked
    /// as far as the turn allows: the turn begins near its end, and lands near the end the other is entered at.
    /// The path begins where it leaves the pass driven.
    /// <para>The places the turn may leave the pass are counted back from the stretch's end: the end, a step
    /// before it, two steps, as far back as <see cref="StartBack"/>, the stretch's beginning or
    /// <paramref name="notBefore"/> (metres along the pass; null for none), and that furthest place itself. So
    /// the same end has the same places whoever asks and from where.</para>
    /// </summary>
    public TurnAnswer Find(Stretch from, Along way, double? notBefore, Stretch to, Along landWay, int? maxPoses = null, CancellationToken cancel = default, bool knownLinesOnly = false)
    {
        double end = from.Exit(way);
        double back = way == Along.WithTrack ? Math.Max(end - StartBack, from.From) : Math.Min(end + StartBack, from.To);
        if (notBefore is { } nb) back = way == Along.WithTrack ? Math.Max(back, nb) : Math.Min(back, nb);
        // Asked no earlier than a place: the end's places after it, then that place itself (past the end: too
        // late, the search says so). Else the end's places only.
        int dir = (int)way;
        double step = _in.Search.StepLength;
        double start = notBefore != null ? back : end - dir * Math.Floor((end - back) * dir / step + 1e-9) * step;
        var asked = new Question(from.Id.Pass, way, start, end, to, landWay, null, from);
        if (notBefore == null && IsRound(from, way, to, landWay)) return Round(asked, from, to, maxPoses, cancel, knownLinesOnly);
        if (AlongTheEdge(asked) is not { } along) return Answer(asked, maxPoses, cancel);
        // The long way round (into a bay the search's turn crosses the mouth of): the search's turn is the turn where
        // the one along the edge is more than EdgeTurnAtMost times as long. Only asked where it is that much longer
        // than the plain turn, which no turn between the two passes is much shorter than.
        if (along.Length <= EdgeTurnAtMost * along.PlainLength) return along;
        var across = Answer(asked, maxPoses, cancel);
        if (across.Report.Stop == SearchStop.Cancelled) return across;
        return across.Path != null && along.Length > EdgeTurnAtMost * across.Length ? across : along with { Report = along.Report with { Poses = across.Report.Poses } };
    }

    // ── A wide turn: along the edge of the field ────────────────────────────────────────────────
    // Onto a pass more than twice the radius away the turn is AgOpenGPS's wide turn (Plans/UTURN_WIDE_TURN_PLAN.md):
    // a bend out of the pass, along the turn line with its corners rounded at the radius, and a bend into the other
    // pass. The operator sets how far from the fence that is (with it at half the tram width a sprayer's wheels stay
    // on the headland's tram line), and the search's shortest turn cut across where the line slants or bends. It is
    // no shape of its own: the line is given to the search as a line kept (as a way round an obstacle follows the
    // one beside it), and all the rules of a turn are asked of the whole. Where it breaks one (an obstacle, a bend
    // tighter than the radius, longer than the longest turn) the search's turn is the turn, as before.
    // Beside a hard fence the tractor cannot be on the turn line: the implement keeps the U-turn distance too. The
    // line is then the nearest the rig can drive: further in by the implement's reach to the side, and, where the
    // implement's end swings out in a corner, the first of a few lines further in that it fits on.

    /// <summary>A bend onto the edge line or off it has no more straight in it than this, metres: it is the bend
    /// alone, as near as the places it is tried between (half a metre apart) allow.</summary>
    public const double EdgeJoinStraight = 1.0;

    /// <summary>A turn along the edge is taken while it is no more than this many times as long as the search's
    /// own turn.</summary>
    public const double EdgeTurnAtMost = 1.5;

    // And turns no further than the two headings differ and this, radians.
    private const double EdgeJoinTurning = 0.15;
    // The line is this much further in than the U-turn distance: a pose on the distance itself reads short of it.
    private const double EdgeLineIn = 0.15;
    // Beside a hard fence: the lines tried, this much further in than the implement's reach to the side.
    private static readonly double[] HardEdgeIn = { EdgeLineIn, 1, 2, 4 };

    private EdgeLine[]? _edges;

    /// <summary>The line a wide turn of this planner runs along (the first tried, beside a hard fence).</summary>
    internal EdgeLine EdgeLine => Edges()[0];

    /// <summary>The lines a wide turn of this planner may run along, in the order tried (one, but beside a hard fence).</summary>
    internal IReadOnlyList<EdgeLine> EdgeLines => Edges();

    private EdgeLine[] Edges()
    {
        if (Volatile.Read(ref _edges) is { } made) return made;
        var tool = _in.Rig.Tool;
        double reach = tool.Width / 2 + Math.Abs(tool.Offset);
        var lines = _in.Field.FenceIsHard
            ? HardEdgeIn.Select(more => new EdgeLine(_in.Field.Fence, _fromBoundary + reach + more, _r)).ToArray()
            : new[] { new EdgeLine(_in.Field.Fence, _fromBoundary + EdgeLineIn, _r) };
        return Interlocked.CompareExchange(ref _edges, lines, null) ?? lines;
    }

    /// <summary>The wide turn the question has, along the edge of the field; null when it is not a wide turn or
    /// has none (the search's turn is then the turn).</summary>
    private TurnAnswer? AlongTheEdge(in Question asked)
    {
        if (!_in.Search.AlongTheEdge || asked.Way == asked.LandWay) return null;
        int k = asked.Pass, k2 = asked.To.Id.Pass;
        if (Math.Abs(_in.SteerOffset(k2, asked.LandWay) - _in.SteerOffset(k, asked.Way)) <= 2 * _r) return null;
        int dir = (int)asked.Way, landDir = (int)asked.LandWay;
        var leaving = new List<Vec2>();
        for (double s = asked.EndAt; (s - asked.StartAt) * dir >= -1e-9; s -= dir * PointSpacing)
        {
            var p = _table.PointOn(k, s, asked.Way);
            leaving.Add(new Vec2(p.Easting, p.Northing));
        }
        var landing = new List<Vec2>();
        double enter = asked.To.Entry(asked.LandWay), exit = asked.To.Exit(asked.LandWay);
        for (double s = enter; (exit - s) * landDir >= -1e-9 && (s - enter) * landDir <= LandBack[^1]; s += landDir * PointSpacing)
        {
            var p = _table.PointOn(k2, s, asked.LandWay);
            landing.Add(new Vec2(p.Easting, p.Northing));
        }
        foreach (var edge in Edges())
        {
            if (edge.Between(leaving, landing, _longest) is not { Count: >= 4 } line) continue;
            var along = Run(asked with { Kept = line, Edge = true }, _longest, 0, CancellationToken.None).Answer;
            if (along.Path != null) return along;
        }
        return null;
    }

    // The question Find asks of an end with no place given.
    private Question EndQuestion(Stretch from, Along way, Stretch to, Along landWay)
    {
        double end = from.Exit(way);
        double back = way == Along.WithTrack ? Math.Max(end - StartBack, from.From) : Math.Min(end + StartBack, from.To);
        int dir = (int)way;
        double start = end - dir * Math.Floor((end - back) * dir / _in.Search.StepLength + 1e-9) * _in.Search.StepLength;
        return new Question(from.Id.Pass, way, start, end, to, landWay, null, from);
    }

    // A way round an obstacle: onto the next stretch of the same pass, driven on the same way.
    private bool IsRound(Stretch from, Along way, Stretch to, Along landWay) =>
        _in.Search.KeptLines && from.Id.Pass == to.Id.Pass && way == landWay && to.Id.Index == from.Id.Index + (int)way;

    /// <summary>Whether the end's own turn is the one every asker is given: false for a way round that was asked with
    /// <c>knownLinesOnly</c> before the way round it follows was known, and may yet be put on that line.</summary>
    public bool Settled(Stretch from, Along way, Stretch to, Along landWay, int? maxPoses = null) =>
        !IsRound(from, way, to, landWay) || _rounds.ContainsKey((from.Id, way, maxPoses ?? 0));

    // ── The ways round one obstacle, on one line ────────────────────────────────────────────────
    // First the obstacle's own outline ("A way round: along the obstacle's outline", below); what follows is for a
    // way round the outline gives nothing better for.
    // The passes an obstacle cuts are each taken round it, and each search finds its own line beside it: a few
    // metres apart, one cutting back sooner than the next (a bug report of 15 Dec 2026). A driver goes round by
    // the line already there. So the way round is asked of the pass beside this one whose gap at the obstacle is
    // wider, and this pass is given short curves onto that line and off it. The pass with the widest gap has no
    // such neighbour and its way round is the search's own; so is that of a pass whose own is the better by more
    // than KeptLineWorth (the other side of the obstacle), and the passes beyond it join that one. Each way of
    // driving has its line: one driven backwards did not fit. The same question has the same answer whatever was
    // asked before: which pass a pass follows is the field's.
    // The way round of the pass followed is asked in its turn, and that pass follows another: the first asked at an
    // obstacle waits for a search a pass (over the corpus one ask in a hundred for more than 2 s, the longest 35 s,
    // where it was one in a thousand and 4 s). A tractor waiting on its turn does not wait for that: asked with
    // knownLinesOnly, a way round follows a line only where that is already known, and is not kept as the end's
    // (Settled); the filling of the table finds the lines with nothing waiting on it.
    // The line of the widest gap is the cheaper of the search's own and the line the other way of driving found,
    // driven backwards (joined as any line kept, so a line that does not fit backwards is not taken). Each way's
    // search is its own and may miss what the other found: round the long tip of an obstacle the way driven against
    // the track kept 10 m off it, and the way back swung 70 m out, 354 m where the line back was 334 m (a bug report
    // of 24 Dec 2026: the first pass round it was good, the next did not use it). It is tried moved aside too
    // (BackLineAside): driven the other way the trailed tool swings round each bend from the other side, and a line
    // 12 m off an obstacle took it a metre too near a corner; the search's own ran a chord 35 m out, 393 m where the
    // line moved 2 m aside is 387 m, and the passes beside followed the chord.

    /// <summary>A way round on the line kept is taken while it costs no more than this many times the search's own.</summary>
    public const double KeptLineWorth = 1.1;

    /// <summary>And while it leaves no more than this much more of the pass unworked than the search's own, metres.</summary>
    public const double KeptLineGivesUp = 2.0;

    // A curve onto the kept line or off it turns no further than this, and joins it no further from the pass.
    private const double MostJoinTurning = Math.PI, FarthestJoin = 60;
    private const int JoinsTried = 12;
    // The ways along a line kept, cheapest first, that are checked whole before the line is given up.
    private const int PairsTried = 48;
    // The other way's line driven backwards is tried where it lies and moved aside by these, metres to the left: the
    // tool swings the other way round each bend, and a line that keeps it a metre off a corner one way can clip it
    // the other.
    private static readonly double[] BackLineAside = { 0, 1, -1, 2, -2, 4, -4 };

    /// <summary>A line moved to its left by <paramref name="aside"/> metres (to its right when negative). On the inside
    /// of a bend it turns tighter than the line did: the join takes no part of it tighter than the turn radius.</summary>
    private static List<Vec3> Aside(List<Vec3> line, double aside)
    {
        var moved = new List<Vec3>(line.Count);
        foreach (var q in line) moved.Add(new Vec3(q.Easting - Math.Cos(q.Heading) * aside, q.Northing + Math.Sin(q.Heading) * aside, q.Heading));
        return moved;
    }

    // By the budget asked with (0: the one every asker has): another budget is another question. The search's own
    // answer is kept apart, so that a way round asked with knownLinesOnly is not searched again to be settled.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(StretchId From, Along Way, int Poses), TurnAnswer> _rounds = new(), _own = new();
    private volatile TurnSearch? _noLimit;

    private TurnAnswer Round(in Question asked, Stretch from, Stretch to, int? maxPoses, CancellationToken cancel, bool knownLinesOnly)
    {
        var way = asked.Way;
        var key = (from.Id, way, maxPoses ?? 0);
        if (_rounds.TryGetValue(key, out var known)) return known;
        if (!_own.TryGetValue(key, out var own))
        {
            own = Answer(asked, maxPoses, cancel);
            if (own.Report.Stop == SearchStop.Cancelled) return own;
            _own.TryAdd(key, own);
        }
        var answer = own;
        bool settled = true;
        // Along the obstacle's own outline first: taken while it is worth what a line kept is (KeptLineWorth,
        // KeptLineGivesUp). Held to costing no more than the search's own, one pass in three at an obstacle kept its
        // own line and the lines lay metres apart again. Where the search found nothing the outline is weighed against
        // what the lines of the other passes give (below): taken unweighed it left up to 31 m more of a pass unworked.
        bool onOutline = false;
        TurnAnswer? outline = null;
        if (_in.Search.RoundTheObstacle)
        {
            outline = AlongTheOutline(asked, from, to, cancel);
            if (cancel.IsCancellationRequested) return CalledOff();
            if (outline != null && own.Path != null && Worth(outline, own))
            {
                answer = outline with { Report = own.Report };
                onOutline = true;
            }
        }
        TurnAnswer CalledOff() => TurnAnswer.Refused(new TurnRefusal(RefusalReason.Cancelled), own.Report with { Stop = SearchStop.Cancelled }) with { PlainLength = own.PlainLength };
        var (lo, hi) = way == Along.WithTrack ? (from, to) : (to, from);
        bool followed = false;
        // The line of the pass beside it; where that pass has no way round, of the one beside that, and so on.
        for (var wider = onOutline ? null : WiderBeside(lo, hi); wider is { } w && w.Lo.Allows(way) && w.Hi.Allows(way); wider = WiderBeside(w.Lo, w.Hi))
        {
            var (wFrom, wTo) = way == Along.WithTrack ? (w.Lo, w.Hi) : (w.Hi, w.Lo);
            TurnAnswer? beside;
            if (!knownLinesOnly) beside = Find(wFrom, way, null, wTo, way, maxPoses, cancel);
            else if (!_rounds.TryGetValue((wFrom.Id, way, maxPoses ?? 0), out beside)) { settled = false; break; }
            if (beside.Report.Stop == SearchStop.Cancelled) return CalledOff();
            if (beside.Path != null)
            {
                followed = true;
                var joined = Run(asked with { Kept = beside.Path }, _longest, 0, cancel).Answer;
                if (joined.Path != null && (own.Path == null || (Cost(joined) <= KeptLineWorth * Cost(own) && Unworked(joined) <= Unworked(own) + KeptLineGivesUp)))
                    answer = joined with { Report = own.Report };
                break;
            }
        }
        // The widest gap's line: the other way's, driven backwards, where it is the cheaper.
        var back = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        if (!onOutline && !followed && settled && to.Allows(back) && from.Allows(back))
        {
            var otherKey = (to.Id, back, maxPoses ?? 0);
            if (!_own.TryGetValue(otherKey, out var other))
            {
                if (knownLinesOnly) settled = false;
                else
                {
                    other = Answer(EndQuestion(to, back, from, back), maxPoses, cancel);
                    if (other.Report.Stop == SearchStop.Cancelled) return CalledOff();
                    _own.TryAdd(otherKey, other);
                }
            }
            if (other?.Path is { } line)
            {
                var backwards = new List<Vec3>(line.Count);
                for (int i = line.Count - 1; i >= 0; i--)
                {
                    double h = (line[i].Heading + Math.PI) % (2 * Math.PI);
                    backwards.Add(new Vec3(line[i].Easting, line[i].Northing, h));
                }
                TurnAnswer? best = null;
                foreach (double aside in BackLineAside)
                {
                    var moved = aside == 0 ? backwards : Aside(backwards, aside);
                    var joined = Run(asked with { Kept = moved }, _longest, 0, cancel).Answer;
                    if (cancel.IsCancellationRequested) return CalledOff();
                    if (joined.Path != null && (best == null || Cost(joined) < Cost(best))) best = joined;
                }
                if (best != null && (own.Path == null || (Cost(best) < Cost(own) && Unworked(best) <= Unworked(own) + KeptLineGivesUp)))
                    answer = best with { Report = own.Report };
            }
        }
        // Refused for its length after a search: the length said is the one the way round would have, which may be
        // one on a line kept that is itself longer than the setting. (Further off in a straight line than the longest
        // turn, that distance is said and nothing is searched.)
        if (answer.Refusal?.Reason == RefusalReason.LongerThanMaxTurnLength && own.Report.Stop != SearchStop.NotSearched && _longest < double.MaxValue)
        {
            var free = (_noLimit ??= new TurnSearch(_table, double.MaxValue)).Find(from, way, null, to, way, maxPoses, cancel, knownLinesOnly);
            if (free.Report.Stop == SearchStop.Cancelled) return CalledOff();
            if (free.Path != null) answer = free.Length <= _longest ? free with { Report = own.Report } : answer with { Refusal = answer.Refusal with { Needed = free.Length } };
        }
        if (!onOutline && outline != null && own.Path == null && (answer.Path == null || Worth(outline, answer)))
            answer = outline with { Report = own.Report };
        if (settled && !cancel.IsCancellationRequested) _rounds.TryAdd(key, answer);
        return answer;

        // A line offered is taken over a way round while it costs no more than KeptLineWorth times as much and leaves
        // no more than KeptLineGivesUp more of the pass unworked.
        bool Worth(TurnAnswer line, TurnAnswer than) => Cost(line) <= KeptLineWorth * Cost(than) && Unworked(line) <= Unworked(than) + KeptLineGivesUp;

        // What a way round costs: its metres in the body of the field, and the pass it leaves unworked at either end.
        double Unworked(TurnAnswer a) => Math.Abs(from.Exit(way) - a.LeavesAt) + Math.Abs(a.LandsAt - to.Entry(way));
        // As the search counts it: what it turns beyond a whole turn costs too.
        double Cost(TurnAnswer a)
        {
            double turned = 0;
            for (int i = 1; i < a.Path!.Count; i++) turned += Math.Abs(Math.IEEERemainder(a.Path[i].Heading - a.Path[i - 1].Heading, 2 * Math.PI));
            return _in.Search.BodyCost * a.Length + _in.Search.EarlyTurnCost * Unworked(a) + _in.Search.ExcessTurnCost * Math.Max(0, turned - 2 * Math.PI);
        }
    }

    // ── A way round: along the obstacle's outline ───────────────────────────────────────────────
    // The line every pass an obstacle cuts can take is the obstacle's own: its outline moved out by what the implement
    // needs (its reach to the side and the U-turn distance, as beside a hard fence), going round its corners at that
    // distance and across where it draws back at the radius. Given to the search as a line kept, either way round the
    // obstacle, the cheaper taken; all the rules of a turn are asked of the whole. Where the implement's end swings
    // out at a corner the first of a few lines further out that it fits on. The search's own way round is one search's
    // luck: the same field with the passes 0.4 m over gave a way round 70 m off an obstacle where it had kept within
    // 30 m (391 m for 383 m), the passes beside followed it, and a pass the search found nothing for in its poses took
    // the other way's line backwards and came back onto the pass 60 m late (#1309).

    // The outline is taken within this of where the pass stops and of where it starts again, with this much more of
    // it at either end for the bends onto it and off it, metres.
    private const double OutlineWithin = 40, OutlineMore = 30;
    private EdgeLine[][]? _outlines;

    // The obstacles' outlines, each moved out by what the implement needs and by the same more as beside a hard fence,
    // in the order tried.
    private EdgeLine[][] Outlines()
    {
        if (Volatile.Read(ref _outlines) is { } made) return made;
        var tool = _in.Rig.Tool;
        double reach = tool.Width / 2 + Math.Abs(tool.Offset);
        var lines = HardEdgeIn.Select(more => _in.Field.Obstacles.Select(o => new EdgeLine(o, _fromBoundary + reach + more, _r, outward: true)).ToArray()).ToArray();
        return Interlocked.CompareExchange(ref _outlines, lines, null) ?? lines;
    }

    /// <summary>The way round along the obstacle's outline, the cheaper of the two ways round it; null when there is
    /// none (or the question was called off).</summary>
    private TurnAnswer? AlongTheOutline(in Question asked, Stretch from, Stretch to, CancellationToken cancel)
    {
        var way = asked.Way;
        var a = _table.PointOn(asked.Pass, from.Exit(way), way); var b = _table.PointOn(asked.Pass, to.Entry(way), way);
        Vec2 stops = new(a.Easting, a.Northing), starts = new(b.Easting, b.Northing);
        foreach (var lines in Outlines())
        {
            TurnAnswer? best = null; double bestCost = 0;
            foreach (var line in lines)
                for (int step = 1; step >= -1; step -= 2)
                {
                    if (line.Around(stops, starts, step, OutlineWithin, OutlineMore, _longest) is not { Count: >= 4 } kept) continue;
                    var joined = Run(asked with { Kept = kept }, _longest, 0, cancel).Answer;
                    if (cancel.IsCancellationRequested) return null;
                    if (joined.Path == null) continue;
                    double cost = _in.Search.BodyCost * joined.Length
                        + _in.Search.EarlyTurnCost * (Math.Abs(from.Exit(way) - joined.LeavesAt) + Math.Abs(joined.LandsAt - to.Entry(way)));
                    if (best == null || cost < bestCost) { best = joined; bestCost = cost; }
                }
            if (best != null) return best;
        }
        return null;
    }

    /// <summary>The gap of a pass beside this one that lies by this gap and is wider (of two as wide, the lower
    /// pass's): the pass whose way round this one follows. Null for the widest, which none is beside.</summary>
    private (Stretch Lo, Stretch Hi)? WiderBeside(Stretch lo, Stretch hi)
    {
        int k = lo.Id.Pass; double spacing = _in.Rig.PassSpacing;
        Vec3 a = _table.PointOn(k, lo.To, Along.WithTrack), b = _table.PointOn(k, hi.From, Along.WithTrack);
        double widest = hi.From - lo.To; int widestPass = k;
        (Stretch, Stretch)? found = null;
        for (int n = k - 1; n <= k + 1; n += 2)
        {
            var st = _table.Stretches(n);
            for (int i = 0; i + 1 < st.Count; i++)
            {
                double wide = st[i + 1].From - st[i].To;
                if (!(wide > widest || (wide == widest && n < widestPass))) continue;
                Vec3 a2 = _table.PointOn(n, st[i].To, Along.WithTrack), b2 = _table.PointOn(n, st[i + 1].From, Along.WithTrack);
                // The two gaps lie by each other: their ends no further apart than three passes or half the wider gap,
                // and the middle of this one within a pass and a half of the other.
                double most = Math.Max(3 * spacing, wide / 2);
                if (GeometryMath.Distance(a, a2) > most || GeometryMath.Distance(b, b2) > most) continue;
                if (ToLine((a.Easting + b.Easting) / 2, (a.Northing + b.Northing) / 2, a2, b2) > 1.5 * spacing) continue;
                widest = wide; widestPass = n; found = (st[i], st[i + 1]);
            }
        }
        return found;

        static double ToLine(double e, double n, Vec3 p, Vec3 q)
        {
            double dx = q.Easting - p.Easting, dy = q.Northing - p.Northing, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-9 ? 0 : Math.Clamp(((e - p.Easting) * dx + (n - p.Northing) * dy) / l2, 0, 1);
            return Math.Sqrt(Sq(e - p.Easting - t * dx) + Sq(n - p.Northing - t * dy));
        }
    }

    /// <summary>
    /// The turn that leaves pass <paramref name="pass"/> at <paramref name="leaveAt"/> and nowhere
    /// else (a manual turn: the operator turns here, not at the end of the pass), onto stretch
    /// <paramref name="to"/> at or after <paramref name="landNear"/> the way it is then driven.
    /// </summary>
    public TurnAnswer FindFromHere(int pass, Along way, double leaveAt, Stretch to, Along landWay, double landNear, int? maxPoses = null, CancellationToken cancel = default) =>
        Answer(new Question(pass, way, leaveAt, leaveAt, to, landWay, landNear, null), maxPoses, cancel);

    /// <summary>One question: the pass driven from <paramref name="StartAt"/> to <paramref name="EndAt"/>, anywhere
    /// between which the turn may leave it, and where it lands (near <paramref name="LandNear"/>, or with none at the
    /// end the stretch is entered at). With <paramref name="Kept"/>, no search: the way round along that line; with
    /// <paramref name="Edge"/> that line is the edge of the field (a wide turn), joined by the bend alone.</summary>
    private readonly record struct Question(int Pass, Along Way, double StartAt, double EndAt, Stretch To, Along LandWay, double? LandNear, Stretch? From, IReadOnlyList<Vec3>? Kept = null, bool Edge = false);

    private TurnAnswer Answer(in Question q, int? maxPoses, CancellationToken cancel)
    {
        double longest = _longest;
        int budget = maxPoses ?? _in.Search.MaxPoses;
        var first = Run(q, longest, budget, cancel);
        if (first.Answer.Path != null || !first.HeldByLength) return first.Answer;

        // No turn, and the longest turn was what stopped some of the looking: the operator is told
        // how long the turn would be, so the same is asked again with no limit.
        var again = Run(q, double.MaxValue, budget, cancel);
        if (again.Answer.Path == null) return first.Answer;
        // The limit only stopped looking where a turn might be longer: what the search without it finds may be within
        // it after all, and is then the turn (#1174: 68 m with the limit at 70 m was refused as too long).
        var poses = first.Answer.Report.Poses + again.Answer.Report.Poses;
        if (again.Answer.Length <= longest) return again.Answer with { Report = again.Answer.Report with { Poses = poses } };
        return TurnAnswer.Refused(new TurnRefusal(RefusalReason.LongerThanMaxTurnLength, longest, again.Answer.Length),
            first.Answer.Report with { Poses = poses }) with { PlainLength = again.Answer.PlainLength };
    }

    // Turned: how far the turn has turned the tractor since it left the pass, radians, either way counted alike.
    // Th0: its heading where it left the pass; Lo and Hi: the least and the most its heading has been since.
    private readonly record struct Node(double X, double Y, double Th, double G, bool OnPass, int Parent, double S, double Len, RigState Rig, double Turned = 0, double Th0 = 0, double Lo = 0, double Hi = 0);

    private readonly record struct Landing(double S, double Back, double X, double Y, double Th);

    private static Vec3 Pose(double x, double y, double th)
    {
        double h = (Math.PI / 2 - th) % (2 * Math.PI);
        return new Vec3(x, y, h < 0 ? h + 2 * Math.PI : h);
    }

    private bool Fits(double x, double y, double th, in RigState rig) => _rig.FitsInTurn(Pose(x, y, th), rig, Give);
    // Come to from the pose before it on the path: what lies between the two fits as well.
    private bool Fits(double fromX, double fromY, double fromTh, in RigState before, double x, double y, double th, in RigState rig) =>
        _rig.FitsInTurn(Pose(fromX, fromY, fromTh), before, Pose(x, y, th), rig, Give);

    private (TurnAnswer Answer, bool HeldByLength) Run(in Question asked, double longest, int maxPoses, CancellationToken cancel)
    {
        var way = asked.Way; var landWay = asked.LandWay; var to = asked.To;
        int k = asked.Pass, k2 = to.Id.Pass, dir = (int)way, landDir = (int)landWay;
        double r = _r, ds = _in.Search.StepLength, bodyCost = _in.Search.BodyCost, passCost = _in.Search.EarlyTurnCost;
        double across = Math.Abs(_in.SteerOffset(k2, landWay) - _in.SteerOffset(k, way));
        double plain = way != landWay ? PlainTurnLength(r, across) : 0;
        double end1 = asked.EndAt;
        // Pass left unworked: a metre of it costs a metre of turn while the half of its stretch is still worked, and
        // EarlyTurnCost beyond that (the plain turn's own depth is given up on every pass; a short stretch is not
        // given up whole to it).
        // Round an obstacle onto the rest of the same pass, no other pass works what is given up, and the way round
        // is in the body of the field at BodyCost a metre: at a metre for a metre it cut the corner over 36 m of a
        // 50 m stretch (a bug report of 14 Dec 2026). No metre of it is cheap: every one costs what a body metre does.
        double freeLeave = asked.From is { } fromStretch ? fromStretch.Length / 2 : double.MaxValue, freeLand = to.Length / 2;
        if (k == k2 && way == landWay) freeLeave = freeLand = 0;
        double LeaveCost(double metres) => metres + (passCost - 1) * Math.Max(0, metres - freeLeave);
        double LandCost(double metres) => metres + (passCost - 1) * Math.Max(0, metres - freeLand);
        (TurnAnswer, bool) No(RefusalReason why, SearchStop stop, int poses = 0, int landings = 0, double have = 0, double needed = 0, bool held = false) =>
            (TurnAnswer.Refused(new TurnRefusal(why, have, needed), new SearchReport(poses, 0, landings, stop)) with { PlainLength = plain }, held);

        (double X, double Y, double Th) On1(double s) { var p = _table.PointOn(k, s, way); return (p.Easting, p.Northing, Math.PI / 2 - p.Heading); }
        (double X, double Y, double Th) On2(double s) { var p = _table.PointOn(k2, s, landWay); return (p.Easting, p.Northing, Math.PI / 2 - p.Heading); }

        // ── Where the turn may land ─────────────────────────────────────────────────────────────
        var entry = landWay == Along.WithTrack ? to.Low : to.High;
        double room = _in.Settings.LandingRoom;
        // A corner that widens: less than the landing room will do when it is more than the run being driven has.
        // The turn cannot land at the very end of so short a run (it would swing out past it), so half of the
        // run ahead of the landing is enough.
        if (asked.LandNear == null && !entry.CanLand && to.CanBeLandedOn(landWay, asked.From, way)) room = Math.Max(PointSpacing, entry.WhyNot!.Have / 2);
        else if (asked.LandNear == null && !entry.CanLand) return (TurnAnswer.Refused(entry.WhyNot ?? new TurnRefusal(RefusalReason.NoRoomToLand), new SearchReport(0, 0, 0, SearchStop.NotSearched)) with { PlainLength = plain }, false);
        double enter = to.Entry(landWay);
        if (asked.LandNear is { } nearTo) enter = landDir > 0 ? Math.Max(nearTo, enter) : Math.Min(nearTo, enter);
        var landings = new List<Landing>();
        double most = 0;
        // A wide turn along the edge lands where its bend off the line ends: the places are as near each other as
        // the line's points (a pass that meets the line at a slant is joined well back from its end).
        IEnumerable<double> backs = LandBack;
        if (asked.Edge)
        {
            var fine = new List<double>();
            for (double back = 0; back <= LandBack[^1]; back += PointSpacing) fine.Add(back);
            backs = fine;
        }
        foreach (double back in backs)
        {
            double s = enter + landDir * back;
            if ((to.Exit(landWay) - s) * landDir < room) break;
            // The landing room: pass ahead of the landing, inside the turn line all the way.
            double ahead = 0;
            for (; ahead < room; ahead += PointSpacing)
            {
                var q = On2(s + landDir * ahead);
                if (_area.Clearance(q.X, q.Y) < _fromBoundary - Give) break;
            }
            most = Math.Max(most, ahead);
            if (ahead < room) continue;
            var g = On2(s);
            // A place where the rig itself does not fit is no place to land. (A trailed tool is not asked here:
            // where it is when the tractor lands is the turn's doing.)
            if (_trailed ? !_rig.TractorFitsInTurn(Pose(g.X, g.Y, g.Th), Give) : !Fits(g.X, g.Y, g.Th, _rig.Start(Pose(g.X, g.Y, g.Th)))) continue;
            landings.Add(new Landing(s, back, g.X, g.Y, g.Th));
        }
        if (landings.Count == 0) return No(RefusalReason.NoRoomToLand, SearchStop.NotSearched, have: most, needed: _in.Settings.LandingRoom);

        // ── Where it may begin: on the stretch, ahead of the tractor, not far before the end ────
        double sStart = asked.StartAt;
        if ((end1 - sStart) * dir < 0) return No(RefusalReason.TooLateToStart, SearchStop.NotSearched, landings: landings.Count);
        var start = On1(sStart);

        // ── Landings in another room than the tractor's ─────────────────────────────────────────
        int startCell = CoarseCell(start.X, start.Y), startRoom = startCell < 0 ? 0 : _room[startCell];
        if (startRoom > 0)
        {
            landings.RemoveAll(g => { int c = CoarseCell(g.X, g.Y); return c < 0 || _room[c] != startRoom; });
            if (landings.Count == 0) return No(RefusalReason.NotReachable, SearchStop.NotSearched);
        }

        // ── Every landing further off than the longest turn ─────────────────────────────────────
        // A turn is no shorter than the straight line from where it leaves the pass to where it lands.
        if (longest < double.MaxValue)
        {
            double nearest = double.MaxValue;
            for (double at = sStart; ; at += dir * 2)
            {
                if ((end1 - at) * dir < 0) at = end1;
                var q = On1(at);
                foreach (var g in landings) nearest = Math.Min(nearest, (g.X - q.X) * (g.X - q.X) + (g.Y - q.Y) * (g.Y - q.Y));
                if (at == end1) break;
            }
            nearest = Math.Sqrt(nearest);
            if (nearest > longest) return No(RefusalReason.LongerThanMaxTurnLength, SearchStop.NotSearched, landings: landings.Count, have: longest, needed: nearest);
        }

        bool roundObstacle = k == k2 && way == landWay;
        // A metre near the fence is the cheap one, so a turn is made at the edge. Round an obstacle every metre costs
        // alike: the way round is the short one, wherever the fence is (an obstacle with its north side near the
        // fence was gone round by the north, 151 m, where the south corner is 96 m; a bug report of 15 Dec 2026).
        double Rate(double x, double y) => roundObstacle || _area.ToFence(x, y) > _band ? bodyCost : 1;
        // Turning beyond what the plain turn turns: each radian of it costs ExcessTurnCost metres, whatever the
        // radius. A turn onto a pass driven the same way (the way round an obstacle) has no plain turn: out beside the
        // obstacle, along it and back is four quarter bends at the most, and what it turns beyond a whole turn is
        // counted (uncounted, it came down onto the pass by a loop, 505 degrees; a bug report of 14 Dec 2026).
        double plainTurning = way != landWay ? PlainTurnTurning(r, across) : 2 * Math.PI;
        double extraBend = _in.Search.ExcessTurnCost;
        double Excess(double from, double to) => extraBend * (Math.Max(0, to - plainTurning) - Math.Max(0, from - plainTurning));

        Landing Nearest(double x, double y)
        {
            double best = double.MaxValue; var g = landings[0];
            foreach (var c in landings) { double d = (c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y); if (d < best) { best = d; g = c; } }
            return g;
        }
        // What is left of a turn from a pose, at the least: the shortest curve to the nearest landing, the field not in the way.
        double Direct(double x, double y, double th)
        {
            var g = Nearest(x, y);
            double len = DubinsCurve.ShortestLength(x, y, th, g.X, g.Y, g.Th, r);
            return len == double.MaxValue ? Math.Sqrt((g.X - x) * (g.X - x) + (g.Y - y) * (g.Y - y)) : len;
        }

        // The price of the way from every cell to the nearest landing, over the ground the tractor may be on, with the
        // body of the field at its cost: what is left of a turn that has far to go. The direct curve knows neither the
        // field nor that price, and over 100 m a search spreads out instead of going there. Made only for a search
        // with no turn after PriceWayAt poses; out from the landings to the tractor's cell and 150 m more.
        float[]? way2 = null; double wayFar = 0;
        void PriceTheWay()
        {
            way2 = new float[_room.Length]; Array.Fill(way2, float.MaxValue);
            var pq = new PriorityQueue<int, float>();
            float RateOf(int c) => _area.ToFence(_e0 + (c % _cnx + 0.5) * Coarse, _n0 + (c / _cnx + 0.5) * Coarse) - Coarse * 0.71 > _band || roundObstacle ? (float)bodyCost : 1f;
            foreach (var g in landings) { int c = CoarseCell(g.X, g.Y); if (c >= 0 && way2[c] > 0) { way2[c] = 0; pq.Enqueue(c, 0); } }
            float stopAt = float.MaxValue;
            while (pq.TryDequeue(out int c, out float d))
            {
                if (d > way2[c]) continue;
                wayFar = d;
                if (c == startCell && stopAt == float.MaxValue) stopAt = d + 150;
                if (d > stopAt) break;
                int cx = c % _cnx, cy = c / _cnx; float rc = RateOf(c);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qx = cx + dx, qy = cy + dy;
                        if ((dx == 0 && dy == 0) || qx < 0 || qy < 0 || qx >= _cnx || qy >= _cny) continue;
                        int q = qy * _cnx + qx;
                        if (_room[q] != startRoom) continue;
                        float nd = d + (float)(dx != 0 && dy != 0 ? Coarse * 1.41421356 : Coarse) * Math.Min(rc, RateOf(q));
                        if (nd < way2[q]) { way2[q] = nd; pq.Enqueue(q, nd); }
                    }
            }
        }
        double Way(double x, double y)
        {
            if (way2 == null) return 0;
            int c = CoarseCell(x, y); if (c < 0) return 0;
            double d = way2[c] == float.MaxValue ? wayFar : way2[c];
            return Math.Max(0, 0.92 * d - 10);   // over the cells the way is up to 8 % long, and a cell out at each end
        }

        // Back from the landing over the curve while it is on the pass landed on and along it: where it joins the
        // pass. True when that is before the stretch the turn lands on (by more than a point's spacing).
        bool JoinsBefore(List<(double X, double Y, double Th)> c, double landS)
        {
            double back = 0;
            for (int i = c.Count - 1; i > 0; i--)
            {
                back += Math.Sqrt(Sq(c[i].X - c[i - 1].X) + Sq(c[i].Y - c[i - 1].Y));
                var q = On2(landS - landDir * back);
                if (Sq(c[i - 1].X - q.X) + Sq(c[i - 1].Y - q.Y) > OnPassLine * OnPassLine) break;
                if (Math.Abs(Math.IEEERemainder(c[i - 1].Th - q.Th, 2 * Math.PI)) > AlongPassLine) break;
                if ((landS - landDir * back - to.Entry(landWay)) * landDir < -PointSpacing) return true;
            }
            return false;
        }

        var nodes = new List<Node>();
        var open = new PriorityQueue<int, double>();

        // A turn no driver makes is no turn: nobody drives one by hand, and where it is that tight the operator
        // skips passes (the maintainer, 2026-12-11). Two things make one.
        // A curl: it comes round over the pass it left or the pass it lands on within a loop's width (twice the
        // radius) of where it left or landed, or over itself. (Further back a turn may cross the pass it left: the
        // way to a pass that begins far behind.)
        // A swing: the tractor is turned further away from where the turn takes it than the plain turn swings out
        // and MostSwingOut more, at either end: thrown hard one way and then the other. A turn takes the tractor
        // from its heading to the opposite one, by the left or by the right; its heading stays between the two,
        // the swing out beyond each. A turn onto a pass driven the same way has no plain turn, and only the curl
        // is asked of it.
        var turnLine = new List<(double X, double Y, double Th)>();
        var stretchLeft = asked.From;
        double swing = way != landWay ? (PlainTurnTurning(r, across) - Math.PI) / 4 + _in.Search.MostSwingOut : double.MaxValue;
        bool Swings(double th0, double lo, double hi) =>
            !(lo >= th0 - swing && hi <= th0 + Math.PI + swing) && !(hi <= th0 + swing && lo >= th0 - Math.PI - swing);
        bool NoDriversTurn(int from, List<(double X, double Y, double Th)> c, in Landing land)
        {
            double th = nodes[from].Th, lo = nodes[from].Lo, hi = nodes[from].Hi;
            foreach (var q in c)
            {
                th += Math.IEEERemainder(q.Th - th, 2 * Math.PI);
                lo = Math.Min(lo, th); hi = Math.Max(hi, th);
            }
            if (Swings(nodes[from].Th0, lo, hi)) return true;
            if (_in.Search.Curls) return false;

            turnLine.Clear();
            int n = from;
            for (; !nodes[n].OnPass; n = nodes[n].Parent) turnLine.Add((nodes[n].X, nodes[n].Y, 0));
            turnLine.Add((nodes[n].X, nodes[n].Y, 0));
            turnLine.Reverse();
            double leftAt = nodes[n].S;
            int every = Math.Max(1, (int)Math.Round(ds / PointSpacing));
            for (int i = 0; i < c.Count; i++) if (i % every == every - 1 || i == c.Count - 1) turnLine.Add(c[i]);

            return Curls(leftAt, land);
        }
        // The turn in turnLine comes round over itself, or over a pass within a loop's width of its end there.
        bool Curls(double leftAt, in Landing land)
        {
            for (int i = 1; i < turnLine.Count; i++)
                for (int j = i + 2; j < turnLine.Count; j++)
                    if (Crosses(turnLine[i - 1], turnLine[i], turnLine[j - 1], turnLine[j])) return true;

            double width = 2 * r;
            double behind = stretchLeft is { } f ? Math.Min(width, (leftAt - f.Entry(way)) * dir) : width;
            double ahead = Math.Min(width, (to.Exit(landWay) - land.S) * landDir);
            return CrossesPass(true, leftAt, behind) || CrossesPass(false, land.S, ahead);
        }
        // The pass left, back from where the turn left it; or the pass landed on, on from the landing.
        bool CrossesPass(bool left, double from, double far)
        {
            (double X, double Y, double Th) at(double m) => left ? On1(from - dir * m) : On2(from + landDir * m);
            const double first = 1, apart = 4;   // clear of where the turn itself is on the pass
            if (far <= first) return false;
            var a = at(first);
            for (double m = first; m < far;)
            {
                m = Math.Min(m + apart, far);
                var b = at(m);
                for (int i = 1; i < turnLine.Count; i++)
                    if (Crosses(turnLine[i - 1], turnLine[i], a, b)) return true;
                a = b;
            }
            return false;
        }
        // ── Along a line kept: no search ─────────────────────────────────────────────────────────
        // From a place on the pass the cheapest curve the rig fits on onto the line, the line, and from it the
        // cheapest curve onto a landing; the two that with the line between them cost least. All the rules of a
        // turn are asked of the whole, the rig carried along it from where it leaves the pass.
        if (asked.Kept is { Count: >= 4 } keptPath)
        {
            var kept = new List<(double X, double Y, double Th)>(keptPath.Count);
            foreach (var p in keptPath) kept.Add((p.Easting, p.Northing, Math.PI / 2 - p.Heading));
            int n = kept.Count;
            var along = new double[n];
            for (int i = 1; i < n; i++) along[i] = along[i - 1] + Math.Sqrt(Sq(kept[i].X - kept[i - 1].X) + Sq(kept[i].Y - kept[i - 1].Y));
            // How many of the line's steps up to each point bend tighter than the radius (a line moved aside, on the
            // inside of a bend): a way along it takes none of them.
            var tight = new int[n];
            for (int i = 1; i < n; i++)
            {
                double turned = Math.Abs(Math.IEEERemainder(kept[i].Th - kept[i - 1].Th, 2 * Math.PI));
                tight[i] = tight[i - 1] + (turned > 1e-9 && along[i] - along[i - 1] < 0.95 * r * turned ? 1 : 0);
            }
            // Along the edge of the field the bends are tried between places half as far apart and no further off than
            // a bend reaches, and with no straight to speak of: the turn is on the line from the pass to the pass, and
            // does not cut to it or from it across the field.
            bool edge = asked.Edge;
            int stride = edge ? 1 : 2;
            double farthest = edge ? 2 * r + 2 : FarthestJoin;
            bool Joins(in DubinsCurve.Parts parts, double fromTh, double toTh) =>
                !edge || ((parts.Radii - parts.Turning) * r <= EdgeJoinStraight
                    && parts.Turning <= Math.Abs(Math.IEEERemainder(toTh - fromTh, 2 * Math.PI)) + EdgeJoinTurning);
            var places = new List<(double S, double X, double Y, double Th)>();
            for (double s = end1; (s - sStart) * dir >= -1e-9; s -= dir * (edge ? PointSpacing : ds))
            {
                var q = On1(s);
                if (Fits(q.X, q.Y, q.Th, _rig.Start(Pose(q.X, q.Y, q.Th)))) places.Add((s, q.X, q.Y, q.Th));
            }
            var tries = new List<(double Cost, DubinsCurve.Parts Parts, int At)>();
            var drawn = new List<(double X, double Y, double Th)>();
            bool Drives((double X, double Y, double Th) a, (double X, double Y, double Th) b, in DubinsCurve.Parts parts)
            {
                drawn.Clear();
                if (!DubinsCurve.Walk(parts, a.X, a.Y, a.Th, b.X, b.Y, b.Th, r, PointSpacing, drawn)) return false;
                var rig = _rig.Start(Pose(a.X, a.Y, a.Th)); double px = a.X, py = a.Y, pth = a.Th;
                foreach (var q in drawn)
                {
                    var was = rig; rig = _rig.Step(rig, Pose(q.X, q.Y, q.Th));
                    if (!Fits(px, py, pth, was, q.X, q.Y, q.Th, rig)) return false;
                    px = q.X; py = q.Y; pth = q.Th;
                }
                return true;
            }
            var onCost = new double[n]; var onCurve = new List<(double X, double Y, double Th)>?[n]; var onFrom = new int[n];
            var offCost = new double[n]; var offCurve = new List<(double X, double Y, double Th)>?[n]; var offTo = new int[n];
            for (int i = 0; i < n; i += stride)
            {
                var at = kept[i];
                tries.Clear();
                for (int pi = 0; pi < places.Count; pi++)
                {
                    var from = places[pi];
                    if (Sq(from.X - at.X) + Sq(from.Y - at.Y) > farthest * farthest) continue;
                    for (int kind = 0; kind < DubinsCurve.Kinds; kind++)
                        if (DubinsCurve.TryMake((DubinsCurve.Kind)kind, from.X, from.Y, from.Th, at.X, at.Y, at.Th, r, out var parts) && parts.Turning <= MostJoinTurning && Joins(parts, from.Th, at.Th))
                            tries.Add((LeaveCost((end1 - from.S) * dir) + bodyCost * parts.Radii * r, parts, pi));
                }
                tries.Sort(static (p, q) => p.Cost.CompareTo(q.Cost));
                for (int ti = 0; ti < tries.Count && ti < JoinsTried; ti++)
                {
                    var from = places[tries[ti].At];
                    if (!Drives((from.X, from.Y, from.Th), at, tries[ti].Parts)) continue;
                    onCost[i] = tries[ti].Cost; onCurve[i] = new(drawn); onFrom[i] = tries[ti].At; break;
                }
                tries.Clear();
                for (int gi = 0; gi < landings.Count; gi++)
                {
                    var g = landings[gi];
                    if (Sq(g.X - at.X) + Sq(g.Y - at.Y) > farthest * farthest) continue;
                    for (int kind = 0; kind < DubinsCurve.Kinds; kind++)
                        if (DubinsCurve.TryMake((DubinsCurve.Kind)kind, at.X, at.Y, at.Th, g.X, g.Y, g.Th, r, out var parts) && parts.Turning <= MostJoinTurning && Joins(parts, at.Th, g.Th))
                            tries.Add((LandCost(g.Back) + bodyCost * parts.Radii * r, parts, gi));
                }
                tries.Sort(static (p, q) => p.Cost.CompareTo(q.Cost));
                for (int ti = 0; ti < tries.Count && ti < JoinsTried; ti++)
                {
                    var g = landings[tries[ti].At];
                    if (!Drives(at, (g.X, g.Y, g.Th), tries[ti].Parts)) continue;
                    offCost[i] = tries[ti].Cost; offCurve[i] = new(drawn); offTo[i] = tries[ti].At; break;
                }
            }
            // The pairs cheapest first. A pair is checked whole, the rig carried along it from where it leaves the pass;
            // one that does not fit so is not the end of the line: the next is tried. Each curve was tried with the rig
            // straight behind, and a tool still swung from the bend before can foul where the line's own way on fits
            // (round an obstacle's corner the cheapest way off the line, 77 poses from its end, did not; a bug report of
            // 24 Dec 2026).
            var pairs = new List<(double Cost, int On, int Off)>();
            for (int i = 0; i < n; i += stride)
            {
                if (onCurve[i] == null) continue;
                for (int j = i; j < n; j += stride)
                    if (offCurve[j] != null && tight[j] == tight[i]) pairs.Add((onCost[i] + bodyCost * (along[j] - along[i]) + offCost[j], i, j));
            }
            if (pairs.Count == 0) return No(RefusalReason.NoTurnFits, SearchStop.NothingLeft, landings: landings.Count);
            // Along the edge of the field the turn is on the line as long as it can be: onto it at the first place a
            // bend reaches it, and off it at the last (the cheapest would be a bend from further back on the pass to a
            // place further along the line, across the corner). One way for each place it can be joined at.
            if (edge)
            {
                pairs.Sort(static (p, q) => p.On != q.On ? p.On.CompareTo(q.On) : q.Off.CompareTo(p.Off));
                int kept1 = 0;
                for (int t = 0; t < pairs.Count; t++) if (t == 0 || pairs[t].On != pairs[t - 1].On) pairs[kept1++] = pairs[t];
                pairs.RemoveRange(kept1, pairs.Count - kept1);
            }
            else pairs.Sort(static (p, q) => p.Cost != q.Cost ? p.Cost.CompareTo(q.Cost) : p.On != q.On ? p.On.CompareTo(q.On) : p.Off.CompareTo(q.Off));
            RefusalReason? firstWhy = null;
            for (int t = 0; t < pairs.Count && t < PairsTried; t++)
            {
                var (_, on, off) = pairs[t];
                var left = places[onFrom[on]]; var land = landings[offTo[off]];
                var whole = new List<(double X, double Y, double Th)> { (left.X, left.Y, left.Th) };
                whole.AddRange(onCurve[on]!);
                for (int i = on + 1; i <= off; i++) whole.Add(kept[i]);
                whole.AddRange(offCurve[off]!);
                var carried = _rig.Start(Pose(left.X, left.Y, left.Th));
                double length = 0;
                bool fits = true;
                for (int i = 1; i < whole.Count && fits; i++)
                {
                    var p = whole[i - 1]; var q = whole[i];
                    var was = carried; carried = _rig.Step(carried, Pose(q.X, q.Y, q.Th));
                    fits = Fits(p.X, p.Y, p.Th, was, q.X, q.Y, q.Th, carried);
                    length += Math.Sqrt(Sq(q.X - p.X) + Sq(q.Y - p.Y));
                }
                if (!fits || length > longest || JoinsBefore(whole, land.S)) { firstWhy ??= RefusalReason.NoTurnFits; continue; }
                if (!_in.Search.Curls)
                {
                    int every = Math.Max(1, (int)Math.Round(ds / PointSpacing));
                    turnLine.Clear();
                    for (int i = 0; i < whole.Count; i++) if (i % every == 0 || i == whole.Count - 1) turnLine.Add(whole[i]);
                    if (Curls(left.S, land)) { firstWhy ??= RefusalReason.NoTurnADriverMakes; continue; }
                }
                return Finish(whole, left.S, land, 0, 0, SearchStop.BestProven, false);
            }
            return No(firstWhy ?? RefusalReason.NoTurnFits, SearchStop.NothingLeft, landings: landings.Count);
        }

        var seen = new Dictionary<long, double>();
        long Key(double x, double y, double th, bool on)
        {
            long ix = (long)Math.Floor((x - _e0) / CellXy) + 8, iy = (long)Math.Floor((y - _n0) / CellXy) + 8;
            double turn = th % (2 * Math.PI); if (turn < 0) turn += 2 * Math.PI;
            long bin = (long)(turn / (2 * Math.PI) * Bins) % Bins;
            return ((ix * 1_000_000 + iy) * Bins + bin) * 2 + (on ? 1 : 0);
        }
        // The priced way beyond FarWayFrom counts for more than its metres (SearchOptions.FarWayWeight): far from the
        // landing the search goes there, and does not first look at every pose that might yet be cheaper. Nearer
        // than that it counts for its metres, and the search is the one a near turn has.
        double farOver = _in.Search.FarWayWeight - 1, farFrom = _in.Search.FarWayFrom;
        double Left(in Node nd)
        {
            double way = Way(nd.X, nd.Y);
            return Math.Max(nd.OnPass ? across : Direct(nd.X, nd.Y, nd.Th), way + farOver * Math.Max(0, way - farFrom));
        }
        // The least a turn through this pose costs: a place on the pass costs the pass left unworked from it.
        double Least(in Node nd) => nd.G + (nd.OnPass ? LeaveCost((end1 - nd.S) * dir) : 0) + Left(nd);
        void Push(in Node nd)
        {
            long key = Key(nd.X, nd.Y, nd.Th, nd.OnPass);
            if (seen.TryGetValue(key, out double g) && g <= nd.G) return;
            seen[key] = nd.G; nodes.Add(nd);
            open.Enqueue(nodes.Count - 1, Least(nd));
        }
        // From the end of the pass back: the end is the first place a turn may leave it, and a place further back
        // is looked at only when the pass it leaves unworked could still be made good by a shorter turn.
        var last = On1(end1);
        Push(new Node(last.X, last.Y, last.Th, 0, true, -1, end1, 0, _rig.Start(Pose(last.X, last.Y, last.Th)), 0, last.Th, last.Th, last.Th));

        // Asked the other way round: from the landings driven backwards (straight and the tightest bend either way, the
        // rig fitting at every step), where could the tractor have come from? Where the loop of a turn does not fit
        // before the landing (a corner, a pocket beside a hard fence) those places run out after a few poses, and there
        // is no turn. When they do not run out within ArrivalPoses nothing is known. A trailed tool is not asked: where
        // it would be is not known backwards, and the tractor alone running out is still an answer.
        bool ArrivalPossible()
        {
            var bseen = new HashSet<long>(); var bopen = new Stack<(double X, double Y, double Th)>();
            foreach (var g in landings) if (bseen.Add(Key(g.X, g.Y, g.Th, false))) bopen.Push((g.X, g.Y, g.Th));
            int n = 0;
            while (bopen.Count > 0)
            {
                if (++n > ArrivalPoses) return true;
                var q = bopen.Pop();
                for (int bend = -1; bend <= 1; bend++)
                {
                    double x = q.X, y = q.Y, th = q.Th; bool ok = true;
                    for (int sub = 0; sub < 3 && ok; sub++)
                    {
                        double step = ds / 3;
                        var was = Pose(x, y, th);
                        if (bend == 0) { x -= PlannerMath.Cos(th) * step; y -= PlannerMath.Sin(th) * step; }
                        else
                        {
                            double cx = x - bend * r * PlannerMath.Sin(th), cy = y + bend * r * PlannerMath.Cos(th);
                            th -= bend * step / r; x = cx + bend * r * PlannerMath.Sin(th); y = cy - bend * r * PlannerMath.Cos(th);
                        }
                        var pose = Pose(x, y, th);
                        ok = _trailed ? _rig.TractorFitsInTurn(pose, Give) : _rig.FitsInTurn(was, _rig.Start(was), pose, _rig.Start(pose), Give);
                    }
                    if (ok && bseen.Add(Key(x, y, th, false))) bopen.Push((x, y, th));
                }
            }
            return false;
        }

        double bestCost = double.MaxValue; int bestNode = -1, bestAt = 0; Landing bestLanding = default;
        List<(double X, double Y, double Th)>? bestCurve = null;
        double spareCost = double.MaxValue; int spareNode = -1; Landing spareLanding = default;
        List<(double X, double Y, double Th)>? spareCurve = null;
        var curve = new List<(double X, double Y, double Th)>();
        var shots = new List<(double Cost, DubinsCurve.Parts Parts, Landing To)>();
        var near = new Landing[NearLandings]; var nearAt = new double[NearLandings];
        int poses = 0; bool held = false, undriven = false;
        var stop = SearchStop.NothingLeft;
        while (open.TryDequeue(out int idx, out double fCost))
        {
            if (fCost >= bestCost) { stop = SearchStop.BestProven; break; }
            var nd = nodes[idx];
            if (seen.TryGetValue(Key(nd.X, nd.Y, nd.Th, nd.OnPass), out double sg) && sg < nd.G) continue;
            if (++poses > maxPoses) { poses--; stop = SearchStop.Budget; break; }
            // With a turn found and not bettered for this many poses, that turn is taken.
            if (bestCurve != null && poses - bestAt > _in.Search.StopAfterNoGain) { stop = SearchStop.NoGain; break; }
            if (poses % 32 == 0 && cancel.IsCancellationRequested) { stop = SearchStop.Cancelled; break; }
            if (bestCurve == null && poses == PriceWayAt && startRoom > 0)
            {
                PriceTheWay();
                var waiting = new List<int>(open.Count);
                foreach (var w in open.UnorderedItems) waiting.Add(w.Element);
                waiting.Sort();   // the order they were made in: the queue's own order is not kept
                open.Clear();
                foreach (int i in waiting) { var w = nodes[i]; open.Enqueue(i, Least(w)); }
            }
            if (bestCurve == null && poses == AskArrivalAt && !ArrivalPossible()) { stop = SearchStop.NothingArrives; break; }

            double leave = nd.OnPass ? LeaveCost((end1 - nd.S) * dir) : 0;   // pass left unworked when the turn begins here
            double lenSoFar = nd.OnPass ? 0 : nd.Len;
            // A turn leaves the pass only from where the rig fits as a turn needs it (a stretch is driven through
            // between the turn line and the fence, and no turn begins there).
            bool mayTurn = !nd.OnPass || Fits(nd.X, nd.Y, nd.Th, nd.Rig);

            // The direct curve from here onto the other stretch, the cheapest that the rig can drive.
            if (mayTurn && (nd.OnPass || poses % ShootEvery == 0))
            {
                shots.Clear();
                int count = landings.Count;
                // Round an obstacle the nearest landings are the ones against it, where the bend back onto the pass
                // has no room: aimed only at those, a search went past the landing it could make and came back to it
                // by a loop (a bug report of 14 Dec 2026). Every landing is aimed at.
                bool nearOnly = !nd.OnPass && count > NearLandings && !roundObstacle;
                if (nearOnly)
                {
                    // The landings nearest this pose.
                    count = 0;
                    foreach (var g in landings)
                    {
                        double d = Sq(g.X - nd.X) + Sq(g.Y - nd.Y);
                        if (count == NearLandings && d >= nearAt[count - 1]) continue;
                        int j = count < NearLandings ? count++ : NearLandings - 1;
                        for (; j > 0 && nearAt[j - 1] > d; j--) { near[j] = near[j - 1]; nearAt[j] = nearAt[j - 1]; }
                        near[j] = g; nearAt[j] = d;
                    }
                }
                for (int gi = 0; gi < count; gi++)
                {
                    var g = nearOnly ? near[gi] : landings[gi];
                    for (int kind = 0; kind < DubinsCurve.Kinds; kind++)
                    {
                        if (!DubinsCurve.TryMake((DubinsCurve.Kind)kind, nd.X, nd.Y, nd.Th, g.X, g.Y, g.Th, r, out var parts)) continue;
                        if (parts.Turning > MostTurning) continue;
                        if (lenSoFar + parts.Radii * r > longest) { held = true; continue; }
                        double c = nd.G + leave + parts.Radii * r + LandCost(g.Back) + Excess(nd.Turned, nd.Turned + parts.Turning);
                        if (c < bestCost) shots.Add((c, parts, g));
                    }
                }
                shots.Sort(static (p, q) => p.Cost.CompareTo(q.Cost));
                for (int si = 0; si < shots.Count && si < CurvesTried + (roundObstacle && (nd.OnPass || poses % SpareEvery == 0) ? SpareCurvesTried : 0); si++)
                {
                    var sh = shots[si];
                    // Round an obstacle, with no turn found yet, the curves after the cheapest are tried too and the
                    // best of them kept as a spare: it is the turn only when the search ends with no other (one way
                    // round in thirty of the corpus's has no other). They land further into the stretch: taken as a
                    // turn found, one in nine of the ways round came out another turn, more often worse than better.
                    // Off the pass only every SpareEvery poses: tried from every pose that aims, a search that found
                    // nothing took nearly three times as long, for one more way round in 170.
                    bool spare = si >= CurvesTried;
                    if (spare && (bestCurve != null || sh.Cost >= spareCost)) break;
                    curve.Clear();
                    if (!DubinsCurve.Walk(sh.Parts, nd.X, nd.Y, nd.Th, sh.To.X, sh.To.Y, sh.To.Th, r, PointSpacing, curve)) continue;
                    double cost = nd.G + leave + LandCost(sh.To.Back) + Excess(nd.Turned, nd.Turned + sh.Parts.Turning), px = nd.X, py = nd.Y; bool ok = true;
                    var rig = nd.Rig; double pth = nd.Th;
                    for (int i = 0; i < curve.Count && ok; i++)
                    {
                        var q = curve[i];
                        var was = rig;
                        rig = _rig.Step(rig, Pose(q.X, q.Y, q.Th));
                        ok = Fits(px, py, pth, was, q.X, q.Y, q.Th, rig);
                        cost += Math.Sqrt(Sq(q.X - px) + Sq(q.Y - py)) * Rate(q.X, q.Y);
                        px = q.X; py = q.Y; pth = q.Th;
                    }
                    if (!ok) continue;
                    // The tractor is on the pass from where the curve joins it, not where the curve ends: a curve whose
                    // last metres run along the pass before the stretch begins lands where the stretch is not.
                    if (JoinsBefore(curve, sh.To.S)) continue;
                    if (NoDriversTurn(idx, curve, sh.To)) { undriven = true; continue; }
                    if (spare)
                    {
                        if (cost < spareCost) { spareCost = cost; spareNode = idx; spareLanding = sh.To; spareCurve = new List<(double X, double Y, double Th)>(curve); }
                    }
                    else if (cost < bestCost)
                    {
                        bestCost = cost; bestNode = idx; bestLanding = sh.To; bestAt = poses;
                        bestCurve = new List<(double X, double Y, double Th)>(curve);
                    }
                    break;
                }
            }

            // The place before this one on the pass: a whole number of steps before the end, or the first place.
            if (nd.OnPass && nd.S != sStart)
            {
                double sOn = nd.S - dir * ds;
                if ((sOn - sStart) * dir < 1e-9) sOn = sStart;
                var on = On1(sOn);
                // Each place is come to once, from the one after it: not a pose to be seen twice (and a first place
                // under a cell from the next is still looked at).
                nodes.Add(new Node(on.X, on.Y, on.Th, nd.G, true, idx, sOn, 0, _rig.Start(Pose(on.X, on.Y, on.Th)), 0, on.Th, on.Th, on.Th));
                open.Enqueue(nodes.Count - 1, Least(nodes[^1]));
            }
            if (!mayTurn) continue;
            // Off it, or on from here: straight, or the tightest bend either way.
            for (int bend = -1; bend <= 1; bend++)
            {
                if (nd.OnPass && bend == 0) continue;
                if (lenSoFar + ds > longest) { held = true; continue; }
                double x = nd.X, y = nd.Y, th = nd.Th, g = nd.G + leave; bool ok = true;
                var rig = nd.Rig;
                for (int sub = 0; sub < 3 && ok; sub++)
                {
                    double step = ds / 3, wasX = x, wasY = y, wasTh = th;
                    if (bend == 0) { x += PlannerMath.Cos(th) * step; y += PlannerMath.Sin(th) * step; }
                    else
                    {
                        double cx = x - bend * r * PlannerMath.Sin(th), cy = y + bend * r * PlannerMath.Cos(th);
                        th += bend * step / r; x = cx + bend * r * PlannerMath.Sin(th); y = cy - bend * r * PlannerMath.Cos(th);
                    }
                    var was = rig;
                    rig = _rig.Step(rig, Pose(x, y, th));
                    ok = Fits(wasX, wasY, wasTh, was, x, y, th, rig);
                    g += step * Rate(x, y);
                }
                double turned = nd.Turned + (bend == 0 ? 0 : ds / r);
                double lo = Math.Min(nd.Lo, th), hi = Math.Max(nd.Hi, th);
                if (ok && !Swings(nd.Th0, lo, hi)) Push(new Node(x, y, th, g + Excess(nd.Turned, turned), false, idx, 0, lenSoFar + ds, rig, turned, nd.Th0, lo, hi));
            }
        }

        if (bestCurve == null && spareCurve != null) { bestCost = spareCost; bestNode = spareNode; bestLanding = spareLanding; bestCurve = spareCurve; }
        if (bestCurve == null)
        {
            var why = stop switch
            {
                SearchStop.Budget => RefusalReason.BudgetSpent,
                SearchStop.Cancelled => RefusalReason.Cancelled,
                _ when undriven => RefusalReason.NoTurnADriverMakes,
                _ => RefusalReason.NoTurnFits,
            };
            return No(why, stop, poses, landings.Count, held: held);
        }

        // The path: back through the poses to where it left the pass, each step drawn again, then the curve.
        var chain = new List<int>();
        for (int i = bestNode; i >= 0 && !nodes[i].OnPass; i = nodes[i].Parent) chain.Add(i);
        chain.Reverse();
        var leaves = nodes[chain.Count > 0 ? nodes[chain[0]].Parent : bestNode];
        var line = new List<(double X, double Y, double Th)> { (leaves.X, leaves.Y, leaves.Th) };
        foreach (int c in chain)
        {
            var nd = nodes[c]; var pr = nodes[nd.Parent];
            double turned = Math.IEEERemainder(nd.Th - pr.Th, 2 * Math.PI);
            int bend = Math.Abs(turned) < 1e-9 ? 0 : Math.Sign(turned);
            double x = pr.X, y = pr.Y, th = pr.Th;
            for (int sub = 0; sub < 3; sub++)
            {
                double step = ds / 3;
                if (bend == 0) { x += PlannerMath.Cos(th) * step; y += PlannerMath.Sin(th) * step; }
                else
                {
                    double cx = x - bend * r * PlannerMath.Sin(th), cy = y + bend * r * PlannerMath.Cos(th);
                    th += bend * step / r; x = cx + bend * r * PlannerMath.Sin(th); y = cy - bend * r * PlannerMath.Cos(th);
                }
                line.Add((x, y, th));
            }
        }
        line.AddRange(bestCurve);

        // The search goes by steps of one length, each straight or at the tightest bend, so along a fence that is
        // not at one of its headings it weaves: a wave of bends a driver would not make (the maintainer's drive of
        // 2026-12-11, "a strange wave in it on one but straight on the other leg"), and where its steps end it
        // bends to the pose the curve onto the pass was made from. The steps are a way through, not the line to
        // drive: between two places on the turn the direct curve is driven instead wherever the rig fits on it and
        // it costs no more and turns no further than what it stands for. From each place the furthest is tried
        // first, then half as far, and so on. A line straightened is asked all the rules again (a trailed tool is
        // elsewhere on it than the search had it), and is straightened once more while that shortens it; one that
        // fails a rule is not driven, and the line before it is.
        if (chain.Count > 0)
        {
            var straight = new List<(double X, double Y, double Th)>();
            var scratch = new List<(double X, double Y, double Th)>();
            var priced = new List<double>(); var turned = new List<double>();
            for (int round = 0; round < StraightenRounds; round++)
            {
                if (!Straighten() || !Drivable()) break;
                (line, straight) = (straight, line);
            }

            // The line straightened, in straight: false when no part of it was.
            bool Straighten()
            {
                int every = Math.Max(1, (int)Math.Round(ds / PointSpacing)), last = line.Count - 1;
                priced.Clear(); turned.Clear(); priced.Add(0); turned.Add(0);
                for (int i = 1; i <= last; i++)
                {
                    priced.Add(priced[i - 1] + Math.Sqrt(Sq(line[i].X - line[i - 1].X) + Sq(line[i].Y - line[i - 1].Y)) * Rate(line[i].X, line[i].Y));
                    turned.Add(turned[i - 1] + Math.Abs(Math.IEEERemainder(line[i].Th - line[i - 1].Th, 2 * Math.PI)));
                }
                straight.Clear(); straight.Add(line[0]);
                bool any = false;
                for (int i = 0; i < last;)
                {
                    int took = 0;
                    for (int span = last - i; span >= 2 * every && took == 0; span = span / 2 / every * every)
                        if (Shortcut(line[i], line[i + span], priced[i + span] - priced[i], turned[i + span] - turned[i])) took = span;
                    if (took > 0) { straight.AddRange(scratch); any = true; }
                    else { took = Math.Min(every, last - i); for (int j = 1; j <= took; j++) straight.Add(line[i + j]); }
                    i += took;
                }
                return any;
            }
            // The shortest direct curve from one pose to another that the rig fits on, costing no more and turning
            // no further than what it stands for (and shorter by a centimetre or turning less: a line drawn again
            // as it is, is no gain). Left in scratch.
            bool Shortcut((double X, double Y, double Th) a, (double X, double Y, double Th) b, double costs, double turns)
            {
                Span<DubinsCurve.Parts> kinds = stackalloc DubinsCurve.Parts[DubinsCurve.Kinds];
                int n = 0;
                for (int kind = 0; kind < DubinsCurve.Kinds; kind++)
                    if (DubinsCurve.TryMake((DubinsCurve.Kind)kind, a.X, a.Y, a.Th, b.X, b.Y, b.Th, r, out var parts) && parts.Turning <= turns + 1e-9
                        && parts.Radii * r <= costs + 1e-6 && (parts.Radii * r <= costs - 0.01 || parts.Turning <= turns - 1e-3))
                    {
                        int at = n++;
                        for (; at > 0 && kinds[at - 1].Radii > parts.Radii; at--) kinds[at] = kinds[at - 1];
                        kinds[at] = parts;
                    }
                for (int ki = 0; ki < n; ki++)
                {
                    scratch.Clear();
                    if (!DubinsCurve.Walk(kinds[ki], a.X, a.Y, a.Th, b.X, b.Y, b.Th, r, PointSpacing, scratch)) continue;
                    double cost = 0, px = a.X, py = a.Y, pth = a.Th; bool ok = true;
                    var rig = _rig.Start(Pose(a.X, a.Y, a.Th));
                    foreach (var q in scratch)
                    {
                        var was = rig;
                        rig = _rig.Step(rig, Pose(q.X, q.Y, q.Th));
                        cost += Math.Sqrt(Sq(q.X - px) + Sq(q.Y - py)) * Rate(q.X, q.Y);
                        if (cost > costs + 1e-6 || !Fits(px, py, pth, was, q.X, q.Y, q.Th, rig)) { ok = false; break; }
                        px = q.X; py = q.Y; pth = q.Th;
                    }
                    if (ok) return true;
                }
                return false;
            }
            // The rig fits all the way along the line straightened, it lands on the stretch, and it is a turn a
            // driver makes.
            bool Drivable()
            {
                var rig = leaves.Rig; double th = leaves.Th, lo = leaves.Th, hi = leaves.Th;
                for (int i = 1; i < straight.Count; i++)
                {
                    var p = straight[i - 1]; var q = straight[i];
                    var was = rig;
                    rig = _rig.Step(rig, Pose(q.X, q.Y, q.Th));
                    if (!Fits(p.X, p.Y, p.Th, was, q.X, q.Y, q.Th, rig)) return false;
                    th += Math.IEEERemainder(q.Th - th, 2 * Math.PI);
                    lo = Math.Min(lo, th); hi = Math.Max(hi, th);
                }
                if (JoinsBefore(straight, bestLanding.S) || Swings(leaves.Th, lo, hi)) return false;
                if (_in.Search.Curls) return true;
                int every = Math.Max(1, (int)Math.Round(ds / PointSpacing));
                turnLine.Clear();
                for (int i = 0; i < straight.Count; i++) if (i % every == 0 || i == straight.Count - 1) turnLine.Add(straight[i]);
                return !Curls(leaves.S, bestLanding);
            }
        }

        return Finish(line, leaves.S, bestLanding, poses, bestAt, stop, held);

        // A direct curve may begin with a straight run along the pass (its first bend of no length, or of a degree):
        // the turn leaves the pass where that run ends, and the pass is worked to there. On the pass as JoinsBefore
        // has it; the bend that leaves the pass is the turn's from its first point.
        (TurnAnswer, bool) Finish(List<(double X, double Y, double Th)> line, double leftAt, in Landing landed, int poses, int foundAt, SearchStop stop, bool held)
        {
            int lead = 0; double leavesAt = leftAt, run = 0;
            var runTo = new List<double> { leftAt };
            while (lead + 1 < line.Count)
            {
                var q = line[lead + 1];
                double along = run + Math.Sqrt(Sq(q.X - line[lead].X) + Sq(q.Y - line[lead].Y)), s = leftAt + dir * along;
                if ((end1 - s) * dir < 0) break;
                var on = On1(s);
                if (Sq(q.X - on.X) + Sq(q.Y - on.Y) > OnPassLine * OnPassLine || Math.Abs(Math.IEEERemainder(q.Th - on.Th, 2 * Math.PI)) > AlongPassLine) break;
                lead++; run = along; runTo.Add(s);
            }
            while (lead > 0 && Math.Abs(line[lead].Th - line[lead - 1].Th) > 1e-9) lead--;
            leavesAt = runTo[lead];
            var path = new List<Vec3>(line.Count - lead);
            double length = 0;
            for (int i = lead; i < line.Count; i++)
            {
                if (i > lead) length += Math.Sqrt(Sq(line[i].X - line[i - 1].X) + Sq(line[i].Y - line[i - 1].Y));
                path.Add(Pose(line[i].X, line[i].Y, line[i].Th));
            }
            return (new TurnAnswer(path, null, to.Id, leavesAt, landed.S, length, plain, new SearchReport(poses, foundAt, landings.Count, stop)), held);
        }
    }

    private static double Sq(double v) => v * v;

    // Two pieces of line cross: each has the other's ends on either side of it (touching is not crossing).
    private static bool Crosses((double X, double Y, double Th) a, (double X, double Y, double Th) b, (double X, double Y, double Th) c, (double X, double Y, double Th) d)
    {
        static double Side((double X, double Y, double Th) p, (double X, double Y, double Th) q, (double X, double Y, double Th) at) => (q.X - p.X) * (at.Y - p.Y) - (q.Y - p.Y) * (at.X - p.X);
        return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
    }
}
