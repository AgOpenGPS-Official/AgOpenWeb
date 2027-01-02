// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models.Guidance
{
    /// <summary>
    /// Curve preprocessing utilities for guidance line preparation.
    /// Provides algorithms for spacing, interpolation, and heading calculation.
    /// </summary>
    public static class CurveProcessing
    {
        /// <summary>
        /// Full preprocessing pipeline: minimum spacing → interpolation → heading calculation
        /// </summary>
        /// <param name="points">Input curve points</param>
        /// <param name="minSpacing">Minimum distance between points (meters)</param>
        /// <param name="interpolationSpacing">Target spacing for interpolated points (meters)</param>
        /// <returns>Processed curve points with calculated headings</returns>
        public static List<Vec3> Preprocess(IReadOnlyList<Vec3> points, double minSpacing, double interpolationSpacing)
        {
            var result = EnsureMinimumSpacing(points, minSpacing);
            result = InterpolatePoints(result, interpolationSpacing);
            result = CalculateHeadings(result);
            return result;
        }

        /// <summary>
        /// Ensures minimum spacing between consecutive points by removing points that are too close.
        /// Always preserves the first and last points.
        /// </summary>
        /// <param name="points">Input points</param>
        /// <param name="minSpacing">Minimum allowed distance between points (meters)</param>
        /// <returns>Points with minimum spacing enforced</returns>
        public static List<Vec3> EnsureMinimumSpacing(IReadOnlyList<Vec3> points, double minSpacing)
        {
            if (points == null || points.Count < 2)
                return points != null ? new List<Vec3>(points) : new List<Vec3>();

            var spaced = new List<Vec3>(points.Count);
            Vec3 last = points[0];
            spaced.Add(last);

            double minSq = minSpacing * minSpacing;

            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].Easting - last.Easting;
                double dy = points[i].Northing - last.Northing;
                if ((dx * dx + dy * dy) >= minSq)
                {
                    spaced.Add(points[i]);
                    last = points[i];
                }
            }

            // Always add the original last point if it's not already there
            Vec3 final = points[points.Count - 1];
            Vec3 compare = spaced[spaced.Count - 1];
            if (GeometryMath.DistanceSquared(final, compare) > 1e-10)
                spaced.Add(final);

            return spaced;
        }

        /// <summary>
        /// Interpolates additional points between existing points at fixed spacing.
        /// Creates a smoother curve with consistent point density.
        /// </summary>
        /// <param name="points">Input points</param>
        /// <param name="spacingMeters">Target spacing between interpolated points (meters)</param>
        /// <returns>Interpolated points with consistent spacing</returns>
        public static List<Vec3> InterpolatePoints(IReadOnlyList<Vec3> points, double spacingMeters)
        {
            if (points == null || points.Count < 2)
                return points != null ? new List<Vec3>(points) : new List<Vec3>();

            var result = new List<Vec3>(points.Count * 2);

            for (int i = 0; i < points.Count - 1; i++)
            {
                Vec3 a = points[i];
                Vec3 b = points[i + 1];
                result.Add(a);

                double dx = b.Easting - a.Easting;
                double dy = b.Northing - a.Northing;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                int steps = (int)(distance / spacingMeters);
                for (int j = 1; j < steps; j++)
                {
                    double t = (double)j / steps;
                    double x = a.Easting + dx * t;
                    double y = a.Northing + dy * t;
                    result.Add(new Vec3(x, y, 0));
                }
            }

            result.Add(points[points.Count - 1]);
            return result;
        }

        /// <summary>
        /// A Catmull-Rom curve through the points, only on the segments longer than
        /// <paramref name="minLength"/> (with a point every <paramref name="step"/> metres): a line drawn
        /// through a few taps and along stretches of fence, whose fence points stay where they are.
        /// </summary>
        public static List<Vec3> SmoothLongSegments(IReadOnlyList<Vec3> points, double minLength = 2.0, double step = 1.0)
        {
            int n = points.Count;
            var result = new List<Vec3>(n);
            if (n == 0) return result;
            for (int i = 0; i + 1 < n; i++)
            {
                var p1 = points[i];
                var p2 = points[i + 1];
                result.Add(p1);
                double len = Math.Sqrt(Math.Pow(p2.Easting - p1.Easting, 2) + Math.Pow(p2.Northing - p1.Northing, 2));
                if (len <= minLength) continue;
                var p0 = i > 0 ? points[i - 1] : ExtrapolatePoint(p2, p1);
                var p3 = i + 2 < n ? points[i + 2] : ExtrapolatePoint(p1, p2);
                int steps = (int)Math.Ceiling(len / step);
                for (int k = 1; k < steps; k++)
                    result.Add(CatmullRomPoint(p0, p1, p2, p3, (double)k / steps));
            }
            result.Add(points[n - 1]);
            return result;
        }

        /// <summary>
        /// Smooths a curve using Catmull-Rom spline interpolation.
        /// Creates a smooth curve that passes through all control points.
        /// </summary>
        /// <param name="controlPoints">Control points to smooth through</param>
        /// <param name="pointsPerSegment">Number of interpolated points per segment (default 10)</param>
        /// <returns>Smoothed curve points</returns>
        public static List<Vec3> SmoothWithCatmullRom(IReadOnlyList<Vec3> controlPoints, int pointsPerSegment = 10)
        {
            if (controlPoints == null || controlPoints.Count < 2)
                return controlPoints != null ? new List<Vec3>(controlPoints) : new List<Vec3>();

            // Need at least 2 points for a curve
            if (controlPoints.Count == 2)
                return new List<Vec3>(controlPoints);

            var result = new List<Vec3>();

            // For Catmull-Rom, we need 4 points per segment (p0, p1, p2, p3)
            // The curve is drawn between p1 and p2
            // For endpoints, we extrapolate virtual points

            for (int i = 0; i < controlPoints.Count - 1; i++)
            {
                // Get the 4 control points for this segment
                Vec3 p0 = i > 0 ? controlPoints[i - 1] : ExtrapolatePoint(controlPoints[1], controlPoints[0]);
                Vec3 p1 = controlPoints[i];
                Vec3 p2 = controlPoints[i + 1];
                Vec3 p3 = i + 2 < controlPoints.Count ? controlPoints[i + 2] : ExtrapolatePoint(controlPoints[controlPoints.Count - 2], controlPoints[controlPoints.Count - 1]);

                // Add interpolated points for this segment
                for (int j = 0; j < pointsPerSegment; j++)
                {
                    double t = (double)j / pointsPerSegment;
                    var point = CatmullRomPoint(p0, p1, p2, p3, t);
                    result.Add(point);
                }
            }

            // Add the final point
            result.Add(controlPoints[controlPoints.Count - 1]);

            return result;
        }

        /// <summary>
        /// Extrapolates a virtual point beyond the endpoint for Catmull-Rom.
        /// </summary>
        private static Vec3 ExtrapolatePoint(Vec3 from, Vec3 to)
        {
            double dx = to.Easting - from.Easting;
            double dy = to.Northing - from.Northing;
            return new Vec3(to.Easting + dx, to.Northing + dy, to.Heading);
        }

        /// <summary>
        /// Calculates a point on a Catmull-Rom spline segment.
        /// </summary>
        /// <param name="p0">Control point before segment start</param>
        /// <param name="p1">Segment start point</param>
        /// <param name="p2">Segment end point</param>
        /// <param name="p3">Control point after segment end</param>
        /// <param name="t">Parameter (0 to 1)</param>
        /// <returns>Interpolated point on the curve</returns>
        private static Vec3 CatmullRomPoint(Vec3 p0, Vec3 p1, Vec3 p2, Vec3 p3, double t)
        {
            double t2 = t * t;
            double t3 = t2 * t;

            // Catmull-Rom basis functions
            double b0 = -0.5 * t3 + t2 - 0.5 * t;
            double b1 = 1.5 * t3 - 2.5 * t2 + 1.0;
            double b2 = -1.5 * t3 + 2.0 * t2 + 0.5 * t;
            double b3 = 0.5 * t3 - 0.5 * t2;

            double x = b0 * p0.Easting + b1 * p1.Easting + b2 * p2.Easting + b3 * p3.Easting;
            double y = b0 * p0.Northing + b1 * p1.Northing + b2 * p2.Northing + b3 * p3.Northing;

            return new Vec3(x, y, 0);
        }

        /// <summary>
        /// Calculates heading angles for each point based on direction to next point.
        /// Last point uses the heading from the second-to-last segment.
        /// </summary>
        /// <param name="points">Input points (modified in place)</param>
        /// <returns>Points with calculated headings</returns>
        public static List<Vec3> CalculateHeadings(List<Vec3> points)
        {
            if (points == null || points.Count < 2) return points;

            for (int i = 0; i < points.Count - 1; i++)
            {
                double dx = points[i + 1].Easting - points[i].Easting;
                double dy = points[i + 1].Northing - points[i].Northing;
                double heading = Math.Atan2(dx, dy);
                if (heading < 0) heading += GeometryMath.twoPI;

                points[i] = new Vec3(points[i].Easting, points[i].Northing, heading);
            }

            // Copy last heading from the second-to-last point
            var last = points[points.Count - 1];
            double lastHeading = points[points.Count - 2].Heading;
            points[points.Count - 1] = new Vec3(last.Easting, last.Northing, lastHeading);

            return points;
        }

        /// <summary>
        /// Computes the circular mean of heading angles.
        /// Uses vector averaging to handle the circular nature of angles correctly.
        /// </summary>
        /// <param name="points">Points with heading values</param>
        /// <returns>Average heading in radians (0 to 2π)</returns>
        public static double ComputeAverageHeading(IReadOnlyList<Vec3> points)
        {
            if (points == null || points.Count == 0) return 0;

            double cx = 0, sy = 0;
            for (int i = 0; i < points.Count; i++)
            {
                cx += Math.Cos(points[i].Heading);
                sy += Math.Sin(points[i].Heading);
            }
            cx /= points.Count;
            sy /= points.Count;

            double avg = Math.Atan2(sy, cx);
            if (avg < 0) avg += GeometryMath.twoPI;
            return avg;
        }

        /// <summary>
        /// Creates a clean offset curve by offsetting points and removing self-intersections.
        /// Use this instead of manually offsetting and calling CalculateHeadings.
        /// </summary>
        /// <param name="originalPoints">Original curve points with headings</param>
        /// <param name="offsetDistance">Perpendicular offset distance (positive = right of heading)</param>
        /// <returns>Clean offset curve without self-intersections</returns>
        public static List<Vec3> CreateOffsetCurve(IReadOnlyList<Vec3> originalPoints, double offsetDistance)
            => CreateOffsetCurveWithInfo(originalPoints, offsetDistance).Points;

        /// <summary>
        /// Pass <paramref name="distAway"/> of a curve, before its ends are extended: the one routine
        /// the line the tractor steers, the line drawn, the guidelines and the U-turn build a curve's
        /// pass with, so they can't differ (#694). The offset with the collision test
        /// (<see cref="CreateOffsetCurveWithInfo"/>), of the curve with its run-ons on where a bend takes points away
        /// (<see cref="PastBends"/>): an inner pass keeps a field's corner, as in
        /// AgOpenGPS, not rounded to the turn radius (#1264: an operator who backs into the corner
        /// works it to the corner). A pass the offset removes
        /// altogether has no points: there is no pass there, as in AgOpenGPS (CABCurve.BuildNewOffsetList),
        /// nothing to draw, steer or turn onto. On the reference itself (no offset) the curve as it is.
        /// Extend it with <see cref="ExtendPass"/>.
        /// </summary>
        public static (List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) CurvePass(
            IReadOnlyList<Vec3> reference, double distAway, bool closed = false)
            => Offset(reference, distAway, closed, pastBends: true);

        /// <summary>
        /// The reference itself (pass 0) as a pass, without copying it: its ends as they are, with
        /// its own verdict on whether they are the line's real ends (<see cref="EndsFacingEachOther"/>).
        /// </summary>
        public static (List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) ReferencePass(
            List<Vec3> reference, bool closed = false)
        {
            var (startIsEnd, endIsEnd) = closed ? (false, false) : EndsFacingEachOther(reference);
            return (reference, 0, true, true, startIsEnd, endIsEnd);
        }

        /// <summary>
        /// A pass from <see cref="CurvePass"/> run on straight past its ends (<see cref="ExtendCurveEnds"/>),
        /// but only at an end the offset kept, or where the pass goes on past a bend near the end
        /// (<see cref="PastBends"/>): where the offset removed the reference's end and all that follows,
        /// AgOpenGPS's pass (the offset of the extended reference) has no extension either, and one taken
        /// from what was left aimed a 200 m tail across the field and out of it (#694). Nor at the line's real end
        /// (the reference's ends face or meet each other across an opening, <see cref="EndsFacingEachOther"/>).
        /// </summary>
        public static List<Vec3> ExtendPass((List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) pass,
            double lengthMeters = DefaultExtension)
            => RunOn(pass.Points,
                pass.StartKept && !pass.StartIsEnd ? lengthMeters : 0,
                pass.EndKept && !pass.EndIsEnd ? lengthMeters : 0, 1.0);

        /// <summary>
        /// <see cref="ExtendPass"/> for the U-turn's own geometry: the line's real end (not extended
        /// for steering or drawing) runs on into the opening, short of where it meets the other end's
        /// run-on (halfway across a straight opening), so the turn generator sees the pass cross the
        /// opening's virtual turn line there (<c>CurveEndOpening</c>, #694). Other ends as
        /// <see cref="ExtendPass"/>.
        /// </summary>
        public static List<Vec3> ExtendPassForTurn((List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) pass,
            double lengthMeters = DefaultExtension)
        {
            if (!(pass.StartKept && pass.StartIsEnd) && !(pass.EndKept && pass.EndIsEnd))
                return ExtendPass(pass, lengthMeters);
            var (toStart, toEnd) = OpeningRunOn(pass.Points);
            return RunOn(pass.Points,
                !pass.StartKept ? 0 : pass.StartIsEnd ? toStart : lengthMeters,
                !pass.EndKept ? 0 : pass.EndIsEnd ? toEnd : lengthMeters, 1.0);
        }

        /// <summary>How far a curve's pass runs on straight past each end, as AgOpenGPS's extended reference.</summary>
        public const double DefaultExtension = 200.0;

        /// <summary>
        /// Extends a curve straight along its end tangents at both ends so it behaves like
        /// an (effectively infinite) AB line near the field edges. Without this, an offset
        /// curve stops "parallel to the end of the base track" — at the field boundary — so
        /// U-turn geometry and the displayed guidance line never reach into the turn the way
        /// a straight track does. Mirrors AgOpenGPS CABCurve.GetExtendedReferenceCurve.
        /// </summary>
        /// <param name="points">Curve points with headings (heading = atan2(dEasting, dNorthing)).</param>
        /// <param name="lengthMeters">How far to extend past each end.</param>
        /// <param name="spacing">Spacing between added extension points.</param>
        public static List<Vec3> ExtendCurveEnds(IReadOnlyList<Vec3> points,
            double lengthMeters = DefaultExtension, double spacing = 1.0)
            => ExtendCurveEnds(points, lengthMeters, lengthMeters, spacing);

        /// <summary>
        /// <see cref="ExtendCurveEnds(IReadOnlyList{Vec3}, double, double)"/> with a length for each end:
        /// <paramref name="startLength"/> before the first point, <paramref name="endLength"/> past the
        /// last; 0 leaves that end as it is. An end facing or meeting the other
        /// (<see cref="EndsFacingEachOther"/>) is the line's real end and is not extended: a boundary
        /// curve made the long way round has its ends facing each other across the part it leaves
        /// out; extended 200 m each they ran past each other, and cut 1 m short of halfway they left
        /// a 2 m hole the tractor drove into and looped back from (#694).
        /// </summary>
        public static List<Vec3> ExtendCurveEnds(IReadOnlyList<Vec3> points,
            double startLength, double endLength, double spacing)
        {
            var (startIsEnd, endIsEnd) = EndsFacingEachOther(points);
            return RunOn(points, startIsEnd ? 0 : startLength, endIsEnd ? 0 : endLength, spacing);
        }

        // The curve run on straight past its start and end by the lengths given (0: not at all).
        private static List<Vec3> RunOn(IReadOnlyList<Vec3> points,
            double startLength, double endLength, double spacing)
        {
            if (points == null || points.Count < 2 || (startLength <= 0 && endLength <= 0) || spacing <= 0)
                return points != null ? new List<Vec3>(points) : new List<Vec3>();

            // Closed loops (boundary curves / water pivots) must not be extended.
            var first = points[0];
            var last = points[points.Count - 1];
            double closeSq = (first.Easting - last.Easting) * (first.Easting - last.Easting)
                + (first.Northing - last.Northing) * (first.Northing - last.Northing);
            if (closeSq < 1.0)
                return new List<Vec3>(points);

            int startSteps = startLength > 0 ? (int)(startLength / spacing) : 0;
            int endSteps = endLength > 0 ? (int)(endLength / spacing) : 0;
            var extended = new List<Vec3>(points.Count + startSteps + endSteps);

            // Extend along a SMOOTHED end direction measured from point POSITIONS over a span,
            // not the single endpoint's stored heading. Recorded-curve endpoints frequently
            // carry a noisy/abrupt last-point heading; extending along it sends the straight
            // lead-in/out (and the U-turn entry/exit legs built on it) off at a wrong angle,
            // ~20° from the curve's actual direction — the operator's "tractor points 20° off
            // the entry leg and hunts" symptom.
            int span = Math.Min(5, points.Count - 1);

            // Lead-out direction: from points[N-1-span] toward points[N-1].
            var outFrom = points[points.Count - 1 - span];
            double outHead = Math.Atan2(last.Easting - outFrom.Easting, last.Northing - outFrom.Northing);
            // Lead-in direction (pointing INTO the curve): from points[span] back toward points[0].
            var inTo = points[span];
            double inHead = Math.Atan2(inTo.Easting - first.Easting, inTo.Northing - first.Northing);

            int inSteps = startSteps, outSteps = endSteps;

            // Lead-in: walk backward from the first point (opposite the into-curve direction).
            double sinH = Math.Sin(inHead), cosH = Math.Cos(inHead);
            for (int i = inSteps; i >= 1; i--)
            {
                extended.Add(new Vec3(
                    first.Easting - sinH * (i * spacing),
                    first.Northing - cosH * (i * spacing),
                    inHead));
            }

            extended.AddRange(points);

            // Lead-out: walk forward from the last point along the smoothed end direction.
            sinH = Math.Sin(outHead); cosH = Math.Cos(outHead);
            for (int i = 1; i <= outSteps; i++)
            {
                extended.Add(new Vec3(
                    last.Easting + sinH * (i * spacing),
                    last.Northing + cosH * (i * spacing),
                    outHead));
            }

            return extended;
        }

        // The offset of the curve's extension a metre past its start or end (along the direction
        // ExtendCurveEnds extends it), against the collision test of CreateOffsetCurveWithInfo.
        private static bool ExtensionClear(IReadOnlyList<Vec3> points, bool atStart, double offset, double distSqAway, PointGrid? near)
        {
            int n = points.Count;
            int span = Math.Min(5, n - 1);
            var end = atStart ? points[0] : points[n - 1];
            var from = atStart ? points[span] : points[n - 1 - span];
            // The way the pass runs there (into the curve at the start), and the way out along it.
            double head = atStart
                ? Math.Atan2(from.Easting - end.Easting, from.Northing - end.Northing)
                : Math.Atan2(end.Easting - from.Easting, end.Northing - from.Northing);
            double outward = atStart ? -1 : 1;
            double e = end.Easting + outward * Math.Sin(head) + Math.Sin(head + Math.PI / 2) * offset;
            double no = end.Northing + outward * Math.Cos(head) + Math.Cos(head + Math.PI / 2) * offset;
            return near != null ? !near.AnyCloser(points, e, no, distSqAway) : !AnyCloser(points, e, no, distSqAway);
        }

        /// <summary>
        /// Which ends of an open curve are the line's real ends, with an opening between them that
        /// the curve leaves out (#694), measured along the smoothed end direction
        /// <see cref="ExtendCurveEnds(IReadOnlyList{Vec3}, double, double, double)"/> extends it by
        /// (the start running on backwards, the end forwards):
        /// <list type="bullet">
        /// <item>an end pointing at the other end (within 30°): A and B on one side of the field,
        /// facing each other across a straight opening;</item>
        /// <item>both ends, when their run-ons meet ahead of both, at 60° or more: A and B on two
        /// sides of a corner the curve leaves out. Run on, they crossed at the corner and the
        /// passes ran past B across it. A U-shaped curve's ends, side by side or
        /// splaying, don't meet; ends converging slowly meet far off, at a narrow angle.</item>
        /// </list>
        /// Such an end gets no extension. A closed loop (ends within 1 m) has none.
        /// </summary>
        public static (bool Start, bool End) EndsFacingEachOther(IReadOnlyList<Vec3> points)
        {
            if (!EndRays(points, out var r)) return (false, false);
            bool startFaces = FacesOtherEnd(r.InE, r.InN, r.GapE, r.GapN, r.Gap);
            bool endFaces = FacesOtherEnd(r.OutE, r.OutN, -r.GapE, -r.GapN, r.Gap);
            // The run-ons meet t and u metres out; t + u is at most twice the gap when they meet at
            // 60° or more (the triangle A, B and the meeting point: (sin a + sin b) / sin c ≤ 2).
            bool meet = RunOnsMeet(r, out double t, out double u) && t + u <= 2 * r.Gap;
            return (startFaces || meet, endFaces || meet);
        }

        // An open curve's ends and the directions it runs on there (unit vectors): the start
        // backwards, the end forwards; the gap from the start to the end.
        private readonly record struct Rays(Vec3 First, Vec3 Last, double InE, double InN, double OutE, double OutN,
            double GapE, double GapN, double Gap);

        private static bool EndRays(IReadOnlyList<Vec3> points, out Rays rays)
        {
            rays = default;
            if (points == null || points.Count < 2) return false;
            var first = points[0];
            var last = points[points.Count - 1];
            double gapE = last.Easting - first.Easting, gapN = last.Northing - first.Northing;
            double gap = Math.Sqrt(gapE * gapE + gapN * gapN);
            if (gap < 1.0) return false;
            int span = Math.Min(5, points.Count - 1);
            var outFrom = points[points.Count - 1 - span];
            double outHead = Math.Atan2(last.Easting - outFrom.Easting, last.Northing - outFrom.Northing);
            var inTo = points[span];
            double inHead = Math.Atan2(inTo.Easting - first.Easting, inTo.Northing - first.Northing);
            rays = new Rays(first, last, -Math.Sin(inHead), -Math.Cos(inHead), Math.Sin(outHead), Math.Cos(outHead),
                gapE, gapN, gap);
            return true;
        }

        // Whether a pass would be run on at another angle than its curve is, by more than 0.1° (0.4 m in 200).
        private static bool RunsOnAnotherWay(IReadOnlyList<Vec3> curve, IReadOnlyList<Vec3> pass) =>
            EndRays(curve, out var c) && EndRays(pass, out var p)
            && (Math.Abs(c.InE * p.InN - c.InN * p.InE) > 0.002 || Math.Abs(c.OutE * p.OutN - c.OutN * p.OutE) > 0.002);

        // Where the run-ons cross: t metres out from the start, u from the end, both ahead.
        private static bool RunOnsMeet(Rays r, out double t, out double u)
        {
            t = u = 0;
            double den = r.InE * r.OutN - r.InN * r.OutE;
            if (Math.Abs(den) < 1e-9) return false; // parallel: side by side, or head on (FacesOtherEnd)
            // First + In·t = Last + Out·u
            t = (r.GapE * r.OutN - r.GapN * r.OutE) / den;
            u = (r.GapE * r.InN - r.GapN * r.InE) / den;
            return t > 0 && u > 0;
        }

        // How far each real end of a pass runs on into the opening for the U-turn's geometry: short
        // of where it meets the other end's run-on, or halfway across a straight opening.
        private static (double Start, double End) OpeningRunOn(IReadOnlyList<Vec3> points)
        {
            if (!EndRays(points, out var r)) return (0, 0);
            if (RunOnsMeet(r, out double t, out double u) && t + u <= 2 * r.Gap)
                return (Math.Max(0, t - 0.5), Math.Max(0, u - 0.5));
            double half = Math.Max(0, r.Gap / 2 - 0.5);
            return (half, half);
        }

        // The extension direction (de, dn) points at the other end, which lies (toE, toN) away:
        // within 30° of it, so the two extensions would meet rather than run side by side.
        private static bool FacesOtherEnd(double de, double dn, double toE, double toN, double dist)
            => dist > 1e-9 && (de * toE + dn * toN) / dist > Math.Cos(Math.PI / 6);

        // The same place (a loop's closing point repeating its first).
        private static bool SamePoint(Vec3 a, Vec3 b)
            => Math.Abs(a.Easting - b.Easting) <= 1e-6 && Math.Abs(a.Northing - b.Northing) <= 1e-6;

        /// <summary>
        /// Creates a clean offset curve and returns information about whether points were removed.
        /// Uses AgOpenGPS collision detection: if an offset point is within offset² distance
        /// of ANY original curve point, it indicates self-intersection and the point is skipped.
        /// </summary>
        /// <param name="originalPoints">Original curve points with headings</param>
        /// <param name="offsetDistance">Perpendicular offset distance (positive = right of heading)</param>
        /// <returns>The cleaned curve, the percentage of points removed due to self-intersection, and
        /// whether the pass goes on past the reference's start and end: whether the offset of the
        /// reference's straight extension there clears the same test, as in AgOpenGPS, whose pass is
        /// the offset of the extended reference (an end the offset removed gets no extension,
        /// <see cref="ExtendPass"/>; always true on a closed loop). Fewer than two points left is
        /// no curve: the list is empty, as AgOpenGPS's (CABCurve.BuildNewOffsetList), not a chord
        /// between the offset ends that ran across the field (#694).</returns>
        /// <param name="closed">The curve is a closed loop (its last point repeats the first): the
        /// offset curve is closed too, so the pass does not stop short at the seam.</param>
        public static (List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) CreateOffsetCurveWithInfo(
            IReadOnlyList<Vec3> originalPoints, double offsetDistance, bool closed = false)
            => Offset(originalPoints, offsetDistance, closed, pastBends: false);

        // The offset of a curve. `pastBends`: it is a pass, which a bend takes points from and which goes on past it
        // (PastBends); a line moved sideways to be saved (a driven curve, a reference line nudged) does not.
        private static (List<Vec3> Points, double PercentRemoved, bool StartKept, bool EndKept, bool StartIsEnd, bool EndIsEnd) Offset(
            IReadOnlyList<Vec3> originalPoints, double offsetDistance, bool closed, bool pastBends)
        {
            WorkCounters.OffsetCurvePoints += originalPoints?.Count ?? 0;
            if (originalPoints == null || originalPoints.Count < 2)
                return (originalPoints != null ? new List<Vec3>(originalPoints) : new List<Vec3>(), 0, true, true, false, false);

            // Whether the reference's ends are the line's real ends (they face or meet each other
            // across an opening) is the track's, decided once on the reference: every pass has the
            // same ends. Judged on each pass instead, the inner passes of a curve whose ends meet
            // round a corner came out differently and ran on across the opening (#694).
            var (startIsEnd, endIsEnd) = closed ? (false, false) : EndsFacingEachOther(originalPoints);

            if (Math.Abs(offsetDistance) < 0.01)
                return (new List<Vec3>(originalPoints), 0, true, true, startIsEnd, endIsEnd);

            // AgOpenGPS collision detection threshold: offset² - small margin
            // If offset point is closer than this to ANY original point, it's a self-intersection
            double distSqAway = (offsetDistance * offsetDistance) - 0.01;
            int refCount = originalPoints.Count;
            // A long curve (a boundary with a point every metre) is bucketed once, so the test
            // looks only at the points near each offset point instead of all of them.
            var near = refCount > NearGridMinPoints ? new PointGrid(originalPoints, Math.Abs(offsetDistance)) : null;

            var offsetPoints = OffsetPoints(originalPoints, offsetDistance, closed, distSqAway, near, null,
                out int skippedCount);

            // Does the pass go on past each end? AgOpenGPS offsets the reference with its straight
            // extensions on (CABCurve.GetExtendedReferenceCurve): there is a tail at an end when the
            // offset of the extension just past it clears the collision test, and none where the
            // offset removed the pass's end (#694). The point is on the line ExtendCurveEnds draws.
            bool startKept = closed || ExtensionClear(originalPoints, atStart: true, offsetDistance, distSqAway, near);
            bool endKept = closed || ExtensionClear(originalPoints, atStart: false, offsetDistance, distSqAway, near);

            // A bend takes points of the pass away: the pass is what the offset of the curve with its run-ons on leaves,
            // as AgOpenGPS's, not what the curve's own leaves. Where nothing is left there is no pass: the curve's own
            // leaves a few points beside a bend that lie across the passes that do go round it.
            // So it is where the curve bends right up to its end: the pass's last points lie closer together there, and run on
            // along their own way it drifted from the curve's run-on (2 m in 200), or it was not run on at all.
            if (pastBends && !closed && (skippedCount > 0 || !startKept || !endKept || RunsOnAnotherWay(originalPoints, offsetPoints)) && !(startIsEnd && endIsEnd)
                && PastBends(originalPoints, offsetDistance, distSqAway, startIsEnd, endIsEnd) is { } past)
            {
                offsetPoints = past.Points;
                if (!startIsEnd) startKept = past.Start;
                if (!endIsEnd) endKept = past.End;
            }

            // Fewer than two points left: no pass here (AgOpenGPS draws and steers nothing). A chord
            // between the offset ends, extended 200 m each way, ran across the field and out (#694).
            if (offsetPoints.Count < 2)
                return (new List<Vec3>(), 100, false, false, startIsEnd, endIsEnd); // none of it left, a few points of the curve's own or not

            // Collision removal at a tight inward bend (e.g. a boundary curve wrapping a field
            // end) deletes the colliding inner-corner points, leaving a straight chord across
            // the gap that renders as a SHARP corner — unlike the reference pass, which is
            // rounded. Round that chord back out with one Chaikin pass so an offset pass and its
            // cyan next-track match the reference's smoothness. Gated on removal so gentle curves
            // (nothing skipped) are untouched; endpoints are preserved so the track→turn handoff
            // and the boundary extension stay put. Both the displayed guidance line and the U-turn
            // generator build from this same routine, so they stay byte-for-byte matched.
            if (skippedCount > 0 && offsetPoints.Count > 2)
                offsetPoints = ChaikinsSmooth(offsetPoints, 1);

            // A loop's first and last points are offset along different sides of the seam corner:
            // join them, or the pass (and its guidelines) stop short there (#450). Round the join
            // on the outside of the seam's bend, as at any other, with the arc's points through the
            // same collision test: untested, a seam at the tip of a narrow slot into the field (its
            // sides closer than twice the offset) put the whole arc round the tip into the pass, out
            // across the fence beyond it (8.7 m on a 12 m lap), and the pass crossed itself coming
            // back.
            if (closed && offsetPoints.Count > 2)
            {
                if (refCount > 2)
                    AddArc(offsetPoints, originalPoints[0], originalPoints[refCount - 2].Heading, originalPoints[0].Heading, offsetDistance,
                        (e, n) => near != null ? !near.AnyCloser(originalPoints, e, n, distSqAway) : !AnyCloser(originalPoints, e, n, distSqAway));
                var first = offsetPoints[0];
                var last = offsetPoints[^1];
                if (Math.Abs(first.Easting - last.Easting) > 1e-6 || Math.Abs(first.Northing - last.Northing) > 1e-6)
                    offsetPoints.Add(first);
            }

            // Recalculate headings based on actual offset point positions
            CalculateHeadings(offsetPoints);

            double percentRemoved = refCount > 0 ? skippedCount * 100.0 / refCount : 0;
            return (offsetPoints, percentRemoved, startKept, endKept, startIsEnd, endIsEnd);
        }

        // The offset of each of the curve's points that clears the collision test, with the outsides of its
        // bends rounded. `from`, when given, gets the curve's point each one came from.
        private static List<Vec3> OffsetPoints(IReadOnlyList<Vec3> originalPoints, double offsetDistance, bool closed,
            double distSqAway, PointGrid? near, List<int>? from, out int skippedCount)
        {
            int refCount = originalPoints.Count;
            skippedCount = 0;
            var offsetPoints = new List<Vec3>(refCount);

            // A loop's last point repeats its first, so the seam's point is offset twice: along the
            // last stretch's normal and along the first's. On the inside of the bend there the second
            // copy lies behind the first: the pass ran on past the seam and back (0.2 m on a 26 m lap),
            // its closing stretch pointing backwards, and a tractor a little off the line at the seam
            // was steered to a goal behind it and turned round. There it is left out, and the pass
            // goes from the last stretch's offset straight to the first's, as at any inside bend; on
            // the outside it starts the arc round the seam (below).
            bool seamInside = closed && refCount > 2
                && SamePoint(originalPoints[0], originalPoints[refCount - 1])
                && Math.IEEERemainder(originalPoints[0].Heading - originalPoints[refCount - 2].Heading, 2 * Math.PI) * offsetDistance > 0;

            for (int i = 0; i < refCount; i++)
            {
                if (seamInside && i == refCount - 1) break;
                var pt = originalPoints[i];

                // Calculate offset point position. On the inside of a bend, square to the way through the
                // point (half way between the stretch before it and the one after), where the offsets of
                // the two meet. Square to the stretch after it alone, as the point's heading is, it leans
                // back towards the point before: from half the bend's radius every point of the bend was
                // too near that one and taken away, and the pass ran straight across the bend (#1368;
                // AgOpenGPS's heading is the one through the point, CABCurve.CalculateHeadings). Not at a
                // corner (BendPointFurther); on the outside the arc below starts from the point's heading.
                double way = pt.Heading, away = offsetDistance;
                int before = i > 0 ? i - 1 : closed && refCount > 2 && SamePoint(pt, originalPoints[refCount - 1]) ? refCount - 2 : -1;
                if (before >= 0)
                {
                    double turn = Math.IEEERemainder(pt.Heading - originalPoints[before].Heading, 2 * Math.PI);
                    // Along each stretch it goes as far as the two offsets meet, and the next point as far towards it: past half
                    // of a short one the pass came back before it went on.
                    double along = offsetDistance * Math.Tan(turn / 2);
                    if (turn * offsetDistance > 0 && Math.Abs(turn) < Math.PI / 2
                        && IsLonger(originalPoints, before, 2 * along) && IsLonger(originalPoints, i, 2 * along)
                        && (Math.Abs(offsetDistance) * (1 / Math.Cos(turn / 2) - 1) <= BendPointFurther
                            || Math.Abs(turn) <= BendPointTurn && GeometryMath.DistanceSquared(pt, originalPoints[before]) >= BendPointApart * BendPointApart))
                    {
                        way -= turn / 2;
                        away /= Math.Cos(turn / 2);
                    }
                }
                double perpAngle = way + Math.PI / 2;
                double offsetE = pt.Easting + Math.Sin(perpAngle) * away;
                double offsetN = pt.Northing + Math.Cos(perpAngle) * away;

                // AgOpenGPS collision detection: check if offset point is too close
                // to ANY original curve point (indicates self-intersection)
                bool addPoint = !SharpInsideBend(originalPoints, i, offsetDistance, closed)
                    && (near != null
                        ? !near.AnyCloser(originalPoints, offsetE, offsetN, distSqAway)
                        : !AnyCloser(originalPoints, offsetE, offsetN, distSqAway));
                if (!addPoint)
                {
                    skippedCount++;
                }

                // Round the outside of a bend: the offset jumps from the last point's normal to this
                // one's, which left a chord with a kink at each end that the tractor overshot. Every
                // arc point goes through the collision test, and the arc is added whether or not the
                // points either side cleared it: where a short zigzag in a boundary removes them, the
                // arc round its inward bump is the offset, and without it a chord across the gap ran
                // up to 2 m nearer the boundary than the pass's distance (Path job scenarios P1,
                // OFF-ITS-PASS).
                if (i > 0)
                    AddArc(offsetPoints, pt, originalPoints[i - 1].Heading, pt.Heading, offsetDistance,
                        (e, n) => near != null ? !near.AnyCloser(originalPoints, e, n, distSqAway) : !AnyCloser(originalPoints, e, n, distSqAway));
                while (from != null && from.Count < offsetPoints.Count) from.Add(i);

                if (addPoint)
                {

                    // Also check minimum spacing from previous offset point (AgOpenGPS uses ~0.48 * tool width)
                    // We use a simpler 1m minimum spacing check
                    if (offsetPoints.Count > 0)
                    {
                        var lastPt = offsetPoints[offsetPoints.Count - 1];
                        double dx = offsetE - lastPt.Easting;
                        double dy = offsetN - lastPt.Northing;
                        double distSq = dx * dx + dy * dy;

                        if (distSq < 1.0) // Less than 1m from previous point
                        {
                            continue; // Skip to maintain spacing
                        }
                    }

                    offsetPoints.Add(new Vec3(offsetE, offsetN, pt.Heading));
                    from?.Add(i);
                }
            }
            return offsetPoints;
        }

        // Whether the stretch after a point is at least this long; there is none after the last one.
        private static bool IsLonger(IReadOnlyList<Vec3> points, int from, double metres) =>
            from + 1 >= points.Count || GeometryMath.DistanceSquared(points[from], points[from + 1]) >= metres * metres;

        // How much further than the pass (metres) a point inside a bend may be moved along the bisector: the points of a
        // round bend, a millimetre to some centimetres. At a corner (20° and more, far in) the two stretches' offsets meet on
        // the pass only between two long straights: round a real fence of several corners they met up to 8 m further in than
        // the pass, as far from every one of them, so a corner's point is moved as before.
        private const double BendPointFurther = 0.1;

        // A round bend told by points far apart (at least so many metres) turns up to this much at each: on one of 60 m with a
        // point every 8 m, every point far in was over the 10 cm above and taken away: no lap there.
        private const double BendPointTurn = 10 * Math.PI / 180, BendPointApart = 3;

        // Points of its run-on a pass gets past a bend at its end: enough in one line for ExtendPass to run on
        // along them (it takes its direction from the last five).
        private const int RunOnPastBend = 10;

        // How much nearer the curve (metres) than the pass is the straight from the pass to its run-on may come.
        private const double ChordNearer = 0.5;

        /// <summary>
        /// The pass on the inside of a bend of the curve: what the offset of the curve with its run-ons on leaves, as in
        /// AgOpenGPS (CABCurve.GetExtendedReferenceCurve, then BuildNewOffsetList); null when the curve's ends are one
        /// place. A bend near an end takes away the bend, the curve's end and the first metres past it (24 m of them
        /// 72 m inside a 45° bend of 15 m), so the offset of the curve alone stopped at the bend, in the middle of the
        /// field: a curve picked off the fence with A and B in rounded corners. This one goes on along the run-on, by
        /// <see cref="RunOnPastBend"/> points, and <see cref="ExtendPass"/> runs on from there. At both ends, a bend
        /// there or not: the run-on past a sharp corner at one end can take away the pass's points up to the other
        /// end, and the few left near the corner do not lie along the curve there. Where a run-on comes back past the
        /// middle of a curve that turns back on itself, it takes away the pass there too. Further in than the bends'
        /// passes reach nothing is left, and there is no pass. Ours: the straight from the pass to the run-on must be
        /// as far from the curve as the pass is (<see cref="ChordNearer"/>), so past the arms of a U there is none for
        /// a pass that does not fit between them (#694).
        /// </summary>
        private static (List<Vec3> Points, bool Start, bool End)? PastBends(IReadOnlyList<Vec3> points, double offset, double distSqAway,
            bool startIsEnd, bool endIsEnd)
        {
            int before = startIsEnd ? 0 : (int)DefaultExtension;
            int after = endIsEnd ? 0 : (int)DefaultExtension;
            var extended = RunOn(points, before, after, 1.0);
            if (extended.Count != before + points.Count + after) return null; // the ends are one place: nothing runs on
            WorkCounters.OffsetCurvePoints += extended.Count;
            var near = new PointGrid(extended, Math.Abs(offset));
            var from = new List<int>(extended.Count);
            var made = OffsetPoints(extended, offset, false, distSqAway, near, from, out _);

            // The pass's own points, and those of the run-ons before and after them.
            int own = from.FindIndex(i => i >= before);
            if (own < 0) own = made.Count;
            int past = from.FindIndex(own, i => i >= before + points.Count);
            if (past < 0) past = made.Count;

            // The run-on next to the pass, one point after another along it with none taken away (the offset
            // leaves out a point under a metre from the last one: every other one of points a metre apart; and on the inside
            // of the little bend where the run-on starts, the ones behind where the two stretches' offsets meet).
            bool Next(int a, int b) => from[b] - from[a] <= 2 || from[b] - from[a] <= RunOnPastBend && Clear(made[a], made[b]);
            int start = own, end = past;
            while (start > 0 && own - start < RunOnPastBend && (start == own || Next(start - 1, start))) start--;
            while (end < made.Count && end - past < RunOnPastBend && (end == past || Next(end - 1, end))) end++;
            bool runsOnBefore = own - start == RunOnPastBend;
            bool runsOnAfter = end - past == RunOnPastBend;
            if (!runsOnBefore) start = own;
            if (!runsOnAfter) end = past;
            if (own == past)
            {
                // Nothing left of the curve's own: one run-on goes over into the other, or is the pass by itself (past the
                // end of the other's 200 m), or there is none.
                if (runsOnBefore && runsOnAfter && !Clear(made[own - 1], made[own])) return (new List<Vec3>(), false, false);
            }
            else
            {
                if (runsOnBefore && !Clear(made[own - 1], made[own])) { runsOnBefore = false; start = own; }
                if (runsOnAfter && !Clear(made[past - 1], made[past])) { runsOnAfter = false; end = past; }
            }
            return (made.GetRange(start, end - start), runsOnBefore, runsOnAfter);

            // As far from the curve all along as the pass is, but for the middle of a chord round the outside of a
            // bend (two points as far from the same place), and never half a metre nearer.
            bool Clear(Vec3 a, Vec3 b)
            {
                double de = b.Easting - a.Easting, dn = b.Northing - a.Northing, gap = Math.Sqrt(de * de + dn * dn);
                double nearest = Math.Max(0, Math.Abs(offset) - ChordNearer);
                double clearSq = Math.Max(distSqAway - gap * gap / 4, nearest * nearest);
                for (double way = 1; way < gap; way++)
                    if (near.AnyCloser(extended, a.Easting + de * way / gap, a.Northing + dn * way / gap, clearSq)) return false;
                return true;
            }
        }

        /// <summary>
        /// A boundary ring as a closed curve with a point at least every <see cref="FenceSpacing"/>
        /// metres along each side, the last point repeating the first. The collision test above
        /// only sees the curve's points, so a corner between two long bare sides went unseen and
        /// inward passes kept sharp, skewed corners (#450). AgOpenGPS's fence line is filled in the
        /// same way (CFenceLine.FixFenceLine) before it becomes a boundary curve.
        /// </summary>
        public static List<Vec3> DensifyLoop(IReadOnlyList<Vec3> ring)
        {
            if (ring == null || ring.Count < 2) return new List<Vec3>();
            var closed = new List<Vec3>(ring) { ring[0] };
            return Densify(closed, FenceSpacing(ring));
        }

        /// <summary>
        /// A polyline with a point at least every <paramref name="spacing"/> metres along each
        /// segment (the given points kept), with headings. A curve's passes are offset point by
        /// point, so a curve with long bare segments offsets badly at its corners (#450).
        /// </summary>
        public static List<Vec3> Densify(IReadOnlyList<Vec3> points, double spacing)
        {
            var result = new List<Vec3>();
            if (points == null || points.Count == 0) return result;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                var a = points[i];
                var b = points[i + 1];
                double len = Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));
                int steps = Math.Max(1, (int)Math.Ceiling(len / spacing));
                for (int k = 0; k < steps; k++)
                {
                    double t = (double)k / steps;
                    result.Add(new Vec3(a.Easting + (b.Easting - a.Easting) * t, a.Northing + (b.Northing - a.Northing) * t, 0));
                }
            }
            result.Add(new Vec3(points[^1].Easting, points[^1].Northing, 0));
            return result.Count < 2 ? result : CalculateHeadings(result);
        }

        /// <summary>The point spacing of a fence line, by the field's area, as AgOpenGPS FixFenceLine: 1.1 m under 20 ha, 2.2 m under 40 ha, else 3.3 m.</summary>
        public static double FenceSpacing(IReadOnlyList<Vec3> ring)
        {
            double twiceArea = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                twiceArea += a.Easting * b.Northing - b.Easting * a.Northing;
            }
            return FenceSpacing(Math.Abs(twiceArea) / 2);
        }

        /// <summary>The point spacing of a fence line around <paramref name="areaSquareMetres"/>.</summary>
        public static double FenceSpacing(double areaSquareMetres) =>
            areaSquareMetres < 200_000 ? 1.1 : areaSquareMetres < 400_000 ? 2.2 : 3.3;

        /// <summary>
        /// The round join of a parallel offset on the outside of a bend at <paramref name="corner"/>:
        /// points <paramref name="offset"/> from it, at least a metre apart, turning from the normal of
        /// <paramref name="fromHeading"/> to that of <paramref name="toHeading"/> (the end points are the
        /// offset points either side, already there). Nothing on the inside of a bend, where the
        /// collision test removes the points instead, or for a turn that spans under two metres.
        /// </summary>
        /// <summary>
        /// Does the curve bend more than 90° towards the offset side at point <paramref name="i"/>?
        /// There the point's own offset (along its heading, the next segment's) lies on the part of
        /// the next offset line the corner cuts away: it belongs to the self-intersection, though it
        /// is exactly the offset from the point itself and so passes the collision test. At the tip
        /// of a thin spike in a boundary (Olival's, a 177° turn) it landed outside the field, and the
        /// smoothing after drew 37 m of the lap line 5 m out of it (Path job scenarios P1,
        /// LAP-LINE-LEAVES-FIELD). AgOpenGPS takes a point's heading from both neighbours, which
        /// points such an offset back along the spike, into the test. A gentler bend's point is kept:
        /// its error is negligible.
        /// </summary>
        private static bool SharpInsideBend(IReadOnlyList<Vec3> pts, int i, double offset, bool closed)
        {
            int prev = i > 0 ? i - 1 : closed && pts.Count > 2 ? pts.Count - 2 : -1;
            if (prev < 0) return false;
            double turn = Math.IEEERemainder(pts[i].Heading - pts[prev].Heading, 2 * Math.PI); // + = a right turn
            return Math.Sign(turn) == Math.Sign(offset) && Math.Abs(turn) > Math.PI / 2;
        }

        private static void AddArc(List<Vec3> pts, Vec3 corner, double fromHeading, double toHeading, double offset,
            Func<double, double, bool>? clear = null)
        {
            double turn = Math.IEEERemainder(toHeading - fromHeading, 2 * Math.PI); // + = a right turn
            if (Math.Sign(turn) != -Math.Sign(offset)) return; // a right turn's outside is on the left
            int steps = (int)Math.Ceiling(Math.Abs(turn * offset) / 1.0);
            for (int k = 1; k < steps; k++)
            {
                double a = fromHeading + turn * k / steps + Math.PI / 2;
                double e = corner.Easting + Math.Sin(a) * offset, n = corner.Northing + Math.Cos(a) * offset;
                if (clear == null || clear(e, n)) pts.Add(new Vec3(e, n, 0));
            }
        }

        /// <summary>
        /// A clockwise circle from north, closed (the last point repeats the first), with a point at
        /// least every metre (36 to 4000 points), with headings: a water pivot's reference and passes.
        /// </summary>
        public static List<Vec3> Circle(Vec3 center, double radius)
        {
            radius = Math.Max(Math.Abs(radius), 0.1);
            int n = Math.Clamp((int)Math.Ceiling(2 * Math.PI * radius), 36, 4000);
            var pts = new List<Vec3>(n + 1);
            for (int i = 0; i < n; i++)
            {
                double a = 2 * Math.PI * i / n;
                pts.Add(new Vec3(center.Easting + radius * Math.Sin(a), center.Northing + radius * Math.Cos(a), 0));
            }
            pts.Add(pts[0]);
            return CalculateHeadings(pts);
        }

        /// <summary>
        /// A water pivot's pass <paramref name="offsetDistance"/> from its reference circle (+ = right of
        /// travel, inward on the clockwise circle): the circle about the same centre, as AgOpenGPS builds
        /// it. Past the centre it is the circle on the other side, as AgOpenGPS's negative radius is.
        /// </summary>
        public static List<Vec3> PivotPass(Vec3 center, double referenceRadius, double offsetDistance) =>
            Circle(center, referenceRadius - offsetDistance);

        /// <summary>
        /// The circle through points driven round a pivot (an algebraic least-squares fit), with the
        /// points' RMS distance from it; null when they don't define one (fewer than 3, or in a line).
        /// </summary>
        public static (Vec3 Center, double Radius, double Rms)? FitCircle(IReadOnlyList<Vec3> points)
        {
            if (points == null || points.Count < 3) return null;
            // Relative to the mean for conditioning; solve for a, b, c in x² + y² + a·x + b·y + c = 0.
            double mx = points.Average(p => p.Easting), my = points.Average(p => p.Northing);
            double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, sxz = 0, syz = 0, sz = 0;
            int n = points.Count;
            foreach (var p in points)
            {
                double x = p.Easting - mx, y = p.Northing - my, z = x * x + y * y;
                sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y;
                sxz += x * z; syz += y * z; sz += z;
            }
            // Normal equations of [x y 1]·[a b c] = −z.
            double[,] m = { { sxx, sxy, sx }, { sxy, syy, sy }, { sx, sy, n } };
            double[] rhs = { -sxz, -syz, -sz };
            double det = Det3(m);
            if (Math.Abs(det) < 1e-9 * Math.Max(1, sxx * syy)) return null;
            double[] sol = new double[3];
            for (int k = 0; k < 3; k++)
            {
                var mk = (double[,])m.Clone();
                for (int r = 0; r < 3; r++) mk[r, k] = rhs[r];
                sol[k] = Det3(mk) / det;
            }
            double cx = -sol[0] / 2, cy = -sol[1] / 2;
            double r2 = cx * cx + cy * cy - sol[2];
            if (r2 <= 0) return null;
            double radius = Math.Sqrt(r2);
            var center = new Vec3(cx + mx, cy + my, 0);
            double ss = 0;
            foreach (var p in points)
            {
                double d = Math.Sqrt(Math.Pow(p.Easting - center.Easting, 2) + Math.Pow(p.Northing - center.Northing, 2)) - radius;
                ss += d * d;
            }
            return (center, radius, Math.Sqrt(ss / n));
        }

        private static double Det3(double[,] m) =>
            m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
            - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
            + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);

        /// <summary>
        /// Each point averaged with the <paramref name="half"/> points either side (fewer at the ends,
        /// whose first and last points stay put), with headings: takes the wobble out of a driven line.
        /// The line keeps its number of points. On a <paramref name="closed"/> loop (its last point
        /// repeats the first) the window runs on round the seam, so the seam is smoothed as the rest.
        /// </summary>
        public static List<Vec3> SmoothMovingAverage(IReadOnlyList<Vec3> points, int half, bool closed = false)
        {
            int n = points.Count;
            var result = new List<Vec3>(n);
            int ring = n - 1; // a loop's points without the one that repeats the first
            if (closed && ring > 2 * half)
            {
                for (int i = 0; i < ring; i++)
                {
                    double e = 0, no = 0;
                    for (int j = i - half; j <= i + half; j++)
                    {
                        var p = points[((j % ring) + ring) % ring];
                        e += p.Easting; no += p.Northing;
                    }
                    result.Add(new Vec3(e / (2 * half + 1), no / (2 * half + 1), 0));
                }
                result.Add(result[0]);
                return CalculateHeadings(result);
            }
            for (int i = 0; i < n; i++)
            {
                int k = Math.Min(half, Math.Min(i, n - 1 - i)); // a symmetric window that fits
                double e = 0, no = 0;
                for (int j = i - k; j <= i + k; j++) { e += points[j].Easting; no += points[j].Northing; }
                result.Add(new Vec3(e / (2 * k + 1), no / (2 * k + 1), 0));
            }
            return n < 2 ? result : CalculateHeadings(result);
        }

        // Below this many points the plain scan is as quick as building a grid.
        private const int NearGridMinPoints = 64;

        internal static bool AnyCloser(IReadOnlyList<Vec3> points, double e, double n, double distSq)
        {
            for (int t = 0; t < points.Count; t++)
            {
                double dx = e - points[t].Easting, dy = n - points[t].Northing;
                if (dx * dx + dy * dy < distSq) return true;
            }
            return false;
        }

        /// <summary>
        /// The curve's points bucketed in square cells as wide as the offset: a point closer than the
        /// offset to a query point lies in its cell or one of the eight around it. The answer is the
        /// plain scan's, found in a few cells.
        /// </summary>
        internal sealed class PointGrid
        {
            private readonly double _cell;
            private readonly Dictionary<(long, long), List<int>> _cells = new();

            public PointGrid(IReadOnlyList<Vec3> points, double cell)
            {
                _cell = Math.Max(cell, 0.01);
                for (int i = 0; i < points.Count; i++)
                {
                    var key = Key(points[i].Easting, points[i].Northing);
                    if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<int>(4);
                    list.Add(i);
                }
            }

            private (long, long) Key(double e, double n) => ((long)Math.Floor(e / _cell), (long)Math.Floor(n / _cell));

            public bool AnyCloser(IReadOnlyList<Vec3> points, double e, double n, double distSq)
            {
                var (cx, cy) = Key(e, n);
                for (long x = cx - 1; x <= cx + 1; x++)
                    for (long y = cy - 1; y <= cy + 1; y++)
                    {
                        if (!_cells.TryGetValue((x, y), out var list)) continue;
                        foreach (int t in list)
                        {
                            double dx = e - points[t].Easting, dy = n - points[t].Northing;
                            if (dx * dx + dy * dy < distSq) return true;
                        }
                    }
                return false;
            }
        }

        /// <summary>
        /// Calculates the minimum radius of curvature along a curve.
        /// This determines the maximum inward offset before self-intersection occurs.
        /// </summary>
        /// <param name="points">Curve points with headings</param>
        /// <returns>Minimum radius in meters, or double.MaxValue for straight lines</returns>
        public static double CalculateMinRadiusOfCurvature(IReadOnlyList<Vec3> points)
        {
            if (points == null || points.Count < 3)
                return double.MaxValue; // Straight line or too few points

            double minRadius = double.MaxValue;

            for (int i = 0; i < points.Count - 1; i++)
            {
                // Calculate distance to next point
                double dx = points[i + 1].Easting - points[i].Easting;
                double dy = points[i + 1].Northing - points[i].Northing;
                double segmentLength = Math.Sqrt(dx * dx + dy * dy);

                if (segmentLength < 0.01) continue; // Skip very short segments

                // Calculate heading change
                double headingChange = points[i + 1].Heading - points[i].Heading;

                // Normalize to [-PI, PI]
                while (headingChange > Math.PI) headingChange -= GeometryMath.twoPI;
                while (headingChange < -Math.PI) headingChange += GeometryMath.twoPI;

                double absHeadingChange = Math.Abs(headingChange);
                if (absHeadingChange < 0.001) continue; // Nearly straight segment

                // Radius = arc_length / angle (in radians)
                // For small angles, segment length ≈ arc length
                double radius = segmentLength / absHeadingChange;

                if (radius < minRadius)
                    minRadius = radius;
            }

            return minRadius;
        }

        /// <summary>
        /// Calculates how many inward passes can be made before hitting the curve's geometric limit.
        /// </summary>
        /// <param name="points">Curve points with headings</param>
        /// <param name="passWidth">Width of each pass (tool width minus overlap)</param>
        /// <returns>Maximum number of inward passes possible, or int.MaxValue for straight lines</returns>
        public static int CalculateMaxInwardPasses(IReadOnlyList<Vec3> points, double passWidth)
        {
            if (passWidth <= 0) return int.MaxValue;

            double minRadius = CalculateMinRadiusOfCurvature(points);
            if (minRadius >= double.MaxValue - 1) return int.MaxValue;

            // Leave some margin (80% of min radius) to avoid artifacts
            return (int)(minRadius * 0.8 / passWidth);
        }

        // ──────────────────────────────────────────────────────────────────
        // Track extension and reduction (ported from AgOpenGPS 6.8.2
        // CTrackMethods, issue #229)
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Extends a track by adding straight-line points before the start
        /// and after the end, projected along the existing endpoint headings.
        /// Useful for AB lines that need to extend past their recorded
        /// endpoints to reach field boundaries.
        ///
        /// The first point's heading drives the prepend direction (going
        /// backwards), the last point's heading drives the append direction
        /// (going forwards).
        /// </summary>
        /// <param name="points">Input track (must have at least one point with valid heading on the endpoints).</param>
        /// <param name="ptsToAdd">Number of points to add at each end. Default 10.</param>
        /// <param name="distBetweenPoints">Spacing in meters. Default 50.</param>
        /// <returns>Extended track: ptsToAdd-1 prepended points + original + ptsToAdd-1 appended points.</returns>
        public static List<Vec3> AddStartEndPoints(IReadOnlyList<Vec3> points, int ptsToAdd = 10, double distBetweenPoints = 50)
        {
            if (points == null || points.Count == 0)
                return new List<Vec3>();

            var result = new List<Vec3>(points.Count + 2 * Math.Max(0, ptsToAdd - 1));
            AppendPrependPoints(result, points, ptsToAdd, distBetweenPoints, prepend: true, append: true);
            return result;
        }

        /// <summary>
        /// Extends a track only at the start. See <see cref="AddStartEndPoints"/>.
        /// </summary>
        public static List<Vec3> AddStartPoints(IReadOnlyList<Vec3> points, int ptsToAdd = 10, double distBetweenPoints = 50)
        {
            if (points == null || points.Count == 0)
                return new List<Vec3>();

            var result = new List<Vec3>(points.Count + Math.Max(0, ptsToAdd));
            AppendPrependPoints(result, points, ptsToAdd, distBetweenPoints, prepend: true, append: false);
            return result;
        }

        /// <summary>
        /// Extends a track only at the end. See <see cref="AddStartEndPoints"/>.
        /// </summary>
        public static List<Vec3> AddEndPoints(IReadOnlyList<Vec3> points, int ptsToAdd = 10, double distBetweenPoints = 50)
        {
            if (points == null || points.Count == 0)
                return new List<Vec3>();

            var result = new List<Vec3>(points.Count + Math.Max(0, ptsToAdd));
            AppendPrependPoints(result, points, ptsToAdd, distBetweenPoints, prepend: false, append: true);
            return result;
        }

        // Shared helper. The 6.8.2 originals used different loop bounds for
        // the two-sided vs one-sided variants (i < ptsToAdd vs i <= ptsToAdd).
        // We preserve that distinction: AddStartEndPoints adds ptsToAdd-1
        // points at each end (matching 6.8.2's `for (int i = 1; i < ptsToAdd; i++)`),
        // while AddStartPoints / AddEndPoints add ptsToAdd points (matching
        // `for (int i = 1; i <= ptsToAdd; i++)`).
        private static void AppendPrependPoints(
            List<Vec3> output,
            IReadOnlyList<Vec3> points,
            int ptsToAdd,
            double distBetweenPoints,
            bool prepend,
            bool append)
        {
            // For two-sided extension, the original 6.8.2 code uses i < ptsToAdd
            // (so adds ptsToAdd-1 points). Single-sided uses i <= ptsToAdd
            // (adds ptsToAdd). Pick the bound to match.
            int upperExclusive = (prepend && append) ? ptsToAdd : ptsToAdd + 1;

            if (prepend)
            {
                var start = points[0];
                double sin = Math.Sin(start.Heading);
                double cos = Math.Cos(start.Heading);
                for (int i = upperExclusive - 1; i >= 1; i--)
                {
                    output.Add(new Vec3(
                        start.Easting - sin * i * distBetweenPoints,
                        start.Northing - cos * i * distBetweenPoints,
                        start.Heading));
                }
            }

            output.AddRange(points);

            if (append)
            {
                var end = points[points.Count - 1];
                double sin = Math.Sin(end.Heading);
                double cos = Math.Cos(end.Heading);
                for (int i = 1; i < upperExclusive; i++)
                {
                    output.Add(new Vec3(
                        end.Easting + sin * i * distBetweenPoints,
                        end.Northing + cos * i * distBetweenPoints,
                        end.Heading));
                }
            }
        }

        /// <summary>
        /// Reduces a track's point count by skipping points that don't
        /// contribute meaningful curvature change. Useful for compressing
        /// recorded curve tracks (storage + render perf) without losing
        /// shape. The first and last two points are always preserved.
        ///
        /// A point is kept when EITHER the accumulated heading delta since
        /// the last kept point exceeds <paramref name="angleDelta"/> radians,
        /// OR the squared distance from the last kept point exceeds
        /// (spread² × 0.95).
        /// </summary>
        /// <param name="points">Input track. Each point must have a valid Heading.</param>
        /// <param name="angleDelta">Max heading change in radians before a point is forced. Default 0.005 (~0.29°).</param>
        /// <param name="spread">Max distance in meters before a point is forced. Default 2.</param>
        public static List<Vec3> ReducePointsByAngle(IReadOnlyList<Vec3> points, double angleDelta = 0.005, double spread = 2)
        {
            if (points == null || points.Count < 6)
                return points == null ? new List<Vec3>() : new List<Vec3>(points);

            int count = points.Count;
            int last = count - 1;

            var result = new List<Vec3>(count);
            double accumulatedDelta = 0;
            double accumulatedDistSq = 0;
            double maxDistSq = spread * spread * 0.95;
            Vec3 lastKeptPos = points[0];

            for (int i = 0; i < count; i++)
            {
                // Always keep the first two and last two points
                if (i < 2 || i > last - 2)
                {
                    result.Add(points[i]);
                    continue;
                }

                double headingDelta = points[i - 1].Heading - points[i].Heading;
                if (headingDelta > Math.PI) headingDelta -= GeometryMath.twoPI;
                else if (headingDelta < -Math.PI) headingDelta += GeometryMath.twoPI;

                accumulatedDelta += headingDelta;
                accumulatedDistSq += GeometryMath.DistanceSquared(lastKeptPos, points[i]);
                lastKeptPos = points[i];

                if (Math.Abs(accumulatedDelta) > angleDelta || accumulatedDistSq >= maxDistSq)
                {
                    result.Add(points[i]);
                    accumulatedDelta = 0;
                    accumulatedDistSq = 0;
                }
            }

            return result;
        }

        /// <summary>
        /// Smooths a track using Chaikin's corner-cutting algorithm. Each
        /// iteration replaces every interior segment endpoint pair with two
        /// new points at 25% and 75% along the segment, rounding sharp
        /// corners. Use small iteration counts (1–3) — each iteration
        /// roughly doubles the point count.
        ///
        /// Alternative to <see cref="SmoothWithCatmullRom"/>: Chaikin produces
        /// a tighter, more "rounded" curve and is cheaper but less faithful
        /// to the original control points.
        /// </summary>
        /// <param name="points">Input polyline.</param>
        /// <param name="iterations">Number of corner-cutting passes (1–3 typical).</param>
        /// <param name="preserveEndPoints">If true, the first and last points are kept exactly (open curve). If false, all points are rounded (closed loop).</param>
        public static List<Vec3> ChaikinsSmooth(IReadOnlyList<Vec3> points, int iterations, bool preserveEndPoints = true)
        {
            if (points == null || points.Count < 2 || iterations <= 0)
                return points == null ? new List<Vec3>() : new List<Vec3>(points);

            var current = new List<Vec3>(points);
            for (int iter = 0; iter < iterations; iter++)
            {
                var next = new List<Vec3>(current.Count * 2);

                if (preserveEndPoints && current.Count > 0)
                    next.Add(current[0]);

                for (int i = 0; i < current.Count - 1; i++)
                {
                    var p0 = current[i];
                    var p1 = current[i + 1];

                    next.Add(new Vec3(
                        0.75 * p0.Easting + 0.25 * p1.Easting,
                        0.75 * p0.Northing + 0.25 * p1.Northing,
                        0));
                    next.Add(new Vec3(
                        0.25 * p0.Easting + 0.75 * p1.Easting,
                        0.25 * p0.Northing + 0.75 * p1.Northing,
                        0));
                }

                if (preserveEndPoints && current.Count > 1)
                    next.Add(current[current.Count - 1]);

                current = next;
            }

            return current;
        }

        /// <summary>
        /// Lengthens or shortens one end of an open track (the AB flyout's A+/A−/B+/B−, #93).
        /// A positive <paramref name="meters"/> extends past the end along its end tangent; a
        /// negative value trims back along the path. A 2-point AB line just moves its endpoint;
        /// a curve gets the extension densified at <paramref name="spacing"/> so the nearest-point
        /// search never lands on one long lone segment (see ExtendCurvePastBoundary). Headings of
        /// the touched points are recomputed from the geometry.
        /// </summary>
        /// <param name="points">Input track (A = first point, B = last point).</param>
        /// <param name="atStart">True to move the A end, false for the B end.</param>
        /// <param name="meters">+ extends, − trims.</param>
        /// <param name="minRemaining">A trim that would leave less than this length is refused.</param>
        /// <param name="spacing">Point spacing for a curve extension (m).</param>
        /// <returns>The new point list, or null when the edit is refused (too short / degenerate).</returns>
        public static List<Vec3>? MoveTrackEnd(IReadOnlyList<Vec3> points, bool atStart, double meters,
            double minRemaining = 1.0, double spacing = 2.0)
        {
            if (points == null || points.Count < 2 || meters == 0)
                return null;

            // Work on the B end; the A end is the same edit on the reversed list.
            var pts = new List<Vec3>(points);
            if (atStart) pts.Reverse();

            if (meters > 0)
            {
                var end = pts[pts.Count - 1];
                var prev = pts[pts.Count - 2];
                double len = GeometryMath.Distance(prev, end);
                if (len < 1e-6) return null;
                double ux = (end.Easting - prev.Easting) / len;
                double uy = (end.Northing - prev.Northing) / len;

                if (pts.Count == 2)
                {
                    pts[1] = new Vec3(end.Easting + ux * meters, end.Northing + uy * meters, 0);
                }
                else
                {
                    int steps = Math.Max(1, (int)Math.Ceiling(meters / spacing));
                    for (int i = 1; i <= steps; i++)
                    {
                        double d = meters * i / steps;
                        pts.Add(new Vec3(end.Easting + ux * d, end.Northing + uy * d, 0));
                    }
                }
            }
            else
            {
                double trim = -meters;
                double total = 0;
                for (int i = 0; i < pts.Count - 1; i++)
                    total += GeometryMath.Distance(pts[i], pts[i + 1]);
                if (total - trim < minRemaining) return null;

                double remaining = trim;
                while (remaining > 0)
                {
                    var end = pts[pts.Count - 1];
                    var prev = pts[pts.Count - 2];
                    double seg = GeometryMath.Distance(prev, end);
                    if (seg > remaining)
                    {
                        double f = (seg - remaining) / seg;
                        pts[pts.Count - 1] = new Vec3(
                            prev.Easting + (end.Easting - prev.Easting) * f,
                            prev.Northing + (end.Northing - prev.Northing) * f, 0);
                        break;
                    }
                    remaining -= seg;
                    pts.RemoveAt(pts.Count - 1);
                }
            }

            if (atStart) pts.Reverse();

            // Recompute headings for the edited end (+ its neighbour); leave the body untouched.
            int touched = Math.Min(pts.Count, Math.Abs(pts.Count - points.Count) + 2);
            int from = atStart ? 0 : pts.Count - touched;
            int to = atStart ? touched : pts.Count;
            for (int i = from; i < to; i++)
            {
                int a = Math.Min(i, pts.Count - 2);
                double h = Math.Atan2(pts[a + 1].Easting - pts[a].Easting, pts[a + 1].Northing - pts[a].Northing);
                if (h < 0) h += GeometryMath.twoPI;
                pts[i] = new Vec3(pts[i].Easting, pts[i].Northing, h);
            }

            return pts;
        }
    }
}
