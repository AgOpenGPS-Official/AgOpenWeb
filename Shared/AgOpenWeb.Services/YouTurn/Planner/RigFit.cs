// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>
/// Where a trailed tool is behind the tractor: it depends on the way the tractor came, so it is
/// carried along a path from pose to pose (<see cref="RigFit.Start"/>, <see cref="RigFit.Step"/>).
/// A fixed tool needs none: it is where the tractor's heading puts it.
/// </summary>
/// <param name="PivotE">The tool's pivot (the end of its drawbar's reach), easting.</param>
/// <param name="TankE">A tow-between tank's pivot, easting.</param>
/// <param name="ToolHeading">The way the tool points, radians clockwise from north.</param>
/// <param name="TankHeading">The way a tow-between tank points.</param>
public readonly record struct RigState(double PivotE, double PivotN, double TankE, double TankN, double ToolHeading, double TankHeading);

/// <summary>The implement on the ground at one pose: the corners of its body, and the ends of the
/// line it works. With no body length the body is the working line.</summary>
public readonly record struct RigFootprint(Vec2 FrontLeft, Vec2 FrontRight, Vec2 RearLeft, Vec2 RearRight, Vec2 WorkLeft, Vec2 WorkRight);

/// <summary>
/// The rig on the allowed ground (Plans/UTURN_PLANNER_BUILD_PLAN.md, step 1.4): may the tractor be
/// at this pose, with the implement where it then is. The implement is placed as the app places it
/// (<see cref="RigGeometry"/>, and for a trailed tool the kinematics of
/// <see cref="ImplementSweptPath"/>): a fixed tool ahead of or behind the axle, a tool to one side,
/// a trailed tool and a tow-between tank swinging behind.
/// <para><b>A trailed tool is carried with the path, not covered by a shape.</b> Its place at a
/// pose depends on the poses before it, so whoever walks a path keeps a <see cref="RigState"/>
/// beside each pose and steps it on. Each pose of a turn is then asked about with the tool where
/// that very path has put it, and a turn made of poses that fit, fits.</para>
/// <para><b>The rules</b>, the ones the judge holds a turn to. In a turn the tractor keeps the
/// U-turn distance from the fence and from every obstacle; the whole implement keeps it from
/// every obstacle, and from a hard fence. Beside a soft fence the implement may reach over
/// it.</para>
/// <para><b>Thread.</b> Nothing here changes once made; a <see cref="RigState"/> is a value. Any
/// thread may ask, and no answer allocates.</para>
/// </summary>
public sealed class RigFit
{
    // An edge of the implement is looked at this often, or less often where there is room to spare.
    private const double LineStep = 0.5;

    private readonly AllowedArea _area;
    private readonly ToolGeometry _tool;
    private readonly double _fromBoundary;
    private readonly bool _hard, _trailed, _tank, _body;

    /// <summary>No part of the implement is further than this from the tractor's point.</summary>
    public double Reach { get; }

    public RigFit(PlannerInputs inputs, AllowedArea area)
    {
        _area = area;
        _tool = inputs.Rig.Tool;
        _fromBoundary = inputs.Settings.DistanceFromBoundary;
        _hard = inputs.Field.FenceIsHard;
        _tank = _tool.Mount == ToolMount.TBT;
        _trailed = _tank || _tool.Mount == ToolMount.Trailing;
        _body = _tool.Length > 0;
        Reach = Math.Abs(_tool.AttachX) + Math.Abs(_tool.Offset) + Math.Max(0, _tool.Width) / 2 + Math.Max(0, _tool.Length)
            + (_trailed ? Math.Abs(_tool.TrailingHitchLength) + Math.Abs(_tool.TrailingToolToPivotLength) : 0)
            + (_tank ? Math.Abs(_tool.TankTrailingHitchLength) : 0);
    }

    /// <summary>The tool behind a tractor that has been driving straight: where a turn begins, and
    /// where the tool is on a pass.</summary>
    public RigState Start(Vec3 pose)
    {
        if (!_trailed) return new RigState(0, 0, 0, 0, pose.Heading, pose.Heading);
        double sin = PlannerMath.Sin(pose.Heading), cos = PlannerMath.Cos(pose.Heading);
        double e = pose.Easting + sin * _tool.AttachX, n = pose.Northing + cos * _tool.AttachX;
        double tankE = e, tankN = n;
        if (_tank) { tankE = e - sin * _tool.TankTrailingHitchLength; tankN = n - cos * _tool.TankTrailingHitchLength; }
        return new RigState(tankE - sin * _tool.TrailingHitchLength, tankN - cos * _tool.TrailingHitchLength, tankE, tankN, pose.Heading, pose.Heading);
    }

    /// <summary>The tool after the tractor has moved on to <paramref name="pose"/>: each trailed
    /// part turns to point at what pulls it, as the app's own tool position does.</summary>
    public RigState Step(in RigState before, Vec3 pose)
    {
        if (!_trailed) return new RigState(0, 0, 0, 0, pose.Heading, pose.Heading);
        double e = pose.Easting + PlannerMath.Sin(pose.Heading) * _tool.AttachX, n = pose.Northing + PlannerMath.Cos(pose.Heading) * _tool.AttachX;
        double tankHeading = pose.Heading, tankE = e, tankN = n;
        if (_tank)
        {
            tankHeading = Towards(before.TankE, before.TankN, e, n, pose.Heading);
            tankE = e - PlannerMath.Sin(tankHeading) * _tool.TankTrailingHitchLength;
            tankN = n - PlannerMath.Cos(tankHeading) * _tool.TankTrailingHitchLength;
        }
        double toolHeading = Towards(before.PivotE, before.PivotN, tankE, tankN, tankHeading);
        return new RigState(tankE - PlannerMath.Sin(toolHeading) * _tool.TrailingHitchLength, tankN - PlannerMath.Cos(toolHeading) * _tool.TrailingHitchLength,
            tankE, tankN, toolHeading, tankHeading);
    }

    private static double Towards(double fromE, double fromN, double toE, double toN, double otherwise)
    {
        double de = toE - fromE, dn = toN - fromN;
        return Math.Abs(de) < 1e-9 && Math.Abs(dn) < 1e-9 ? otherwise : PlannerMath.Atan2(de, dn);
    }

    /// <summary>The implement on the ground with the tractor at <paramref name="pose"/>.</summary>
    public RigFootprint Footprint(Vec3 pose, in RigState state)
    {
        double heading = _trailed ? state.ToolHeading : pose.Heading;
        double sin = PlannerMath.Sin(heading), cos = PlannerMath.Cos(heading);
        // What the body hangs on, and the middle of the line it works.
        double atE, atN, workE, workN;
        if (_trailed)
        {
            atE = state.PivotE; atN = state.PivotN;
            workE = atE - sin * _tool.TrailingToolToPivotLength; workN = atN - cos * _tool.TrailingToolToPivotLength;
        }
        else
        {
            atE = workE = pose.Easting + PlannerMath.Sin(pose.Heading) * _tool.AttachX;
            atN = workN = pose.Northing + PlannerMath.Cos(pose.Heading) * _tool.AttachX;
        }
        // A metre to the tool's right is (cos, -sin).
        double sideE = cos * _tool.Offset, sideN = -sin * _tool.Offset, halfE = cos * _tool.Width / 2, halfN = -sin * _tool.Width / 2;
        atE += sideE; atN += sideN; workE += sideE; workN += sideN;
        double back = _tool.Mount == ToolMount.FrontFixed ? -_tool.Length : _tool.Length;
        double rearE = atE - sin * back, rearN = atN - cos * back;
        return new RigFootprint(
            new Vec2(atE - halfE, atN - halfN), new Vec2(atE + halfE, atN + halfN),
            new Vec2(rearE - halfE, rearN - halfN), new Vec2(rearE + halfE, rearN + halfN),
            new Vec2(workE - halfE, workN - halfN), new Vec2(workE + halfE, workN + halfN));
    }

    /// <summary>May the rig be at this pose in a turn: the tractor and the implement.
    /// <paramref name="give"/> is how much short of the U-turn distance a reading may be: a turn is
    /// laid out on distances read from a grid, and one that begins or lands exactly on the turn line
    /// reads a few centimetres either side of it.</summary>
    public bool FitsInTurn(Vec3 pose, in RigState state, double give = 0) =>
        TractorFitsInTurn(pose, give)
        && ImplementKeeps(pose, state, _hard ? _fromBoundary - give : double.NegativeInfinity, _fromBoundary - give);

    /// <summary>The tractor alone: the U-turn distance from the fence and from every obstacle.</summary>
    public bool TractorFitsInTurn(Vec3 pose, double give = 0) => _area.Clearance(pose.Easting, pose.Northing) >= _fromBoundary - give;

    /// <summary>
    /// Whether every edge of the implement is at least <paramref name="fromFence"/> metres inside
    /// the fence and <paramref name="fromObstacle"/> metres from every obstacle. Negative infinity
    /// for one that is not asked (a soft fence).
    /// </summary>
    public bool ImplementKeeps(Vec3 pose, in RigState state, double fromFence, double fromObstacle)
    {
        var f = Footprint(pose, state);
        if (!_body) return LineKeeps(f.WorkLeft, f.WorkRight, fromFence, fromObstacle);
        return LineKeeps(f.FrontLeft, f.FrontRight, fromFence, fromObstacle)
            && LineKeeps(f.RearLeft, f.RearRight, fromFence, fromObstacle)
            && LineKeeps(f.FrontLeft, f.RearLeft, fromFence, fromObstacle)
            && LineKeeps(f.FrontRight, f.RearRight, fromFence, fromObstacle);
    }

    /// <summary>
    /// A line looked at from end to end. Where a point has room to spare, everything within that
    /// room of it has room too, so the next look is that far on: in open ground a 21 m implement
    /// costs two or three looks, beside the fence one every half metre.
    /// </summary>
    private bool LineKeeps(Vec2 a, Vec2 b, double fromFence, double fromObstacle)
    {
        double de = b.Easting - a.Easting, dn = b.Northing - a.Northing, length = Math.Sqrt(de * de + dn * dn);
        bool fence = !double.IsNegativeInfinity(fromFence), obstacle = !double.IsNegativeInfinity(fromObstacle);
        for (double at = 0; ;)
        {
            double t = length > 0 ? at / length : 0, e = a.Easting + de * t, n = a.Northing + dn * t, spare = double.MaxValue;
            if (fence)
            {
                double d = _area.ToFence(e, n);
                if (d < fromFence) return false;
                spare = d - fromFence;
            }
            if (obstacle)
            {
                double d = _area.ToObstacle(e, n);
                if (d < fromObstacle) return false;
                spare = Math.Min(spare, d - fromObstacle);
            }
            if (at >= length) return true;
            at = Math.Min(length, at + Math.Max(LineStep, spare));
        }
    }
}
