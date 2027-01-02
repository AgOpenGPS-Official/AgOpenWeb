// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;

namespace AgOpenWeb.Services.Tram;

/// <summary>
/// The lines beside a curve that its tram lines are made of, as AgOpenGPS's CABCurve.BuildTram: a point the offset
/// puts nearer any part of the curve than the offset itself is left out. With every point kept a line ran back and
/// forth at each bend, further the more passes in, and across parts of the field with no tram line (#1364). The curve
/// runs on straight past its ends, as its passes do.
/// A field's tram lines are hundreds of offsets of one curve, up to a field's width out, where the search the passes
/// use (<see cref="CurveProcessing.CurvePass"/>) looks at every point of the curve for each: this one
/// passes over the parts of the curve that are out of reach. Made for one generation, on the thread that runs it; holds nothing shared.
/// </summary>
internal sealed class CurveOffsets
{
    private const double Spacing = 2.0;
    private const double Tolerance = 0.01;    // how much nearer the curve than the offset a point may be (m)
    private const double GapTolerance = 0.5;  // and a straight across points left out

    private readonly List<Vec3> _points;
    private const int Block = 16;
    private readonly (double E, double N, double Radius)[] _blocks; // a circle round each 16 points
    private readonly double[] _heading;       // of the stretch from each point to the next
    private readonly bool _closed;
    private readonly double _reach = double.MaxValue;

    public CurveOffsets(Models.Track.Track curve, List<Vec3>? fence)
    {
        _closed = curve.IsClosed;
        var line = _closed ? curve.Points : CurveProcessing.ExtendCurveEnds(curve.Points, CurveProcessing.DefaultExtension, Spacing);

        _points = new List<Vec3>(line.Count) { line[0] };
        for (int i = 1; i < line.Count; i++)
        {
            Vec3 a = _points[^1], b = line[i];
            double length = Distance(a, b);
            if (length < 1e-6) continue;
            // A bare stretch gets points: the distance test sees the points only.
            int steps = (int)Math.Ceiling(length / (Spacing * 1.5));
            for (int k = 1; k < steps; k++)
                _points.Add(new Vec3(a.Easting + (b.Easting - a.Easting) * k / steps, a.Northing + (b.Northing - a.Northing) * k / steps, 0));
            _points.Add(b);
        }

        int n = _points.Count;
        _heading = new double[n];
        for (int i = 0; i + 1 < n; i++)
            _heading[i] = Math.Atan2(_points[i + 1].Easting - _points[i].Easting, _points[i + 1].Northing - _points[i].Northing);
        if (n > 1) _heading[n - 1] = _closed ? _heading[0] : _heading[n - 2];

        _blocks = new (double, double, double)[(n + Block - 1) / Block];
        for (int b = 0; b < _blocks.Length; b++)
        {
            int start = b * Block, end = Math.Min(start + Block, n);
            var middle = _points[(start + end) / 2];
            double radius = 0;
            for (int i = start; i < end; i++) radius = Math.Max(radius, Distance(middle, _points[i]));
            _blocks[b] = (middle.Easting, middle.Northing, radius);
        }

        // No part of the field is further from the curve than its furthest corner is from any one point of it.
        if (fence is { Count: >= 3 })
            for (int i = 0; i < n; i += 10)
            {
                double furthest = 0;
                foreach (var corner in fence) furthest = Math.Max(furthest, Distance(_points[i], corner));
                _reach = Math.Min(_reach, furthest);
            }
    }

    /// <summary>The line <paramref name="offset"/> metres to the right of the curve (negative: left), in the pieces
    /// the bends leave of it; none where it is out of the field's reach.</summary>
    public List<List<Vec2>> At(double offset)
    {
        var pieces = new List<List<Vec2>>();
        double away = Math.Abs(offset);
        if (_points.Count < 2 || away > _reach + 1) return pieces;

        var piece = new List<Vec2>();
        bool gap = false;
        for (int i = 0; i < _points.Count; i++)
        {
            double after = _heading[i];
            double before = i > 0 ? _heading[i - 1] : _closed ? _heading[_points.Count - 2] : after;
            double turn = Math.IEEERemainder(after - before, 2 * Math.PI); // + = a right turn
            // Round the outside of a bend; on the inside square to the heading through the point, as AgOpenGPS.
            int steps = turn * offset < 0 ? Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) * away / Spacing)) : 1;
            for (int k = 0; k < steps; k++)
            {
                double square = before + turn * (steps == 1 ? 0.5 : (double)k / (steps - 1)) + Math.PI / 2;
                var p = new Vec2(_points[i].Easting + Math.Sin(square) * offset, _points[i].Northing + Math.Cos(square) * offset);
                if (Nearer(p, away - Tolerance, i)) { gap = true; continue; }
                if (piece.Count > 0)
                {
                    double step = Distance(piece[^1], p);
                    if (step < 1 && i < _points.Count - 1) continue;
                    // Between the arms of a U the line does not fit: no straight across.
                    if (gap && !Clear(piece[^1], p, step, away - GapTolerance, i))
                    {
                        if (piece.Count > 1) pieces.Add(piece);
                        piece = new List<Vec2>();
                    }
                }
                piece.Add(p);
                gap = false;
            }
        }
        if (piece.Count > 1) pieces.Add(piece);
        return pieces;
    }

    private bool Clear(Vec2 a, Vec2 b, double length, double distance, int near)
    {
        for (double d = 1; d < length; d++)
            if (Nearer(new Vec2(a.Easting + (b.Easting - a.Easting) * d / length, a.Northing + (b.Northing - a.Northing) * d / length), distance, near))
                return false;
        return true;
    }

    // Is any point of the curve nearer than this? Whole blocks of the curve are passed over by their bounding circle;
    // the block the offset was made in is looked at first, where a bend takes most points away.
    private bool Nearer(Vec2 p, double reach, int from)
    {
        if (reach <= 0) return false;
        int own = from / Block;
        if (NearerIn(own, p, reach)) return true;
        for (int b = 0; b < _blocks.Length; b++)
            if (b != own && NearerIn(b, p, reach)) return true;
        return false;
    }

    private bool NearerIn(int block, Vec2 p, double reach)
    {
        var (e, n, radius) = _blocks[block];
        double de = p.Easting - e, dn = p.Northing - n, far = reach + radius;
        if (de * de + dn * dn >= far * far) return false;
        int end = Math.Min((block + 1) * Block, _points.Count);
        for (int i = block * Block; i < end; i++)
        {
            de = p.Easting - _points[i].Easting;
            dn = p.Northing - _points[i].Northing;
            if (de * de + dn * dn < reach * reach) return true;
        }
        return false;
    }

    private static double Distance(Vec3 a, Vec3 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));
    private static double Distance(Vec2 a, Vec2 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));
}
