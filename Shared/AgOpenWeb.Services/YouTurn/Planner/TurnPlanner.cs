// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// The U-turn planner (Plans/UTURN_PLANNER_BUILD_PLAN.md): the allowed area, the pass table and
/// the search made once for one <see cref="PlannerInputs"/>, and the four questions asked of them
/// (<see cref="ITurnPlanner"/>): the passes, where a stretch ends, which stretch comes next
/// (<see cref="PassOrder"/>) and a turn.
/// <para><b>A turn's path</b> is the line the tractor drives from where it leaves its pass to
/// where it joins the other: points half a metre apart (<see cref="TurnSearch.PointSpacing"/>),
/// each with the tractor's heading there, the first on the pass driven and the last on the pass
/// landed on, heading along it. It has no leg along either pass: the passes are the guidance's.
/// It may go over its own line, and the pass landed on may go over it: where passes are nearer
/// than twice the radius and the fence leaves no room to swing out, a keyhole is the only forward
/// turn there is. Whoever follows a path keeps how far along it the tractor is.</para>
/// <para><b>Thread.</b> Nothing changes once made: any thread may ask, and two at once.
/// <see cref="Make"/>, <see cref="Turn"/> and <see cref="ManualTurn"/> take time and are called
/// off the GPS cycle; the rest are lookups.</para>
/// </summary>
public sealed class TurnPlanner : ITurnPlanner
{
    private readonly AllowedArea _area;

    /// <summary>The field's distances to its fence and obstacles.</summary>
    internal AllowedArea Area => _area;
    /// <summary>The line a wide turn runs along.</summary>
    internal EdgeLine EdgeLine => _search.EdgeLine;
    internal IReadOnlyList<EdgeLine> EdgeLines => _search.EdgeLines;
    private readonly PassTable _table;
    private readonly TurnSearch _search;
    private readonly RigFit _rig;
    private readonly PassOrder _order;

    private TurnPlanner(PlannerInputs inputs, AllowedArea area)
    {
        Inputs = inputs;
        _area = area;
        _table = PassTable.Build(inputs, area);
        _search = new TurnSearch(_table);
        _rig = new RigFit(inputs, area);
        var noWork = new HashSet<StretchId>();
        _workedParts = WorkedParts(noWork);
        _order = new PassOrder(_table, noWork);
    }

    /// <summary>How far apart along a stretch its place in the work area is looked for, metres.</summary>
    public const double WorkedPartSpacing = 5.0;

    /// <summary>How far in from the edges of a pass's width the work area is looked for, metres: a pass with only a
    /// sliver of the work area along its edge (J1, Olival: 0.5 m deep beside the pass next to it, which the
    /// implement on that pass covers) has no ground of its own to work.</summary>
    private const double NoWorkEdgeMargin = 1.0;

    // The part of every stretch inside the work area, found as the planner is made (off the GPS cycle: the
    // headland's edges are walked for each point): from each end inwards to the first point inside. A stretch with
    // no point inside goes in noWork: it lies in the headland, and is not ground to work (#1145).
    private readonly Dictionary<StretchId, (double From, double To)>? _workedParts;

    private Dictionary<StretchId, (double From, double To)>? WorkedParts(HashSet<StretchId> noWork)
    {
        if (Inputs.Field.WorkArea is not { Count: >= 3 } area || PassRange is not { } range) return null;
        var parts = new Dictionary<StretchId, (double From, double To)>();
        for (int pass = range.Lowest; pass <= range.Highest; pass++)
            foreach (var s in _table.Stretches(pass))
            {
                var way = s.Only ?? Along.WithTrack;
                // The tool's line: the pass's own, which a tool to one side is beside the tractor's.
                double shift = Inputs.PassOffset(pass) - Inputs.SteerOffset(pass, way), side = way == Along.WithTrack ? 1 : -1;
                bool Inside(double at, double across = 0)
                {
                    var p = _table.PointOn(pass, at, way);
                    double o = shift + across;
                    return GeometryMath.IsPointInPolygon(area,
                        new Vec2(p.Easting + side * Math.Cos(p.Heading) * o, p.Northing - side * Math.Sin(p.Heading) * o));
                }
                int samples = (int)(s.Length / WorkedPartSpacing) + 1;
                double step = samples > 1 ? s.Length / (samples - 1) : 0;
                int i = 0, j = samples - 1;
                while (i <= j && !Inside(s.From + i * step)) i++;
                while (j > i && !Inside(s.From + j * step)) j--;
                parts[s.Id] = i > j ? (s.From, s.To) : (s.From + i * step, s.From + j * step);
                // No work on it only when no part of its width is inside either: a wide implement whose line runs in the
                // headland still covers cultivated ground with its inner half, ground no other pass covers (J11, 21 m).
                if (i > j)
                {
                    double half = Math.Max(0, Inputs.Rig.PassSpacing / 2 - NoWorkEdgeMargin);
                    bool any = false;
                    for (int k = 0; k < samples && !any; k++)
                        any = Inside(s.From + k * step, half) || Inside(s.From + k * step, -half);
                    if (!any) noWork.Add(s.Id);
                }
            }
        return parts;
    }

    /// <summary>A planner for these inputs. With the planner there was before, what the field's
    /// shape alone decides is kept where the shape has not changed (a new track, another tool or
    /// setting: the distances to the fence and the obstacles are not worked out again).</summary>
    /// <exception cref="ArgumentException">The inputs are not fit to plan in (<see cref="PlannerInputs.Fault"/>).</exception>
    public static TurnPlanner Make(PlannerInputs inputs, TurnPlanner? earlier = null) =>
        inputs.Fault() is { } fault
            ? throw new ArgumentException(fault, nameof(inputs))
            : new(inputs, AllowedArea.Build(inputs.Field, earlier?._area));

    /// <summary>What this planner was made for.</summary>
    public PlannerInputs Inputs { get; }

    // ── 1. The passes ───────────────────────────────────────────────────────────────────────────

    /// <inheritdoc cref="ITurnPlanner.PassRange"/>
    public (int Lowest, int Highest)? PassRange => _table.PassRange;

    /// <inheritdoc cref="ITurnPlanner.WorkedPart"/>
    public (double From, double To) WorkedPart(Stretch stretch) =>
        _workedParts != null && _workedParts.TryGetValue(stretch.Id, out var part) ? part : (stretch.From, stretch.To);

    /// <inheritdoc cref="ITurnPlanner.Stretches"/>
    public IReadOnlyList<Stretch> Stretches(int pass) => _table.Stretches(pass);

    /// <inheritdoc cref="ITurnPlanner.PointOn"/>
    public Vec3 PointOn(int pass, double s, Along way) => _table.PointOn(pass, s, way);

    // ── 2. Where this stretch ends ──────────────────────────────────────────────────────────────

    /// <inheritdoc cref="ITurnPlanner.Locate"/>
    public Place Locate(Vec2 position, int pass, Along way) => _table.Locate(position, pass, way);

    // ── 3. Which stretch comes next ─────────────────────────────────────────────────────────────

    /// <inheritdoc cref="ITurnPlanner.FirstTurnSide"/>
    public FirstSide FirstTurnSide(StretchId on, Along way, TurnMode mode) => _order.FirstTurnSide(on, way, mode);

    /// <inheritdoc cref="ITurnPlanner.Next"/>
    public NextAnswer Next(StretchId from, Along way, TurnMode mode, DriveState drive) => _order.Next(from, way, mode, drive);

    // ── 4. A turn ───────────────────────────────────────────────────────────────────────────────

    private Stretch? Find(StretchId id)
    {
        var all = _table.Stretches(id.Pass);
        return id.Index >= 0 && id.Index < all.Count ? all[id.Index] : null;
    }

    /// <summary>
    /// A turn from the end of one stretch onto another, or the reason there is none. The stretch driven is
    /// worked as far as the turn allows.
    /// <para>The turn is the end's: it is searched from the end back (<see cref="TurnSearch.Find"/>), with no
    /// regard to where the tractor is, so every asker is given the same turn. Only when that turn leaves the pass
    /// before <see cref="TurnRequest.NotBefore"/> (the tractor is already past where it leaves) is a turn
    /// searched that leaves at or after it. With no turn from the end there is none later either.</para>
    /// </summary>
    public TurnAnswer Turn(TurnRequest request, CancellationToken cancel = default) => Turn(request, null, cancel);

    /// <summary>
    /// <see cref="Turn(TurnRequest, CancellationToken)"/> with the end's own turn already known
    /// (<paramref name="ofTheEnd"/>: the answer with no <see cref="TurnRequest.NotBefore"/>, from
    /// <see cref="Turns"/>): it is not searched again, and only a turn that must leave later is.
    /// </summary>
    public TurnAnswer Turn(TurnRequest request, TurnAnswer? ofTheEnd, CancellationToken cancel = default)
    {
        if (Find(request.From) is not { } from || Find(request.To) is not { } to || !from.Allows(request.Way) || !to.Allows(request.LandWay))
            return TurnAnswer.Refused(new TurnRefusal(RefusalReason.PassNotInField));
        // Past the end of the stretch there is nothing to search.
        if (request.NotBefore is { } past && (from.Exit(request.Way) - past) * (int)request.Way < 0)
            return _search.Find(from, request.Way, past, to, request.LandWay, request.MaxPoses, cancel);
        bool known = ofTheEnd != null;
        ofTheEnd ??= _search.Find(from, request.Way, null, to, request.LandWay, request.MaxPoses, cancel, request.KnownLinesOnly);
        if (request.NotBefore is not { } notBefore || ofTheEnd.Path == null || (ofTheEnd.LeavesAt - notBefore) * (int)request.Way >= 0)
            return ofTheEnd;
        var later = _search.Find(from, request.Way, notBefore, to, request.LandWay, request.MaxPoses, cancel);
        return known ? later : later with { Report = later.Report with { Poses = later.Report.Poses + ofTheEnd.Report.Poses } };
    }

    /// <summary>What the end's own turn (<paramref name="ofTheEnd"/>) answers <paramref name="request"/> with and no
    /// search: itself, when it has no turn or its turn leaves at or after <see cref="TurnRequest.NotBefore"/>.
    /// Null when a search is needed (a later turn, or the tractor past the end).</summary>
    public TurnAnswer? Known(TurnRequest request, TurnAnswer ofTheEnd)
    {
        if (Find(request.From) is not { } from) return null;
        if (request.NotBefore is not { } notBefore) return ofTheEnd;
        if ((from.Exit(request.Way) - notBefore) * (int)request.Way < 0) return null;
        return ofTheEnd.Path == null || (ofTheEnd.LeavesAt - notBefore) * (int)request.Way >= 0 ? ofTheEnd : null;
    }

    /// <summary>Whether the end's own turn of <paramref name="request"/> is the one every asker is given
    /// (<see cref="TurnSearch.Settled"/>).</summary>
    public bool Settled(TurnRequest request) =>
        Find(request.From) is not { } from || Find(request.To) is not { } to || _search.Settled(from, request.Way, to, request.LandWay, request.MaxPoses);

    private TurnTable? _turns;

    /// <summary>The turns of this planner's stretch ends found so far, and the filling of the rest (<see cref="TurnTable"/>).</summary>
    public TurnTable Turns => Volatile.Read(ref _turns) ?? Interlocked.CompareExchange(ref _turns, new TurnTable(this), null) ?? _turns!;

    /// <summary>
    /// A manual turn, or the reason there is none: the operator turns here, so the turn leaves the
    /// pass <see cref="ManualTurnRequest.Ahead"/> metres ahead of the tractor and nowhere else, to
    /// the side asked for, and lands on the pass that many over, driven back the other way, beside
    /// where it left or as soon after as that pass can be landed on. The rules are every turn's:
    /// where the tractor is nearer the fence than the U-turn distance there is no manual turn.
    /// </summary>
    public TurnAnswer ManualTurn(ManualTurnRequest request, CancellationToken cancel = default)
    {
        int target = request.Pass + Math.Sign(request.Across) * Math.Max(1, request.PassesOver);
        if (!_table.HasLine(request.Pass) || _table.Stretches(target).Count == 0)
            return TurnAnswer.Refused(new TurnRefusal(RefusalReason.PassNotInField));

        var landWay = request.Way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        double tractorAt = _table.Locate(new Vec2(request.Pose.Easting, request.Pose.Northing), request.Pass, request.Way).S;
        double leaveAt = tractorAt + (int)request.Way * Math.Max(0, request.Ahead);
        var leave = _table.PointOn(request.Pass, leaveAt, request.Way);
        if (!_rig.FitsInTurn(leave, _rig.Start(leave), TurnSearch.Give))
            return TurnAnswer.Refused(new TurnRefusal(RefusalReason.NoRoomToTurnHere));

        // The stretch of the other pass beside where the turn leaves, or the next one the way it is then driven.
        var beside = _table.Locate(new Vec2(leave.Easting, leave.Northing), target, landWay);
        if (beside.Stretch is not { } id || Find(id) is not { } to)
            return TurnAnswer.Refused(new TurnRefusal(RefusalReason.NoRoomToLand, 0, Inputs.Settings.LandingRoom));
        return _search.FindFromHere(request.Pass, request.Way, leaveAt, to, landWay, beside.S, request.MaxPoses, cancel);
    }
}
