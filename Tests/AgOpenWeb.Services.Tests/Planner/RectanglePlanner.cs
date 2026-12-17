// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A planner that knows one field: a rectangle with its AB line up the west fence, the passes twice
/// the radius apart, every turn a half circle onto the next pass. It is here to try the judge and
/// the plain walk on answers worked out by hand, before there is a planner to try them on; it is
/// not a planner. <see cref="Fault"/> makes its turns wrong in one known way.
/// </summary>
public sealed class RectanglePlanner : ITurnPlanner
{
    public enum Fault { None, OverTheFence, TooTight, LandsBeside, WrongLength }

    private readonly double _width, _height, _r, _d;
    private readonly Fault _fault;

    public RectanglePlanner(double width = 100, double height = 200, double radius = 6, double fromBoundary = 2,
        bool hard = false, Fault fault = Fault.None, double toolWidth = 12)
    {
        _width = width; _height = height; _r = radius; _d = fromBoundary; _fault = fault;
        Inputs = new PlannerInputs(
            new PlannerField(new List<Vec2> { new(0, 0), new(width, 0), new(width, height), new(0, height) }, hard, new List<IReadOnlyList<Vec2>>()),
            new PlannerTrack(new List<Vec3> { new(0, 20, 0), new(0, 120, 0) }),
            new PlannerRig(new ToolGeometry(ToolMount.RearFixed, toolWidth, 0, -1.0, 0, 0, 0), PassSpacing: 2 * radius),
            new TurnSettings(radius, fromBoundary, MaxTurnLength: 250));
    }

    public PlannerInputs Inputs { get; }

    private int Last => (int)Math.Floor((_width - _d - 0.5 * Inputs.Rig.PassSpacing) / Inputs.Rig.PassSpacing);
    private double X(int pass) => Inputs.PassOffset(pass);
    private bool InField(int pass) => pass >= 0 && pass <= Last && X(pass) >= _d;

    public (int Lowest, int Highest)? PassRange => (0, Last);

    public (double From, double To) WorkedPart(Stretch stretch) => (stretch.From, stretch.To);

    public IReadOnlyList<Stretch> Stretches(int pass) => InField(pass)
        ? new[] { new Stretch(new StretchId(pass, 0), _d, _height - _d, new StretchEnd(EndCause.Fence, true), new StretchEnd(EndCause.Fence, true)) }
        : Array.Empty<Stretch>();

    public Vec3 PointOn(int pass, double s, Along way) => new(X(pass), s, way == Along.WithTrack ? 0 : Math.PI);

    public Place Locate(Vec2 position, int pass, Along way)
    {
        if (!InField(pass)) return new Place(PlaceKind.NoStretch, null, position.Northing, 0, 0, null);
        double s = position.Northing, lo = _d, hi = _height - _d;
        var id = new StretchId(pass, 0);
        if (s >= lo && s <= hi) return new Place(PlaceKind.OnStretch, id, s, way == Along.WithTrack ? hi - s : s - lo, 0, EndCause.Fence);
        bool before = way == Along.WithTrack ? s < lo : s > hi;
        return before
            ? new Place(PlaceKind.BeforeStretch, id, s, hi - lo, way == Along.WithTrack ? lo - s : s - hi, EndCause.Fence)
            : new Place(PlaceKind.PastLastStretch, null, s, 0, 0, null);
    }

    public FirstSide FirstTurnSide(StretchId on, Along way, TurnMode mode)
    {
        double up = InField(on.Pass + 1) ? _height - 2 * _d : 0, down = InField(on.Pass - 1) ? _height - 2 * _d : 0;
        return new FirstSide(up > 0 ? 1 : down > 0 ? -1 : 0, up, down);
    }

    public NextAnswer Next(StretchId from, Along way, TurnMode mode, DriveState drive)
    {
        // The next pass the way the work goes; after a move by hand, the other way when that one is worked.
        foreach (int k in new[] { from.Pass + drive.Across, from.Pass - drive.Across })
            if (InField(k) && !drive.Worked.Contains(new StretchId(k, 0)))
                return new NextAnswer(new[] { new NextStretch(new StretchId(k, 0), (Along)(-(int)way)) });
        return new NextAnswer(Array.Empty<NextStretch>(), drive.Worked.Count > Last ? OrderEnd.FieldDone : OrderEnd.NoPassThatWay);
    }

    public TurnAnswer Turn(TurnRequest q, CancellationToken cancel = default)
    {
        int a = Math.Sign(q.To.Pass - q.From.Pass), w = (int)q.Way;
        if (Math.Abs(q.To.Pass - q.From.Pass) != 1 || !InField(q.To.Pass)) return TurnAnswer.Refused(new TurnRefusal(RefusalReason.PassNotInField));
        double r = _fault == Fault.TooTight ? _r / 2 : _r;
        // The half circle's top comes the U-turn distance from the fence.
        double y0 = w > 0 ? _height - _d - _r : _d + _r;
        if (_fault == Fault.OverTheFence) y0 += w * (_d + 2);
        double from = q.NotBefore ?? (w > 0 ? 0 : _height);
        if ((y0 - from) * w < 0) return TurnAnswer.Refused(new TurnRefusal(RefusalReason.TooLateToStart));
        double x0 = X(q.From.Pass), x1 = _fault == Fault.LandsBeside ? X(q.To.Pass) + a * 1.0 : X(q.To.Pass);
        var path = new List<Vec3>();
        for (double y = from; (y0 - y) * w > 0.25; y += w * 0.5) path.Add(new Vec3(x0, y, w > 0 ? 0 : Math.PI));
        // With the radius halved the two quarter circles are joined by a straight across.
        int n = (int)Math.Ceiling(Math.PI * r / 0.25);
        for (int i = 0; i <= n; i++)
        {
            double t = Math.PI * i / n, gap = t > Math.PI / 2 ? Math.Abs(x1 - x0) - 2 * r : 0;
            path.Add(new Vec3(x0 + a * (r * (1 - Math.Cos(t)) + gap), y0 + w * r * Math.Sin(t), Math.Atan2(a * Math.Sin(t), w * Math.Cos(t))));
        }
        for (double step = 0.5; step <= 4; step += 0.5) path.Add(new Vec3(x1, y0 - w * step, w > 0 ? Math.PI : 0));
        double length = Math.PI * r + Math.Abs(x1 - x0) - 2 * r;
        return new TurnAnswer(path, null, q.To, y0, y0, _fault == Fault.WrongLength ? length + 30 : length,
            TurnJudge.PlainTurnLength(_r, Inputs.Rig.PassSpacing), new SearchReport(0));
    }

    public TurnAnswer ManualTurn(ManualTurnRequest q, CancellationToken cancel = default) =>
        TurnAnswer.Refused(new TurnRefusal(RefusalReason.NoTurnFits));
}
