// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// Which stretch comes next (Plans/UTURN_PLANNER_BUILD_PLAN.md, step 1.7): the order the passes
/// are worked in, one turn ahead, over a table whose passes may be in pieces.
/// <para><b>It keeps nothing.</b> The answer comes from the stretch the tractor is on, the way it
/// drives, the mode, the side the work goes and the stretches worked so far. So after a refused
/// turn, a turn by hand or a drive to another part of the field the order goes on from wherever
/// the tractor is, with what is still to work: there is no pattern to lose.</para>
/// <para><b>The answer is a list</b>, the mode's choice first. A refused turn is not the end: the
/// caller asks for a turn onto each in order and takes the first there is.
/// <list type="bullet">
/// <item>A stretch that ends at an obstacle with more of its pass beyond is followed by the rest
/// of that pass, the same way, in every mode: the tractor drives round the obstacle.</item>
/// <item><see cref="TurnOrder.Normal"/>: the pass the rows skipped plus one over, on the side the
/// work goes, then the ones after it at the same step, then those on the other side. Never a
/// pass the skip leaves out. The side is the caller's: the drive takes it from the first turn or the
/// operator's arrow, and then from each turn it drives (<c>PlannedDrive.SideFollows</c>), so an order
/// that has turned back goes on that way.</item>
/// <item><see cref="TurnOrder.Alternate"/>: out by the step, back by one less to fill in, as
/// AgOpenGPS (with a step of 2: 0, 2, 1, 3, 5, 4, 6). Read from what is worked: the pass one less
/// than the step behind is next when it is unworked and lies between worked passes; otherwise
/// the pass a step ahead. Then every pass on the side the work goes, nearest first.</item>
/// <item><see cref="TurnOrder.Snake"/>: every step-th pass out, and the ones between on the way
/// back (0, 2, 4, 6, 8, 7, 5, 3, 1): a step on the way the work goes, or the other way, while
/// that pass is unworked; otherwise the nearest pass unworked. Never onto a worked stretch.</item>
/// </list></para>
/// <para><b>On a pass in pieces</b> the stretches not yet worked are offered nearest first, each
/// driven the way that begins nearer the tractor (back the other way, unless the far end is
/// much the nearer, or the only end with the landing room). A stretch further off than it is long
/// is not offered: the turn would be longer than the ground it opens. A stretch with the landing
/// room at neither end (a pocket between two obstacles) has no turn onto it: rounding an obstacle
/// it is passed over for the stretch beyond, and such stretches come last in the answer, after
/// every pass that can be landed on, for their reason. A stretch with nothing of it in the work
/// area is in the headland: offered while ground is left to work, and once none is, not ground
/// left (#1145).</para>
/// <para><b>Thread.</b> Nothing changes once made; the answers are lookups over the table.</para>
/// </summary>
internal sealed class PassOrder
{
    // No more stretches than this in one answer, from no more passes than this.
    private const int MostCandidates = 8, MostPasses = 5;

    private readonly PassTable _table;
    private readonly PlannerInputs _in;
    private readonly IReadOnlySet<StretchId> _noWork;

    /// <param name="noWork">The stretches with nothing of them in the work area: in the headland, worked by the
    /// passes round the field, not by these. Offered as any other while there is ground left to work (driven, such
    /// a pass is the way to pieces that are otherwise too far off: J14, Baetas); once there is none, they are not
    /// ground left and the field is done (#1145: at the end of a field the passes along the side fence were
    /// searched across the field until the time ran out).</param>
    public PassOrder(PassTable table, IReadOnlySet<StretchId>? noWork = null)
    {
        _table = table;
        _in = table.Inputs;
        _noWork = noWork ?? new HashSet<StretchId>();
    }

    /// <summary>How many passes on from one to the next in a mode: the rows skipped and one; the
    /// alternate and the snake skip at least one row.</summary>
    public static int Step(TurnMode mode) =>
        mode.Order == TurnOrder.Normal ? Math.Max(0, mode.SkipRows) + 1 : Math.Max(2, mode.SkipRows + 1);

    private Stretch? Find(StretchId id)
    {
        var all = _table.Stretches(id.Pass);
        return id.Index >= 0 && id.Index < all.Count ? all[id.Index] : null;
    }

    private bool Unworked(int pass, IReadOnlySet<StretchId> worked)
    {
        foreach (var st in _table.Stretches(pass))
            if (st.Low.Cause != EndCause.NoEnd && !IsWorked(st, worked)) return true;
        return false;
    }

    /// <summary>Whether a stretch is worked: itself, or (with a tool to one side, where a pass has stretches
    /// for one way only) the stretches of the other way that lie over more than half of it.</summary>
    private bool IsWorked(Stretch st, IReadOnlySet<StretchId> worked)
    {
        if (worked.Contains(st.Id)) return true;
        double covered = 0;
        foreach (var other in _table.Stretches(st.Id.Pass))
            if ((other.Only != null || st.Only != null) && other.Id != st.Id && worked.Contains(other.Id))
                covered += Math.Max(0, Math.Min(other.To, st.To) - Math.Max(other.From, st.From));
        return covered > st.Length / 2;
    }

    /// <summary>Whether any stretch with ground in the work area is not yet worked.</summary>
    private bool WorkLeft(IReadOnlySet<StretchId> worked)
    {
        if (_table.PassRange is not { } range) return false;
        for (int pass = range.Lowest; pass <= range.Highest; pass++)
            foreach (var st in _table.Stretches(pass))
                if (st.Low.Cause != EndCause.NoEnd && !_noWork.Contains(st.Id) && !IsWorked(st, worked)) return true;
        return false;
    }

    /// <summary>The next stretch of the same pass the way it is driven, of those that may be driven that way.</summary>
    private Stretch? Beyond(Stretch from, Along way)
    {
        Stretch? next = null;
        foreach (var st in _table.Stretches(from.Id.Pass))
        {
            if (st.Id == from.Id || !st.Allows(way) || (st.Entry(way) - from.Exit(way)) * (int)way < 0) continue;
            if (next == null || (st.Entry(way) - next.Entry(way)) * (int)way < 0) next = st;
        }
        return next;
    }

    // ── Which stretch next ──────────────────────────────────────────────────────────────────────

    public NextAnswer Next(StretchId fromId, Along way, TurnMode mode, DriveState drive)
    {
        if (Find(fromId) is not { } from || _table.PassRange is not { } range)
            return new NextAnswer(Array.Empty<NextStretch>(), OrderEnd.NoPassThatWay);
        var exit = _table.PointOn(fromId.Pass, from.Exit(way), way);
        var list = new List<NextStretch>();
        // With no ground left to work, the stretches in the headland are not offered: they count as worked.
        if (_noWork.Count > 0 && !WorkLeft(drive.Worked))
            drive = drive with { Worked = new HashSet<StretchId>(drive.Worked.Concat(_noWork)) };

        // Round the obstacle: the rest of this pass, the same way.
        // A pocket between two obstacles too short to land on is passed over: the stretch beyond it is next.
        if (from.EndAhead(way).Cause == EndCause.Obstacle)
            for (var beyond = Beyond(from, way); beyond != null && list.Count < 2; beyond = Beyond(beyond, way))
                if (!IsWorked(beyond, drive.Worked) && beyond.CanBeLandedOn(way, from, way))
                    list.Add(new NextStretch(beyond.Id, way));

        // The stretches no turn may land on come after all the others: asked for, each is refused at once, and
        // the reason is the operator's when nothing else has a turn.
        var noLanding = new List<NextStretch>();
        int passes = 0;
        foreach (int pass in Passes(fromId.Pass, mode, drive, range))
        {
            if (list.Count >= MostCandidates || passes >= MostPasses) break;
            if (AddStretches(list, noLanding, pass, from, way, exit, drive.Worked)) passes++;
        }
        list.AddRange(noLanding);
        if (list.Count > MostCandidates) list.RemoveRange(MostCandidates, list.Count - MostCandidates);
        if (list.Count > 0) return new NextAnswer(list);

        // Nothing to offer: the field is done. What may be left is pieces of a pass further off than they are
        // long, or another stretch of this pass; the operator is not told of them (the maintainer, 2026-12-12:
        // the planner ends as it always does, talk of little pieces only confuses).
        return new NextAnswer(Array.Empty<NextStretch>(), OrderEnd.FieldDone);
    }

    /// <summary>The passes with something unworked, in the mode's order from pass <paramref name="p"/>.</summary>
    private IEnumerable<int> Passes(int p, TurnMode mode, DriveState drive, (int Lowest, int Highest) range)
    {
        int a = drive.Across < 0 ? -1 : 1, step = Step(mode);
        bool In(int k) => k >= range.Lowest && k <= range.Highest;
        bool Open(int k) => k != p && In(k) && Unworked(k, drive.Worked);
        var given = new HashSet<int>();

        switch (mode.Order)
        {
            case TurnOrder.Normal:
            {
                for (int k = p + a * step; In(k); k += a * step)
                    if (Open(k)) yield return k;
                for (int k = p - a * step; In(k); k -= a * step)
                    if (Open(k)) yield return k;
                yield break;
            }
            case TurnOrder.Alternate:
            {
                // Back to fill in: one less than the step behind, when it was passed over (worked ground lies beyond it).
                int back = p - a * (step - 1);
                if (Open(back) && WorkedBeyond(back, -a, drive.Worked, range) && given.Add(back)) yield return back;
                if (Open(p + a * step) && given.Add(p + a * step)) yield return p + a * step;
                for (int k = p + a; In(k); k += a)
                    if (Open(k) && given.Add(k)) yield return k;
                for (int k = p - a; In(k); k -= a)
                    if (Open(k) && given.Add(k)) yield return k;
                yield break;
            }
            default:
            {
                // On along the lane, out or back; then the nearest pass unworked, the side the work goes first.
                if (Open(p + a * step) && given.Add(p + a * step)) yield return p + a * step;
                else if (Open(p - a * step) && given.Add(p - a * step)) yield return p - a * step;
                for (int d = 1; In(p + d) || In(p - d); d++)
                {
                    if (Open(p + a * d) && given.Add(p + a * d)) yield return p + a * d;
                    if (Open(p - a * d) && given.Add(p - a * d)) yield return p - a * d;
                }
                yield break;
            }
        }
    }

    private bool WorkedBeyond(int pass, int direction, IReadOnlySet<StretchId> worked, (int Lowest, int Highest) range)
    {
        for (int k = pass + direction; k >= range.Lowest && k <= range.Highest; k += direction)
            foreach (var st in _table.Stretches(k))
                if (worked.Contains(st.Id)) return true;
        return false;
    }

    /// <summary>The unworked stretches of a pass, nearest first, each the way that begins nearer.</summary>
    private bool AddStretches(List<NextStretch> list, List<NextStretch> noLanding, int pass, Stretch from, Along way, Vec3 exit, IReadOnlySet<StretchId> worked)
    {
        var back = way == Along.WithTrack ? Along.AgainstTrack : Along.WithTrack;
        double across = Math.Abs(_in.PassOffset(pass) - _in.PassOffset(from.Id.Pass));
        var found = new List<(double Far, bool CanLand, NextStretch Next)>();
        foreach (var st in _table.Stretches(pass))
        {
            if (st.Low.Cause == EndCause.NoEnd || IsWorked(st, worked)) continue;
            double toBack = GeometryMath.Distance(exit, _table.PointOn(pass, st.Entry(back), back));
            double toSame = GeometryMath.Distance(exit, _table.PointOn(pass, st.Entry(way), way));
            // Driven back the other way, unless its far end is nearer by more than a turn is wide, or is the
            // only end with the room to land.
            bool canBack = st.Allows(back) && st.CanBeLandedOn(back, from, way), canSame = st.Allows(way) && st.CanBeLandedOn(way, from, way);
            bool same = st.Only is { } only ? only == way : canBack == canSame ? toSame < toBack - 2 * _in.Settings.Radius : canSame;
            double d = same ? toSame : toBack;
            // Further off than it is long: the turn would be longer than the ground it opens.
            if (d - across <= st.Length) found.Add((d, canBack || canSame, new NextStretch(st.Id, same ? way : back)));
            // The same way is a step sideways round an obstacle, and may have no room where a U-turn onto the stretch
            // has: driven back, it is offered too, after (the job harness, J6: the U-turn was never asked, and the
            // operator was told to take over).
            if (same && st.Only == null && canBack && toBack - across <= st.Length)
                found.Add((toBack, true, new NextStretch(st.Id, back)));
        }
        found.Sort(static (x, y) => x.Far != y.Far ? x.Far.CompareTo(y.Far) : x.Next.Stretch.Index.CompareTo(y.Next.Stretch.Index));
        bool any = false;
        foreach (var f in found)
        {
            if (f.CanLand) { list.Add(f.Next); any = true; }
            else noLanding.Add(f.Next);
        }
        return any;
    }

    // ── The first turn's side ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// The side the first turn goes: where there is ground to work. Each side's ground is the
    /// metres of the mode's next pass on that side, on its stretch nearest the end ahead, that lie
    /// in the work area (the whole stretch with no work area). A side counts with the landing
    /// room or more; with both, the one with more of the field on it; with neither, the one with
    /// more ground, or more of the field. 0 only when the field has no other pass.
    /// </summary>
    public FirstSide FirstTurnSide(StretchId on, Along way, TurnMode mode)
    {
        if (Find(on) is not { } from || _table.PassRange is not { } range) return new FirstSide(0, 0, 0);
        var exit = _table.PointOn(on.Pass, from.Exit(way), way);
        int step = Step(mode);
        double higher = Ground(on.Pass + step, exit), lower = Ground(on.Pass - step, exit);
        double room = _in.Settings.LandingRoom;
        int moreField = range.Highest - on.Pass >= on.Pass - range.Lowest ? 1 : -1;
        int across = higher >= room && lower >= room ? moreField
            : higher >= room ? 1 : lower >= room ? -1
            // Neither has the landing room on that pass (a corner, a sliver): what ground there is, or where the field is.
            : higher > lower ? 1 : lower > higher ? -1
            : range.Highest > range.Lowest ? moreField : 0;
        return new FirstSide(across, higher, lower);
    }

    private double Ground(int pass, Vec3 exit)
    {
        Stretch? nearest = null; double best = double.MaxValue;
        foreach (var st in _table.Stretches(pass))
        {
            if (st.Low.Cause == EndCause.NoEnd) continue;
            double d = Math.Min(GeometryMath.Distance(exit, _table.PointOn(pass, st.From, Along.WithTrack)),
                                GeometryMath.Distance(exit, _table.PointOn(pass, st.To, Along.WithTrack)));
            if (d < best) { best = d; nearest = st; }
        }
        if (nearest == null) return 0;
        if (_in.Field.WorkArea is not { Count: >= 3 } work) return nearest.Length;
        double metres = 0;
        for (double s = nearest.From + 0.5; s < nearest.To; s += 1)
        {
            var p = _table.PointOn(pass, s, Along.WithTrack);
            if (GeometryMath.IsPointInPolygon(work, p)) metres += 1;
        }
        return metres;
    }
}
