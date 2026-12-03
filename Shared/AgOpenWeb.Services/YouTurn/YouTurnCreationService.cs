// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.PathPlanning;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgOpenWeb.Services.YouTurn
{
    /// <summary>
    /// Service for creating U-turn paths.
    /// Generates turn geometry based on guidance lines, boundaries, and vehicle configuration.
    /// </summary>
    public partial class YouTurnCreationService
    {
        private const double TWO_PI = Math.PI * 2.0;
        private const double PI_BY_2 = Math.PI / 2.0;

        // Reusable service for Dubins path generation (radius updated per turn)
        private readonly DubinsPathService _dubinsService = new DubinsPathService(1.0);
        private readonly ILogger<YouTurnCreationService> _logger;
        private readonly IPolygonOffsetService _polygonOffsetService;
        private readonly AgOpenWeb.Models.Configuration.ConfigurationStore _configStore;

        public YouTurnCreationService(
            ILogger<YouTurnCreationService> logger,
            IPolygonOffsetService polygonOffsetService,
            AgOpenWeb.Models.Configuration.ConfigurationStore configStore)
        {
            _logger = logger;
            _polygonOffsetService = polygonOffsetService;
            _configStore = configStore;
        }

        // Current input being processed (for helper methods)
        private YouTurnCreationInput _currentInput;

        // Working variables during turn creation
        private List<Vec3> ytList = new List<Vec3>();
        private List<Vec3> ytList2 = new List<Vec3>();
        private List<Vec3> nextCurve = new List<Vec3>();
        private TurnClosePoint closestTurnPt = new TurnClosePoint();
        private TurnClosePoint inClosestTurnPt = new TurnClosePoint();
        private TurnClosePoint outClosestTurnPt = new TurnClosePoint();
        private TurnClosePoint startOfTurnPt = new TurnClosePoint();
        private List<TurnClosePoint> turnClosestList = new List<TurnClosePoint>();

        private double pointSpacing;
        private double iE, iN; // Line intersection results
        private int semiCircleIndex = -1;
        private int turnLineEndIndex = -1; // the pass's first point outside the turn area at the end turned at
        private bool isOutOfBounds = false;
        private bool isOutSameCurve = false;
        private Vec3? arcStart;
        private int youTurnPhase = 0;

        /// <summary>
        /// Create a U-turn path.
        /// </summary>
        public YouTurnCreationOutput CreateTurn(YouTurnCreationInput input)
        {
            var output = new YouTurnCreationOutput();

            // Store input for helper methods
            _currentInput = input;
            turnLineEndIndex = -1;
            _failReason = null;
            _outsideBy = double.MaxValue;
            _neverFitted = false;

            // Validate input
            if (input.MakeUTurnCounter < 4)
            {
                output.Success = false;
                output.FailureReason = "Turn creation throttled - wait 1.5 seconds between turns";
                youTurnPhase = 0;
                return output;
            }

            // Initialize working state
            ytList.Clear();
            ytList2.Clear();
            nextCurve.Clear();
            turnClosestList.Clear();
            youTurnPhase = 0;
            isOutOfBounds = false;
            isOutSameCurve = false;
            arcStart = null;

            // Lateral span of the arc = from the line steered now to the next one. Steering
            // puts the tool, not the tractor, on the pass (#446), as AgOpenGPS does, so with a
            // tool offset that is the pass spacing ± 2*ToolOffset: TurnOffset carries it.
            double turnOffset;
            // TurnOffset is signed (AgOpenGPS turnOffset): negative when the tractor's next line
            // lies against the turn direction, a tool offset over half the pass spacing; the arc
            // then goes round the other way (ArcTurnLeft) and its width is the size.
            if (input.TurnOffset != 0)
            {
                // Use the pre-calculated offset (matches cyan next-track line exactly)
                turnOffset = Math.Abs(input.TurnOffset);
                _logger.LogDebug("Using pre-calculated TurnOffset: {TurnOffset}m", turnOffset);
            }
            else
            {
                // Fallback: calculate from RowSkipsWidth (skip=0 means 1 width, skip=1 means 2 widths, etc.)
                turnOffset = (input.ToolWidth - input.ToolOverlap) * (input.RowSkipsWidth + 1);
                _logger.LogDebug("Fallback turnOffset={TurnOffset}m from RowSkipsWidth={RowSkipsWidth}", turnOffset, input.RowSkipsWidth);
            }
            pointSpacing = input.TurnRadius * 0.1;

            // ONE turn generator for every track. AB lines arrive here as densified 2-point
            // curves (see BuildCreationInput), so there is no separate AB turn path.
            bool success = CreateCurveTurn(input, turnOffset);

            // Package output
            if (success && ytList.Count > 0)
            {
                output.Success = true;
                output.TurnPath = new List<Vec3>(ytList);
                output.IsOutSameCurve = isOutSameCurve;
                output.IsGoingStraightThrough = IsGoingStraightThrough();
                output.IsOutOfBounds = isOutOfBounds;
                output.DistancePivotToTurnLine = Distance(ytList[0], input.PivotPosition);
                output.InClosestTurnPoint = inClosestTurnPt.ClosePt;
                output.OutClosestTurnPoint = outClosestTurnPt.ClosePt;
                output.ArcStart = arcStart;
                output.TurnLineEndIndex = turnLineEndIndex;
            }
            else
            {
                output.Success = false;
                output.FailureReason = _failReason ?? "Turn creation failed - path invalid or out of bounds";
                if (_neverFitted && _outsideBy < double.MaxValue) output.OutsideTurnLineBy = _outsideBy;
                output.IsOutOfBounds = true;
            }

            return output;
        }

        #region Curve Turn Creation

        private bool CreateCurveTurn(YouTurnCreationInput input, double turnOffset)
        {
            if (input.TurnType == YouTurnType.KStyle)
            {
                return CreateKStyleTurnCurve(input, turnOffset);
            }

            // SagittaStyle (default, and the fallback for any retired/unknown style).
            // The sagitta arc itself only spans rows up to 2× the turn radius; wider
            // rows are handled inside CreateCurveSagittaTurn, which delegates to the
            // Dubins omega (CreateCurveOmegaTurn) for the straight-connector case.
            // Dubins is kept ONLY as that internal wide-turn fallback — it is no longer
            // a selectable style, because its shortest-path solution loops on close rows.
            return CreateCurveSagittaTurn(input, turnOffset, keyhole: input.TurnType == YouTurnType.KeyholeStyle);
        }

        private bool CreateCurveOmegaTurn(YouTurnCreationInput input, double turnOffset)
        {
            // Keep from making turns constantly - wait 1.5 seconds
            if (input.MakeUTurnCounter < 4)
            {
                youTurnPhase = 0;
                return true;
            }

            // Check for valid track mode
            if (input.TrackMode == 64 || input.TrackMode == 32) // waterPivot or bndCurve
            {
                youTurnPhase = 11; // Ignore
                return false;
            }

            switch (youTurnPhase)
            {
                case 0: // Find the crossing points
                    if (!FindCurveTurnPoint(input, false))
                    {
                        FailCreate("no crossing of the turn line ahead");
                        return false;
                    }

                    // Save a copy
                    inClosestTurnPt = new TurnClosePoint(closestTurnPt);
                    ytList?.Clear();

                    int count = input.IsHeadingSameWay ? -1 : 1;
                    int curveIndex = inClosestTurnPt.CurveIndex;

                    isOutOfBounds = true;
                    int stopIfWayOut = 0;
                    double head = 0;

                    while (isOutOfBounds)
                    {
                        stopIfWayOut++;
                        isOutOfBounds = false;

                        // Creates half a circle starting at the crossing point
                        ytList.Clear();
                        curveIndex += count;

                        Vec3 currentPos = input.GuidancePoints[curveIndex];

                        if (!input.IsHeadingSameWay) currentPos.Heading += Math.PI;
                        if (currentPos.Heading >= TWO_PI) currentPos.Heading -= TWO_PI;
                        head = currentPos.Heading;

                        _dubinsService.TurningRadius = input.TurnRadius;

                        // Now we go the other way to turn round
                        double invertHead = currentPos.Heading - Math.PI;
                        if (invertHead <= -Math.PI) invertHead += TWO_PI;
                        if (invertHead >= Math.PI) invertHead -= TWO_PI;

                        Vec3 goal = new Vec3();

                        // Neat trick to not have to add pi/2
                        if (input.ArcTurnLeft)
                        {
                            goal.Easting = input.GuidancePoints[curveIndex - count].Easting + (Math.Cos(-invertHead) * turnOffset);
                            goal.Northing = input.GuidancePoints[curveIndex - count].Northing + (Math.Sin(-invertHead) * turnOffset);
                        }
                        else
                        {
                            goal.Easting = input.GuidancePoints[curveIndex - count].Easting - (Math.Cos(-invertHead) * turnOffset);
                            goal.Northing = input.GuidancePoints[curveIndex - count].Northing - (Math.Sin(-invertHead) * turnOffset);
                        }

                        goal.Heading = invertHead;

                        // Generate the turn points
                        ytList = _dubinsService.GeneratePath(currentPos, goal);
                        if (ytList.Count == 0)
                        {
                            FailCreate("Dubins made no path");
                            return false;
                        }

                        if (stopIfWayOut == 300 || curveIndex < 1 || curveIndex > (input.GuidancePoints.Count - 2))
                        {
                            // Nowhere along the pass: the geometry refuses this turn, and the operator is
                            // told by how much (OutsideTurnLineBy).
                            _neverFitted = true;
                            FailCreate(string.Format(CultureInfo.InvariantCulture,
                                "no arc of this radius fitted inside the turn line anywhere along the pass; the best try fell {0:0.00} m outside it", _outsideBy));
                            return false;
                        }

                        isOutOfBounds = OutsideTurnLineBy(input, ytList) > 0;
                    }
                    inClosestTurnPt.CurveIndex = curveIndex;

                    // Too many points from Dubins - so cut
                    double distance;
                    int cnt = ytList.Count;
                    for (int i = 1; i < cnt - 2; i++)
                    {
                        distance = DistanceSquared(ytList[i], ytList[i + 1]);
                        if (distance < pointSpacing)
                        {
                            ytList.RemoveAt(i + 1);
                            i--;
                            cnt = ytList.Count;
                        }
                    }

                    // Move the turn to exact at the turnline
                    ytList = MoveTurnInsideTurnLine(input, ytList, head, false, false);
                    if (ytList.Count == 0)
                    {
                        FailCreate("the arc could not be moved inside the turn line");
                        return false;
                    }

                    // CreateTurn is single-call (youTurnPhase resets to 0 each call), so the
                    // arc-plus-legs must finish in one pass — add the curve-following entry/exit
                    // legs inline here rather than relying on a second call into a (dead) case 1.
                    return CompleteCurveTurn(input);
            }
            return true;
        }

        /// <summary>
        /// Finishes a curve turn whose arc is already snapped to the turn line: builds the
        /// destination offset curve, splices on the curve-following entry/exit legs, fills
        /// gaps and recomputes smoothed headings. Shared by the omega and sagitta curve
        /// turns so both produce extension legs that follow the actual curved passes
        /// (instead of overrunning the boundary with no legs).
        /// </summary>
        private bool CompleteCurveTurn(YouTurnCreationInput input)
        {
            // Where the track crosses the turn boundary — the "too late to turn?" reference.
            // Captured BEFORE the re-anchor below overwrites inClosestTurnPt.ClosePt. The
            // vehicle being within a few metres of THIS point means it has reached the
            // headland and can't start the turn. (Measuring against the arc start or the
            // entry-leg start instead spuriously rejects valid turns: in tight geometry the
            // big arc must start deep in the field near the still-approaching vehicle, and
            // the entry leg extends a UTurnExtension lead-in back toward it.)
            Vec3 turnLineCrossing = inClosestTurnPt.ClosePt;

            Vec3 arcStartPoint = ytList.Count > 0 ? ytList[0] : input.PivotPosition;

            // Re-anchor the entry leg to where the arc was actually seated. The omega/sagitta
            // arc is generated from a curve index walked INWARD until it fits the turn area,
            // then MoveTurnInsideTurnLine shifts it back out to the turn line — so the stored
            // inClosestTurnPt.CurveIndex now lags the real arc start, which would leave a
            // corner-cut gap between the track and the turn. Snap it to the curve point
            // nearest the seated arc start so the entry leg meets the arc cleanly.
            if (ytList.Count > 0 && input.GuidancePoints.Count > 1)
            {
                double bestSq = double.MaxValue;
                int bestIdx = inClosestTurnPt.CurveIndex;
                for (int i = 0; i < input.GuidancePoints.Count; i++)
                {
                    double dSq = DistanceSquared(input.GuidancePoints[i], arcStartPoint);
                    if (dSq < bestSq) { bestSq = dSq; bestIdx = i; }
                }
                inClosestTurnPt.CurveIndex = bestIdx;
            }

            // Build the destination curve (the cyan next-track line) the exit leg follows, by
            // the one pass formula (NextPassDistAway). No per-turn measurement: measuring
            // SignedPerpDistanceToCurve(base, arcEnd) projected the arc end onto the nearest raw
            // base point's stored heading, and when the recorded curve ended before the headland
            // the arc seated on the tangent extension and a noisy end-point heading skewed the
            // offset by metres, plotting the exit leg off the next pass the tractor drives.
            nextCurve = BuildNewOffsetCurveList(input, NextPassDistAway(input));

            // Get the index of the last yt point
            double dis = double.MaxValue;
            if (nextCurve.Count > 1)
            {
                for (int i = 1; i < nextCurve.Count; i++)
                {
                    double newdis = Distance(nextCurve[i], ytList[ytList.Count - 1]);
                    if (newdis < dis)
                    {
                        dis = newdis;
                        if (input.IsHeadingSameWay) outClosestTurnPt.CurveIndex = i - 1;
                        else outClosestTurnPt.CurveIndex = i;
                    }
                }

                if (outClosestTurnPt.CurveIndex >= 0)
                {
                    var outPt = outClosestTurnPt;
                    outPt.ClosePt = nextCurve[outClosestTurnPt.CurveIndex];
                    outClosestTurnPt = outPt;

                    var inPt = inClosestTurnPt;
                    inPt.ClosePt = input.GuidancePoints[inClosestTurnPt.CurveIndex];
                    inClosestTurnPt = inPt;

                    if (!AddCurveSequenceLines(input)) return false;
                }
            }

            // Fill in the gaps
            double distanc;
            int cnt4 = ytList.Count;
            for (int i = 1; i < cnt4 - 2; i++)
            {
                int j = i + 1;
                if (j == cnt4 - 1) continue;
                distanc = DistanceSquared(ytList[i], ytList[j]);
                if (distanc > 1)
                {
                    Vec3 pointB = new Vec3((ytList[i].Easting + ytList[j].Easting) / 2.0,
                        (ytList[i].Northing + ytList[j].Northing) / 2.0, ytList[i].Heading);

                    ytList.Insert(j, pointB);
                    cnt4 = ytList.Count;
                    i--;
                }
            }

            // Calculate the new points headings based on fore and aft of point - smoother turns
            cnt4 = ytList.Count;
            Vec3[] arr = new Vec3[cnt4];
            cnt4 -= 2;
            ytList.CopyTo(arr);
            ytList.Clear();

            for (int i = 2; i < cnt4; i++)
            {
                Vec3 pt3 = arr[i];
                pt3.Heading = Math.Atan2(arr[i + 1].Easting - arr[i - 1].Easting,
                    arr[i + 1].Northing - arr[i - 1].Northing);
                if (pt3.Heading < 0) pt3.Heading += TWO_PI;
                ytList.Add(pt3);
            }

            // Too late to turn? Vehicle within a few metres of the turn-line crossing means
            // it has reached the headland and can't start the turn (matches the analytic AB
            // path's pivot-to-turn-line check, NOT pivot-to-path-start).
            if (ytList.Count == 0 || Distance(turnLineCrossing, input.PivotPosition) < 3)
            {
                FailCreate("the turn line crossing is within 3 m of the tractor (too late)");
                return false;
            }

            isOutOfBounds = false;
            youTurnPhase = 10;
            return true;
        }

        /// <summary>
        /// Sagitta-style curve turn (Brian Tischler's AOG dev-fork geometry).
        /// Mirrors the omega curve turn's single-call behaviour (find crossing,
        /// build an arc that lands inside the boundary, snap to the turn line),
        /// but replaces the Dubins constant-radius arc with a sagitta offset arc
        /// (<see cref="GetOffsetSemicirclePoints"/>) so the path meets the row
        /// tangentially instead of stepping curvature from 0 to 1/R.
        /// </summary>
        // keyhole: the counter-arc mirrored at the end too (YouTurnType.KeyholeStyle).
        private bool CreateCurveSagittaTurn(YouTurnCreationInput input, double turnOffset, bool keyhole = false)
        {
            // Keep from making turns constantly - wait 1.5 seconds
            if (input.MakeUTurnCounter < 4)
            {
                youTurnPhase = 0;
                return true;
            }

            // Check for valid track mode
            if (input.TrackMode == 64 || input.TrackMode == 32) // waterPivot or bndCurve
            {
                youTurnPhase = 11; // Ignore
                return false;
            }

            // A single sagitta semicircle of radius R reaches at most 2R sideways. Wider rows
            // get AgOpenGPS's wide turn, which follows the turn line between the passes; the
            // omega turn (one shape, square to the track) is the fallback (#544).
            if (Math.Abs(turnOffset) > input.TurnRadius * 2.0)
            {
                return CreateWideOrOmegaTurn(input, turnOffset);
            }

            // Find the crossing point
            if (!FindCurveTurnPoint(input, false))
            {
                FailCreate("no crossing of the turn line ahead");
                return false;
            }

            inClosestTurnPt = new TurnClosePoint(closestTurnPt);
            ytList?.Clear();

            int count = input.IsHeadingSameWay ? -1 : 1;
            int curveIndex = inClosestTurnPt.CurveIndex;

            // Pull the arc back from a full 2R semicircle so it lands exactly on the
            // next row: landing lateral = 2R - pullback, hence pullback = 2R - turnOffset.
            double sagittaPullback = input.TurnRadius * 2.0 - Math.Abs(turnOffset);
            bool isTurningRight = !input.ArcTurnLeft;

            isOutOfBounds = true;
            int stopIfWayOut = 0;
            double head = 0;

            // Walk the start index inward until the generated arc sits inside the turn area
            while (isOutOfBounds)
            {
                stopIfWayOut++;
                isOutOfBounds = false;

                ytList.Clear();
                curveIndex += count;

                if (stopIfWayOut == 300 || curveIndex < 1 || curveIndex > (input.GuidancePoints.Count - 2))
                {
                    // Nowhere along the pass. The sagitta's lead-in swings to the outside of the turn
                    // first, 4 m at this radius onto a pass one radius over (R(1 - cos 60°)), which a
                    // pass along a fence hasn't got: the fence runs with it, so no start fits. AgOpenGPS's
                    // omega turn needs half that room, so it is tried before giving up, as the wide turn
                    // falls back to it. The tractor on the field's edge pass turning in is every field.
                    _logger.LogDebug("[YouTurn] The sagitta arc fitted nowhere along the pass (at best {By:F2} m outside the turn line); the omega turn instead", _outsideBy);
                    ytList.Clear();
                    ytList2.Clear();
                    nextCurve.Clear();
                    youTurnPhase = 0;
                    isOutOfBounds = false;
                    isOutSameCurve = false;
                    arcStart = null;
                    return CreateCurveOmegaTurn(input, turnOffset);
                }

                Vec3 currentPos = input.GuidancePoints[curveIndex];
                if (!input.IsHeadingSameWay) currentPos.Heading += Math.PI;
                if (currentPos.Heading >= TWO_PI) currentPos.Heading -= TWO_PI;
                head = currentPos.Heading;
                if (stopIfWayOut == 1)
                    _logger.LogDebug("[YouTurn] Arc from index {Idx} ({E:F1},{N:F1}) heading {Deg:F0}°, {Side}",
                        curveIndex, currentPos.Easting, currentPos.Northing, head * 180 / Math.PI, isTurningRight ? "right" : "left");

                ytList = keyhole
                    ? SagittaTurnGeometry.BuildKeyhole(currentPos, head, isTurningRight, input.TurnRadius, Math.Abs(turnOffset))
                    : SagittaTurnGeometry.BuildOffsetArc(currentPos, head, isTurningRight, input.TurnRadius, sagittaPullback, Math.PI);
                if (ytList.Count == 0)
                {
                    FailCreate("the sagitta arc has no points");
                    return false;
                }

                isOutOfBounds = OutsideTurnLineBy(input, ytList) > 0;
            }
            inClosestTurnPt.CurveIndex = curveIndex;

            // Remove closely spaced points
            int cnt = ytList.Count;
            for (int i = 1; i < cnt - 2; i++)
            {
                if (DistanceSquared(ytList[i], ytList[i + 1]) < pointSpacing)
                {
                    ytList.RemoveAt(i + 1);
                    i--;
                    cnt = ytList.Count;
                }
            }

            // Snap the turn to the turn line
            ytList = MoveTurnInsideTurnLine(input, ytList, head, false, false);
            if (ytList.Count == 0)
            {
                FailCreate("the arc could not be moved inside the turn line");
                return false;
            }

            // Add the curve-following entry/exit legs (single-call: see CompleteCurveTurn).
            return CompleteCurveTurn(input);
        }

        /// <summary>
        /// Rows wider than twice the turn radius (#544): AgOpenGPS's wide turn, built in its
        /// three phases here in one call (<see cref="CreateTurn"/> starts every plan at phase 0),
        /// and the omega turn when the wide one can't be built (a corner, a boundary the arcs
        /// don't fit in). The wide turn is a quarter circle out of the current pass, tangent to
        /// the turn line, the turn line itself, and a quarter circle into the next pass, so the
        /// distance from the boundary holds along the whole turn whatever the headland's angle;
        /// the omega is one shape square to the track, pushed out until it touches the turn
        /// line at one point, which on an angled headland starts too late on one side and too
        /// early on the other.
        /// </summary>
        private bool CreateWideOrOmegaTurn(YouTurnCreationInput input, double turnOffset)
        {
            youTurnPhase = 0;
            for (int phase = 0; phase < 3 && youTurnPhase == phase; phase++)
            {
                if (!CreateCurveWideTurn(input, turnOffset)) break;
            }
            if (youTurnPhase == 10 && ytList.Count > 0) return true;

            _logger.LogDebug("[YouTurn] Wide turn not built (phase {Phase}); the omega turn instead", youTurnPhase);
            ytList.Clear();
            ytList2.Clear();
            nextCurve.Clear();
            youTurnPhase = 0;
            isOutOfBounds = false;
            isOutSameCurve = false;
            arcStart = null;
            return CreateCurveOmegaTurn(input, turnOffset);
        }

        private bool CreateCurveWideTurn(YouTurnCreationInput input, double turnOffset)
        {
            // Keep from making turns constantly
            if (input.MakeUTurnCounter < 4)
            {
                youTurnPhase = 0;
                return true;
            }

            // Check for valid track mode
            if (input.TrackMode == 64 || input.TrackMode == 32) // waterPivot or bndCurve
            {
                youTurnPhase = 11; // Ignore
                return false;
            }

            double head = 0;
            int count = input.IsHeadingSameWay ? -1 : 1;

            switch (youTurnPhase)
            {
                case 0:
                    // Create first semicircle
                    if (!FindCurveTurnPoint(input, false))
                    {
                        if (input.TrackMode == 32 || input.TrackMode == 64) // waterPivot or bndCurve
                            youTurnPhase = 11; // Ignore
                        else
                            FailCreate("wide turn: no crossing of the turn line ahead");
                        return false;
                    }

                    inClosestTurnPt = new TurnClosePoint(closestTurnPt);
                    startOfTurnPt = new TurnClosePoint(inClosestTurnPt);

                    int stopIfWayOut = 0;
                    isOutOfBounds = true;

                    while (isOutOfBounds)
                    {
                        isOutOfBounds = false;
                        stopIfWayOut++;

                        Vec3 currentPos = input.GuidancePoints[inClosestTurnPt.CurveIndex];

                        head = currentPos.Heading;
                        if (!input.IsHeadingSameWay) head += Math.PI;
                        if (head > TWO_PI) head -= TWO_PI;
                        currentPos.Heading = head;

                        // Creates half a circle starting at the crossing point
                        ytList.Clear();
                        ytList.Add(currentPos);

                        // Taken from Dubins
                        while (Math.Abs(head - currentPos.Heading) < Math.PI)
                        {
                            // Update the position
                            currentPos.Easting += pointSpacing * Math.Sin(currentPos.Heading);
                            currentPos.Northing += pointSpacing * Math.Cos(currentPos.Heading);

                            // Which way are we turning?
                            double turnParameter = input.ArcTurnLeft ? -1.0 : 1.0;

                            // Update the heading
                            currentPos.Heading += (pointSpacing / input.TurnRadius) * turnParameter;

                            // Add the new coordinate
                            ytList.Add(currentPos);
                        }

                        int cnt4 = ytList.Count;
                        if (cnt4 == 0)
                        {
                            FailCreate("wide turn: the entry arc has no points");
                            return false;
                        }

                        // Are we out of bounds?
                        for (int j = 0; j < cnt4; j += 2)
                        {
                            if (input.IsPointInsideTurnArea(ytList[j]) != 0)
                            {
                                isOutOfBounds = true;
                                break;
                            }
                        }

                        // First check if not out of bounds
                        if (!isOutOfBounds)
                        {
                            ytList = MoveTurnInsideTurnLine(input, ytList, head, true, false);
                            if (ytList.Count == 0)
                            {
                                FailCreate("wide turn: the entry arc could not be moved inside the turn line");
                                return false;
                            }
                            youTurnPhase = 1;
                            return true;
                        }

                        if (stopIfWayOut == 300 || inClosestTurnPt.CurveIndex < 1 || inClosestTurnPt.CurveIndex > (input.GuidancePoints.Count - 2))
                        {
                            FailCreate("wide turn: the entry arc never fitted inside the turn line");
                            return false;
                        }

                        // Keep moving infield till pattern is all inside
                        inClosestTurnPt.CurveIndex = inClosestTurnPt.CurveIndex + count;
                        var closePt = inClosestTurnPt.ClosePt;
                        closePt = input.GuidancePoints[inClosestTurnPt.CurveIndex];
                        inClosestTurnPt.ClosePt = closePt;

                        // Set the flag to Critical stop machine
                        if (Distance(ytList[0], input.PivotPosition) < 3)
                        {
                            FailCreate("wide turn: the entry arc starts within 3 m of the tractor (too late)");
                            return false;
                        }
                    }

                    return false;

                case 1:
                    // Build the next line: the pass the turn lands on, by the one formula every
                    // pass uses (the same as the omega's CompleteCurveTurn).
                    nextCurve = BuildNewOffsetCurveList(input, NextPassDistAway(input));

                    // Going with or against boundary?
                    bool isTurnLineSameWay = true;
                    double headingDifference = Math.Abs(inClosestTurnPt.TurnLineHeading - ytList[ytList.Count - 1].Heading);
                    if (headingDifference > PI_BY_2 && headingDifference < 3 * PI_BY_2) isTurnLineSameWay = false;

                    if (!FindCurveOutTurnPoint(nextCurve, startOfTurnPt, isTurnLineSameWay))
                    {
                        FailCreate("wide turn: the next pass does not cross the turn line");
                        return false;
                    }
                    outClosestTurnPt = new TurnClosePoint(closestTurnPt);

                    // Move the turn inside of turnline
                    isOutOfBounds = true;
                    while (isOutOfBounds)
                    {
                        isOutOfBounds = false;
                        Vec3 currentPos = nextCurve[outClosestTurnPt.CurveIndex];

                        head = currentPos.Heading;
                        if ((!input.IsHeadingSameWay && !isOutSameCurve) || (input.IsHeadingSameWay && isOutSameCurve)) head += Math.PI;
                        if (head > TWO_PI) head -= TWO_PI;
                        currentPos.Heading = head;

                        ytList2.Clear();
                        ytList2.Add(currentPos);

                        while (Math.Abs(head - currentPos.Heading) < Math.PI)
                        {
                            currentPos.Easting += pointSpacing * Math.Sin(currentPos.Heading);
                            currentPos.Northing += pointSpacing * Math.Cos(currentPos.Heading);
                            double turnParameter = input.ArcTurnLeft ? 1.0 : -1.0;
                            currentPos.Heading += (pointSpacing / input.TurnRadius) * turnParameter;
                            ytList2.Add(currentPos);
                        }

                        int cnt3 = ytList2.Count;
                        if (cnt3 == 0)
                        {
                            FailCreate("wide turn: the exit arc has no points");
                            return false;
                        }

                        for (int j = 0; j < cnt3; j += 2)
                        {
                            if (input.IsPointInsideTurnArea(ytList2[j]) != 0)
                            {
                                isOutOfBounds = true;
                                break;
                            }
                        }

                        if (!isOutOfBounds)
                        {
                            ytList2 = MoveTurnInsideTurnLine(input, ytList2, head, true, true);
                            if (ytList2.Count == 0)
                            {
                                FailCreate("wide turn: the exit arc could not be moved inside the turn line");
                                return false;
                            }
                            youTurnPhase = 2;
                            return true;
                        }

                        if (outClosestTurnPt.CurveIndex < 1 || outClosestTurnPt.CurveIndex > (nextCurve.Count - 2))
                        {
                            FailCreate("wide turn: the exit arc never fitted inside the turn line");
                            return false;
                        }

                        if (!isOutSameCurve) outClosestTurnPt.CurveIndex = outClosestTurnPt.CurveIndex + count;
                        else outClosestTurnPt.CurveIndex = outClosestTurnPt.CurveIndex - count;

                        var outPt = outClosestTurnPt.ClosePt;
                        outPt = nextCurve[outClosestTurnPt.CurveIndex];
                        outClosestTurnPt.ClosePt = outPt;
                    }
                    return false;

                case 2:
                    // Bind the two turns together
                    int cnt1 = ytList.Count;
                    int cnt2 = ytList2.Count;

                    bool isFirstTurnLineSameWay = true;
                    double firstHeadingDifference = Math.Abs(inClosestTurnPt.TurnLineHeading - ytList[ytList.Count - 1].Heading);
                    if (firstHeadingDifference > PI_BY_2 && firstHeadingDifference < 3 * PI_BY_2) isFirstTurnLineSameWay = false;

                    // The turn line is walked with its outside corners rounded to the turn radius
                    // (WalkedTurnLine): walked corner to corner, a tip of the field turned the path
                    // 135° in 2 m, which no tractor follows (the farm job harness, 30 Nov 2026).
                    var walked = WalkedTurnLine(input, ytList[cnt1 - 1], ytList[0].Heading, inClosestTurnPt,
                        ytList2[cnt2 - 1], ytList2[0].Heading + Math.PI, outClosestTurnPt, isFirstTurnLineSameWay,
                        out bool acrossANeck);
                    FindInnerTurnPoints(ytList[cnt1 - 1], ytList[0].Heading, inClosestTurnPt, isFirstTurnLineSameWay, walked);
                    TurnClosePoint startClosestTurnPt = new TurnClosePoint(closestTurnPt);

                    FindInnerTurnPoints(ytList2[cnt2 - 1], ytList2[0].Heading + Math.PI, outClosestTurnPt, !isFirstTurnLineSameWay, walked);
                    TurnClosePoint goalClosestTurnPt = new TurnClosePoint(closestTurnPt);
                    if (walked != null && (startClosestTurnPt.TurnLineIndex < 0 || goalClosestTurnPt.TurnLineIndex < 0
                        || startClosestTurnPt.TurnLineNum != goalClosestTurnPt.TurnLineNum))
                    {
                        // An arc's end the rounded line is not across from: the turn line as it is.
                        walked = null;
                        FindInnerTurnPoints(ytList[cnt1 - 1], ytList[0].Heading, inClosestTurnPt, isFirstTurnLineSameWay);
                        startClosestTurnPt = new TurnClosePoint(closestTurnPt);
                        FindInnerTurnPoints(ytList2[cnt2 - 1], ytList2[0].Heading + Math.PI, outClosestTurnPt, !isFirstTurnLineSameWay);
                        goalClosestTurnPt = new TurnClosePoint(closestTurnPt);
                    }

                    if (startClosestTurnPt.TurnLineNum != goalClosestTurnPt.TurnLineNum)
                    {
                        FailCreate("wide turn: the two arcs are on different turn lines");
                        return false;
                    }

                    // Where the walk along the turn line leaves the first arc and joins the second (the
                    // arc's last point and the other arc's first), measured once the legs are on.
                    int joinFrom = -1, joinTo = -1;
                    if (startClosestTurnPt.TurnLineIndex == goalClosestTurnPt.TurnLineIndex)
                    {
                        for (int a = 0; a < cnt2; cnt2--)
                        {
                            ytList.Add(ytList2[cnt2 - 1]);
                        }
                    }
                    else
                    {
                        Vec3 tPoint = new Vec3();
                        var walkLine = walked ?? input.BoundaryTurnLines[startClosestTurnPt.TurnLineNum].Points;
                        int turnCount = walkLine.Count;

                        // The turn line is walked the shorter way from the first arc to the second
                        // (ours). AgOpenGPS takes the way from the turn line's heading where the PASS
                        // crosses it, against the first arc's end (CYouTurn.cs:703-705), and the count
                        // of points the shorter way (CYouTurn.cs:737-749).
                        // Where the field ends in an acute corner the first arc, seated back from
                        // the end of the pass, meets the side's turn line, not the end's: the way
                        // read at the end's led into the corner, and the path came straight back
                        // out of it (a tester's field, 25 Nov 2026: 27 m into the tip and back).
                        bool walkForward = WalkTurnLineForward(walkLine, startClosestTurnPt, goalClosestTurnPt, out int loops);

                        if (walkForward)
                        {
                            for (int i = 0; i < loops; i++)
                            {
                                if ((startClosestTurnPt.TurnLineIndex + 1) >= turnCount) startClosestTurnPt.TurnLineIndex = -1;
                                tPoint = walkLine[startClosestTurnPt.TurnLineIndex + 1];
                                startClosestTurnPt.TurnLineIndex++;
                                if (startClosestTurnPt.TurnLineIndex >= turnCount)
                                    startClosestTurnPt.TurnLineIndex = 0;
                                ytList.Add(tPoint);
                            }
                        }
                        else
                        {
                            for (int i = 0; i < loops; i++)
                            {
                                tPoint = walkLine[startClosestTurnPt.TurnLineIndex];
                                startClosestTurnPt.TurnLineIndex--;
                                if (startClosestTurnPt.TurnLineIndex == -1)
                                    startClosestTurnPt.TurnLineIndex = turnCount - 1;
                                ytList.Add(tPoint);
                            }
                        }

                        int walkedTo = ytList.Count;
                        for (int a = 0; a < cnt2; cnt2--)
                        {
                            ytList.Add(ytList2[cnt2 - 1]);
                        }

                        // The walk along the outer turn line, with an arc's last and first point each
                        // side, bending tighter than the radius: no wide turn (the omega is tried
                        // instead; ours). The rounding keeps the walk itself from bending tighter, but
                        // the arcs are seated against the turn line as it is, and an arc that reaches
                        // into a corner the rounding cuts off (its end outside the rounded line) is
                        // walked from on the line as it is, round that corner: at a 90° tip with a
                        // 5.4 m radius the arc into the tip and the walk on round it bent at 1.75 m
                        // once smoothed. So are two arcs across from two pieces of the rounded line, a
                        // neck narrower than twice the radius between them. This slice leaves the joins
                        // themselves out (their 2 m chords run off it), and a walk under 4 m long has
                        // no point measured in it at all: the joins are measured too, once the legs are
                        // on (below).
                        if (startClosestTurnPt.TurnLineNum == 0)
                        {
                            int from = Math.Max(0, cnt1 - 2), to = Math.Min(ytList.Count, walkedTo + 2);
                            double bend = TightestBend(ytList.GetRange(from, to - from));
                            if (bend < WalkBendShare * input.TurnRadius)
                            {
                                FailCreate(acrossANeck
                                    ? $"wide turn: walked through a neck narrower than twice the radius, it bends at {bend:F1} m"
                                    : $"wide turn: the walk along the turn line from the arcs bends at {bend:F1} m, tighter than the radius");
                                return false;
                            }
                        }
                        joinFrom = cnt1 - 1;
                        joinTo = walkedTo;
                    }

                    // Too late to turn? The tractor within a few metres of where the pass crosses
                    // the turn line has reached the headland (as CompleteCurveTurn; the legs added
                    // next reach back towards it, so the path's first point is no measure).
                    if (Distance(startOfTurnPt.ClosePt, input.PivotPosition) < 3)
                    {
                        FailCreate("wide turn: the turn starts within 3 m of the tractor (too late)");
                        return false;
                    }

                    // The legs start where the arcs really are: the crossing indexes were walked
                    // inward until the arcs fit and the arcs then moved back out to the turn line.
                    inClosestTurnPt.CurveIndex = NearestIndex(input.GuidancePoints, ytList[0]);
                    outClosestTurnPt.CurveIndex = NearestIndex(nextCurve, ytList[ytList.Count - 1]);
                    if (!AddCurveSequenceLines(input)) return false;

                    // The joins of the walk to the arcs, with the arcs and the legs along the two passes
                    // round them for the 2 m chords (TightestBendAt): an arc slid short has the chord in
                    // the leg, on a curve's bend too, and a leg that ran off its pass's end is carried on
                    // straight. A join that can't be measured (NaN) or bends tighter than JoinBendShare
                    // of the radius makes no wide turn (ours). Not 0.9 there: the raw joins of an arc to
                    // the line read 0.71 to 0.84 of the radius in turns the smoothing then drives at the
                    // radius; the walks refused read 0.26 to 0.4.
                    if (joinFrom >= 0)
                    {
                        int shift = _entryLegPoints + 1;
                        double atJoins = TightestBendAt(WithStraightEnds(ytList, 3), joinFrom + shift, joinTo + shift);
                        if (!(atJoins >= JoinBendShare * input.TurnRadius))
                        {
                            FailCreate(double.IsNaN(atJoins)
                                ? "wide turn: the walk along the turn line is too short to measure where it joins the arcs"
                                : $"wide turn: the walk along the turn line joins the arcs bending at {atJoins:F1} m, tighter than the radius");
                            return false;
                        }
                    }

                    double distance;
                    int cnt = ytList.Count;
                    for (int i = 1; i < cnt - 2; i++)
                    {
                        int j = i + 1;
                        if (j == cnt - 1) continue;
                        distance = DistanceSquared(ytList[i], ytList[j]);
                        if (distance > 1)
                        {
                            Vec3 pointB = new Vec3((ytList[i].Easting + ytList[j].Easting) / 2.0,
                                (ytList[i].Northing + ytList[j].Northing) / 2.0, ytList[i].Heading);
                            ytList.Insert(j, pointB);
                            cnt = ytList.Count;
                            i--;
                        }
                    }

                    cnt = ytList.Count;
                    Vec3[] arr = new Vec3[cnt];
                    cnt -= 2;
                    ytList.CopyTo(arr);
                    ytList.Clear();

                    for (int i = 2; i < cnt; i++)
                    {
                        Vec3 pt3 = arr[i];
                        pt3.Heading = Math.Atan2(arr[i + 1].Easting - arr[i - 1].Easting,
                            arr[i + 1].Northing - arr[i - 1].Northing);
                        if (pt3.Heading < 0) pt3.Heading += TWO_PI;
                        ytList.Add(pt3);
                    }

                    isOutOfBounds = false;
                    youTurnPhase = 10;
                    ytList2.Clear();
                    return true;
            }

            return true;
        }

        /// <summary>The index of the point in <paramref name="points"/> nearest to <paramref name="p"/>.</summary>
        private static int NearestIndex(List<Vec3> points, Vec3 p)
        {
            int best = 0;
            double bestSq = double.MaxValue;
            for (int i = 0; i < points.Count; i++)
            {
                double dSq = DistanceSquared(points[i], p);
                if (dSq < bestSq) { bestSq = dSq; best = i; }
            }
            return best;
        }

        /// <summary>
        /// The offset from the base reference to the pass the turn lands on. The one formula every
        /// consumer of a pass uses: widthMinusOverlap × pathsAway + edge offset + nudge + the tool
        /// shift (PassGeometry), so the exit leg is byte-aligned with the cyan line and the line the
        /// tractor steers after the turn. The pass count comes from the planned turn's width
        /// (TurnOffset), not the skip setting: snake, alternative and skip-worked turns pick their
        /// own target pass, and skip-and-fill forces the skip to at least 1 (#411). With a tool
        /// offset the tractor steers beside the pass, on the other side after the turn (#446):
        /// TurnOffset is the tractor's sideways move, the passes apart plus twice the tool shift,
        /// signed in the turn direction (IsTurnLeft): negative when the tool offset carries the
        /// tractor's line to the other side.
        /// </summary>
        private static double NextPassDistAway(YouTurnCreationInput input)
        {
            double widthMinusOverlap = input.ToolWidth - input.ToolOverlap;
            double toolShift = input.IsHeadingSameWay ? input.ToolOffset : -input.ToolOffset;
            int side = (input.IsTurnLeft ^ input.IsHeadingSameWay) ? 1 : -1;
            int passes = input.TurnOffset != 0 && widthMinusOverlap > 0
                ? Math.Max(1, (int)Math.Round((input.TurnOffset - 2 * toolShift * side) / widthMinusOverlap))
                : input.RowSkipsWidth + 1;
            int passDelta = side * passes;
            return widthMinusOverlap * (input.HowManyPathsAway + passDelta) + input.PassEdgeOffset + input.NudgeDistance + toolShift;
        }

        private bool CreateKStyleTurnCurve(YouTurnCreationInput input, double turnOffset)
        {
            double pointSpacing = input.TurnRadius * 0.1;

            int turnIndex = input.IsPointInsideTurnArea(input.PivotPosition);
            if (input.MakeUTurnCounter < 4 || turnIndex != 0)
            {
                youTurnPhase = 0;
                return true;
            }

            if (!FindCurveTurnPoint(input, true))
            {
                FailCreate("K turn: no crossing of the turn line ahead");
                return false;
            }

            // Save a copy
            inClosestTurnPt = new TurnClosePoint(closestTurnPt);

            ytList.Clear();

            int count = input.IsHeadingSameWay ? -1 : 1;
            int curveIndex = inClosestTurnPt.CurveIndex + count;

            bool pointOutOfBnd = true;
            int stopIfWayOut = 0;

            double head = 0;

            while (pointOutOfBnd)
            {
                stopIfWayOut++;
                pointOutOfBnd = false;

                // Creates half a circle starting at the crossing point
                ytList.Clear();
                if (curveIndex >= input.GuidancePoints.Count || curveIndex < 0)
                {
                    FailCreate("K turn: the start index is off the pass");
                    return false;
                }
                Vec3 currentPos = input.GuidancePoints[curveIndex];

                curveIndex += count;

                if (!input.IsHeadingSameWay) currentPos.Heading += Math.PI;
                if (currentPos.Heading >= TWO_PI) currentPos.Heading -= TWO_PI;

                ytList.Add(currentPos);

                while (Math.Abs(ytList[0].Heading - currentPos.Heading) < 2.2)
                {
                    // Update the position of the car
                    currentPos.Easting += pointSpacing * Math.Sin(currentPos.Heading);
                    currentPos.Northing += pointSpacing * Math.Cos(currentPos.Heading);

                    // Which way are we turning?
                    double turnParameter = input.ArcTurnLeft ? -1.0 : 1.0;

                    // Update the heading
                    currentPos.Heading += (pointSpacing / input.TurnRadius) * turnParameter;

                    // Add the new coordinate to the path
                    ytList.Add(currentPos);
                }

                for (int i = 0; i < ytList.Count; i++)
                {
                    if (input.IsPointInsideTurnArea(ytList[i]) != 0)
                    {
                        pointOutOfBnd = true;
                        break;
                    }
                }
            }

            // Move out
            head = ytList[0].Heading;
            double cosHead = Math.Cos(head) * 0.1;
            double sinHead = Math.Sin(head) * 0.1;
            Vec3[] arr2 = new Vec3[ytList.Count];
            ytList.CopyTo(arr2);
            ytList.Clear();

            // Step 2 move the turn inside with steps of 0.1 meter
            int j = 0;
            pointOutOfBnd = false;

            while (!pointOutOfBnd)
            {
                stopIfWayOut++;
                pointOutOfBnd = false;

                for (int i = 0; i < arr2.Length; i++)
                {
                    arr2[i].Easting += sinHead;
                    arr2[i].Northing += cosHead;
                }

                for (j = 0; j < arr2.Length; j++)
                {
                    int bob = input.IsPointInsideTurnArea(arr2[j]);
                    if (bob != 0)
                    {
                        pointOutOfBnd = true;
                        break;
                    }
                }

                if (stopIfWayOut == 300 || Distance(arr2[0], input.PivotPosition) < 6)
                {
                    // For some reason it doesn't go inside boundary, return empty list
                    return false;
                }
            }

            ytList.AddRange(arr2);

            // Add start extension from curve points
            curveIndex -= count;

            // Now we go the other way to turn round
            head = ytList[0].Heading;
            head -= Math.PI;
            if (head < -Math.PI) head += TWO_PI;
            if (head > Math.PI) head -= TWO_PI;

            if (head >= TWO_PI) head -= TWO_PI;
            else if (head < 0) head += TWO_PI;

            // Add the tail to first turn
            head = ytList[ytList.Count - 1].Heading;

            Vec3 pt = new Vec3();
            for (int i = 1; i <= (int)(3 * turnOffset); i++)
            {
                pt.Easting = ytList[ytList.Count - 1].Easting + (Math.Sin(head) * 0.5);
                pt.Northing = ytList[ytList.Count - 1].Northing + (Math.Cos(head) * 0.5);
                pt.Heading = 0;
                ytList.Add(pt);
            }

            // Leading in line of turn
            for (int i = 0; i < 4; i++)
            {
                ytList.Insert(0, input.GuidancePoints[curveIndex + i * count]);
            }

            // Fill in the gaps
            double distance;

            int cnt = ytList.Count;
            for (int i = 1; i < cnt - 2; i++)
            {
                j = i + 1;
                if (j == cnt - 1) continue;
                distance = DistanceSquared(ytList[i], ytList[j]);
                if (distance > 1)
                {
                    Vec3 pointB = new Vec3((ytList[i].Easting + ytList[j].Easting) / 2.0,
                        (ytList[i].Northing + ytList[j].Northing) / 2.0, ytList[i].Heading);

                    ytList.Insert(j, pointB);
                    cnt = ytList.Count;
                    i--;
                }
            }

            // Calculate line headings
            Vec3[] arr = new Vec3[ytList.Count];
            ytList.CopyTo(arr);
            ytList.Clear();

            for (int i = 0; i < arr.Length - 1; i++)
            {
                arr[i].Heading = Math.Atan2(arr[i + 1].Easting - arr[i].Easting, arr[i + 1].Northing - arr[i].Northing);
                if (arr[i].Heading < 0) arr[i].Heading += TWO_PI;
                ytList.Add(arr[i]);
            }

            isOutOfBounds = false;
            youTurnPhase = 10;

            return true;
        }

        #endregion


        #region Helper Methods - Turn Point Finding

        private bool FindCurveTurnPoint(YouTurnCreationInput input, bool useAlternateHeading)
        {
            // Find closest AB Curve point that will cross and go out of bounds
            int count = input.IsHeadingSameWay ? 1 : -1;
            int turnNum = 99;
            int j;

            closestTurnPt = new TurnClosePoint();

            bool loop = input.TrackMode == 32 || input.TrackMode == 64; // bndCurve or waterPivot

            // The end of the pass as the input found it (PassEnds.Find, the same end the state
            // machine measured its distance to); tried again with the turn lines moved in, seated
            // back from the end the first try found, at the moved line's crossing nearest to it
            // (see TurnLineEndIndex). The walk below is for an input without it.
            if (TurnLineEndOnRetry(input, count) is int end)
            {
                closestTurnPt.CurveIndex = end - count;
                closestTurnPt.TurnLineNum = turnNum = Math.Clamp(input.IsPointInsideTurnArea(input.GuidancePoints[end]),
                    0, input.BoundaryTurnLines.Count - 1);
                turnLineEndIndex = end;
                j = -1; // no search
            }
            else
                j = input.CurrentLocationIndex;

            // The end of the pass is the first point outside after the pass has been inside: the
            // tractor driving in over the turn line (the start of a job) is outside at first, and
            // the point under it is where the pass begins, not where it ends.
            bool seenInside = false;

            for (; j > 0 && j < input.GuidancePoints.Count; j += count)
            {
                if (j < 0)
                {
                    if (loop)
                    {
                        loop = false;
                        j = input.GuidancePoints.Count;
                        continue;
                    }
                    break;
                }
                else if (j >= input.GuidancePoints.Count)
                {
                    if (loop)
                    {
                        loop = false;
                        j = -1;
                        continue;
                    }
                    break;
                }

                int turnIndex = input.IsPointInsideTurnArea(input.GuidancePoints[j]);
                if (turnIndex == 0) seenInside = true;
                else if (seenInside)
                {
                    // IsPointInsideTurnArea returns 0 = inside, non-zero = outside as a FLAG
                    // (the AgOpenWeb lambda returns 1), NOT a boundary index. The turn line to
                    // intersect is the boundary the curve crossed; AgOpenWeb models a single
                    // turn boundary, so clamp into BoundaryTurnLines range — using the raw flag
                    // as an index threw IndexOutOfRange (BoundaryTurnLines[1] with one entry).
                    int boundaryIndex = Math.Min(turnIndex, input.BoundaryTurnLines.Count - 1);
                    if (boundaryIndex < 0) boundaryIndex = 0;
                    closestTurnPt.CurveIndex = j - count;
                    closestTurnPt.TurnLineNum = boundaryIndex;
                    turnNum = boundaryIndex;
                    turnLineEndIndex = j;
                    break;
                }
            }

            if (turnNum < 0)
            {
                closestTurnPt.TurnLineNum = 0;
                turnNum = 0;
            }
            else if (turnNum == 99)
            {
                // Curve does not cross a boundary
                return false;
            }

            if (closestTurnPt.CurveIndex == -1)
            {
                return false;
            }

            // Find exact intersection with turn line (including closing segment)
            var turnLinePoints = input.BoundaryTurnLines[turnNum].Points;
            for (int i = 0; i < turnLinePoints.Count; i++)
            {
                int nextI = (i + 1) % turnLinePoints.Count;  // Wrap around for closing segment
                int res = GetLineIntersection(
                        turnLinePoints[i].Easting,
                        turnLinePoints[i].Northing,
                        turnLinePoints[nextI].Easting,
                        turnLinePoints[nextI].Northing,

                        input.GuidancePoints[closestTurnPt.CurveIndex].Easting,
                        input.GuidancePoints[closestTurnPt.CurveIndex].Northing,
                        input.GuidancePoints[closestTurnPt.CurveIndex + count].Easting,
                        input.GuidancePoints[closestTurnPt.CurveIndex + count].Northing,

                         ref iE, ref iN);

                if (res == 1)
                {
                    var closePt = closestTurnPt.ClosePt;
                    closePt.Easting = iE;
                    closePt.Northing = iN;

                    if (useAlternateHeading)
                    {
                        double hed = Math.Atan2(turnLinePoints[nextI].Easting - turnLinePoints[i].Easting,
                            turnLinePoints[nextI].Northing - turnLinePoints[i].Northing);
                        if (hed < 0) hed += TWO_PI;
                        closePt.Heading = hed;
                        closestTurnPt.ClosePt = closePt;
                        closestTurnPt.TurnLineIndex = i;
                    }
                    else
                    {
                        closePt.Heading = input.GuidancePoints[closestTurnPt.CurveIndex].Heading;
                        closestTurnPt.ClosePt = closePt;
                        closestTurnPt.TurnLineIndex = i;
                        closestTurnPt.TurnLineNum = turnNum;
                        closestTurnPt.TurnLineHeading = turnLinePoints[i].Heading;
                        if (!input.IsHeadingSameWay && closestTurnPt.CurveIndex > 0) closestTurnPt.CurveIndex--;
                    }
                    break;
                }
            }

            return closestTurnPt.TurnLineIndex != -1 && closestTurnPt.CurveIndex != -1;
        }

        /// <summary>
        /// The end of the pass from <see cref="YouTurnCreationInput.TurnLineEndIndex"/>: on a first
        /// try the end itself (its point outside, the one before it inside); on a try with the turn
        /// lines moved in, walking back from the end the first try found towards the tractor, the
        /// first point of the run of points outside the moved turn area that reaches that end. Null
        /// without the index, or when that end is not ahead on this pass or not outside the turn area.
        /// The moved line only seats the turn further back. Where the fence comes in beside the pass
        /// (a narrowing of the field the pass runs past, inside the turn line all the way), the line
        /// moved in crosses the pass there, and the first crossing ahead was that one: a field with an
        /// 8 m boom near a hard fence at the far end had its turn line moved in 5 m, and the turn was
        /// made 260 m before the end, beside the narrowing, landing on the next pass 16 m after its
        /// edge entered the crop, which was never worked.
        /// </summary>
        private static int? TurnLineEndOnRetry(YouTurnCreationInput input, int count)
        {
            if (input.TurnLineEndIndex is not int end) return null;
            var pts = input.GuidancePoints;
            int from = input.CurrentLocationIndex;
            if (end <= 0 || end >= pts.Count || (end - from) * count <= 0) return null;
            if (input.IsPointInsideTurnArea(pts[end]) == 0) return null;
            int j = end;
            while (j != from && j - count > 0 && j - count < pts.Count && input.IsPointInsideTurnArea(pts[j - count]) != 0)
                j -= count;
            return j;
        }

        private List<Vec3> MoveTurnInsideTurnLine(YouTurnCreationInput input, List<Vec3> uTurnList, double head, bool deleteSecondHalf, bool invertHeading)
        {
            // Step 1 make array out of the list so that we can modify the position
            double cosHead = Math.Cos(head);
            double sinHead = Math.Sin(head);
            int cnt = uTurnList.Count;
            Vec3[] arr2 = new Vec3[cnt];
            uTurnList.CopyTo(arr2);
            uTurnList.Clear();

            semiCircleIndex = -1;
            // Step 2 move the turn inside with steps of 1 meter
            bool pointOutOfBnd = isOutOfBounds;
            int j = 0;
            int stopIfWayOut = 0;
            while (pointOutOfBnd)
            {
                stopIfWayOut++;
                pointOutOfBnd = false;

                for (int i = 0; i < cnt; i++)
                {
                    arr2[i].Easting -= sinHead;
                    arr2[i].Northing -= cosHead;
                }

                for (; j < cnt; j += 1)
                {
                    int result = input.IsPointInsideTurnArea(arr2[j]);
                    if (result != 0)
                    {
                        pointOutOfBnd = true;
                        if (j > 0) j--;
                        break;
                    }
                }

                double distToVehicle = Distance(arr2[0], input.PivotPosition);
                if (stopIfWayOut == 1000 || distToVehicle < 3)
                {
                    // For some reason it doesn't go inside boundary, return empty list
                    return uTurnList;
                }
            }

            // Step 3, we are now inside turnline, move the turn forward until it hits the turnfence in steps of 0.1 meters
            while (!pointOutOfBnd)
            {
                for (int i = 0; i < cnt; i++)
                {
                    arr2[i].Easting += (sinHead * 0.1);
                    arr2[i].Northing += (cosHead * 0.1);
                }

                for (int a = 0; a < cnt; a++)
                {
                    if (input.IsPointInsideTurnArea(arr2[a]) != 0)
                    {
                        semiCircleIndex = a;
                        pointOutOfBnd = true;
                        break;
                    }
                }
            }

            // Step 4, Should we delete the points after the one that is outside? and where the points made in the wrong direction?
            for (int i = 0; i < cnt; i++)
            {
                if (i == semiCircleIndex && deleteSecondHalf)
                    break;
                if (invertHeading) arr2[i].Heading += Math.PI;
                if (arr2[i].Heading >= TWO_PI) arr2[i].Heading -= TWO_PI;
                else if (arr2[i].Heading < 0) arr2[i].Heading += TWO_PI;
                uTurnList.Add(arr2[i]);
            }

            // We have successfully moved the turn inside
            isOutOfBounds = false;

            return uTurnList;
        }

        // How many points the entry leg put before the first arc in the last AddCurveSequenceLines.
        private int _entryLegPoints;

        private bool AddCurveSequenceLines(YouTurnCreationInput input)
        {
            // Leg length in METRES (user's UTurnExtension, or a headland-derived default).
            double legLength;
            if (input.LegLength > 0)
            {
                legLength = input.LegLength;
            }
            else
            {
                legLength = input.HeadlandWidth * input.YouTurnLegExtensionMultiplier;
                double minLegLength = input.TurnRadius * 2.0;
                if (legLength < minLegLength) legLength = minLegLength;
            }

            bool sameWay = input.IsHeadingSameWay;

            // Entry leg: walk the current pass inward from the arc start for legLength METRES.
            arcStart = ytList[0];
            int before = ytList.Count;
            WalkLegByDistance(input.GuidancePoints, ytList[0], inClosestTurnPt.CurveIndex,
                sameWay ? -1 : 1, legLength, insertFront: true);
            _entryLegPoints = ytList.Count - before;

            // Exit leg: walk the destination pass outward from the arc end for legLength METRES.
            bool outSameWay = isOutSameCurve ? !sameWay : sameWay;
            WalkLegByDistance(nextCurve, ytList[ytList.Count - 1], outClosestTurnPt.CurveIndex,
                outSameWay ? -1 : 1, legLength, insertFront: false);

            return true;
        }

        /// <summary>
        /// Appends/prepends points along <paramref name="points"/> starting at
        /// <paramref name="start"/>/<paramref name="idx"/> until <paramref name="length"/>
        /// METRES have been covered (interpolating the final point), then stops. Mirrors
        /// AgOpen/Twol AddCurveSequenceLines: walks by accumulated DISTANCE, not a fixed point
        /// count — so the leg is the right length regardless of curve point spacing (a 2 m
        /// densified AB line and a 1 m curve both yield a legLength-metre leg). Stops cleanly
        /// if it runs off the end rather than failing the whole turn.
        /// </summary>
        private void WalkLegByDistance(List<Vec3> points, Vec3 start, int idx, int step,
            double length, bool insertFront)
        {
            if (points == null || points.Count == 0) return;
            // The arc was seated by MoveTurnInsideTurnLine after the curve index was taken, so
            // the nearest curve point can lie beyond the seated arc start (or end): a leg
            // beginning there doubled back up to a metre into the arc, a fold the path kept.
            // Skip the points that lie behind the start, against the direction the leg walks.
            while (idx >= 0 && idx < points.Count && idx + step >= 0 && idx + step < points.Count)
            {
                double walkE = points[idx + step].Easting - points[idx].Easting;
                double walkN = points[idx + step].Northing - points[idx].Northing;
                double toE = points[idx].Easting - start.Easting;
                double toN = points[idx].Northing - start.Northing;
                if (toE * walkE + toN * walkN >= 0) break;
                idx += step;
            }
            double distSoFar = 0;
            Vec3 point = start;
            while (true)
            {
                if (idx < 0 || idx >= points.Count) return; // ran off the end — stop the leg
                double dE = point.Easting - points[idx].Easting;
                double dN = point.Northing - points[idx].Northing;
                double seg = Math.Sqrt(dE * dE + dN * dN);

                if (distSoFar + seg > length)
                {
                    double f = (length - distSoFar) / seg;
                    var p = new Vec3(point.Easting - dE * f, point.Northing - dN * f, point.Heading);
                    if (insertFront) ytList.Insert(0, p); else ytList.Add(p);
                    return;
                }

                distSoFar += seg;
                var q = new Vec3(points[idx].Easting, points[idx].Northing, points[idx].Heading);
                if (insertFront) ytList.Insert(0, q); else ytList.Add(q);
                point = points[idx];
                idx += step;
            }
        }

        private List<Vec3> BuildNewOffsetCurveList(YouTurnCreationInput input, double distAway)
        {
            // The destination pass for the exit leg. Mirrors AgOpen CABCurve.BuildNewOffsetList:
            // always offset the BASE reference curve by distAway (which already folds in
            // HowManyPathsAway/row-skips), NOT the current pass — offsetting the current pass
            // would double-count the path-away offset.
            var reference = input.ReferenceCurvePoints != null && input.ReferenceCurvePoints.Count > 1
                ? input.ReferenceCurvePoints
                : input.GuidancePoints;

            if (reference == null || reference.Count < 2)
                return new List<Vec3>();

            // Offset the NON-extended base, then extend the result — same order as the current
            // pass, so the exit leg's in-field portion matches the next guidance line exactly
            // (seamless turn→track handoff) while the tangent extension lets the curve reach
            // the arc end near the boundary.
            // The shared pass routine (CurveProcessing.CurvePass / ExtendPass): empty where the offset
            // removes the whole pass, no tail at an end it removed (#694).
            return CurveProcessing.ExtendPassForTurn(CurveProcessing.CurvePass(reference, distAway));
        }

        private void FindInnerTurnPoints(Vec3 fromPt, double heading, TurnClosePoint turnPt, bool isSameWay, List<Vec3>? line = null)
        {
            double sin = Math.Sin(heading);
            double cos = Math.Cos(heading);
            closestTurnPt = new TurnClosePoint();

            int bndNum = turnPt.TurnLineNum;
            if (bndNum < 0 || bndNum >= _currentInput.BoundaryTurnLines.Count) return;

            var turnLine = line ?? _currentInput.BoundaryTurnLines[bndNum].Points;

            if (!isSameWay)
            {
                for (int i = turnLine.Count - 1; i >= 0; i--)
                {
                    int res = GetLineIntersection(
                        fromPt.Easting, fromPt.Northing,
                        fromPt.Easting + (sin * 1000), fromPt.Northing + (cos * 1000),
                        turnLine[i].Easting, turnLine[i].Northing,
                        i == 0 ? turnLine[turnLine.Count - 1].Easting : turnLine[i - 1].Easting,
                        i == 0 ? turnLine[turnLine.Count - 1].Northing : turnLine[i - 1].Northing,
                        ref iE, ref iN);

                    if (res == 1)
                    {
                        var closePt = closestTurnPt.ClosePt;
                        closePt.Easting = iE;
                        closePt.Northing = iN;
                        closestTurnPt.ClosePt = closePt;
                        closestTurnPt.TurnLineNum = bndNum;
                        closestTurnPt.TurnLineIndex = i == 0 ? turnLine.Count - 1 : i - 1;
                        return;
                    }
                }
            }
            else
            {
                // Iterate through all segments including the closing segment
                for (int i = 0; i < turnLine.Count; i++)
                {
                    int nextI = (i + 1) % turnLine.Count;  // Wrap around for closing segment
                    int res = GetLineIntersection(
                        fromPt.Easting, fromPt.Northing,
                        fromPt.Easting + (sin * 1000), fromPt.Northing + (cos * 1000),
                        turnLine[i].Easting, turnLine[i].Northing,
                        turnLine[nextI].Easting, turnLine[nextI].Northing,
                        ref iE, ref iN);

                    if (res == 1)
                    {
                        var closePt = closestTurnPt.ClosePt;
                        closePt.Easting = iE;
                        closePt.Northing = iN;
                        closestTurnPt.ClosePt = closePt;
                        closestTurnPt.TurnLineNum = bndNum;
                        closestTurnPt.TurnLineIndex = i;
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// The outer turn line as the wide turn walks it between its two arcs: its outside corners
        /// rounded to the turn radius (<see cref="IPolygonOffsetService.RoundOutsideCorners"/>), so
        /// the walk bends no tighter than a turn of that radius, and it only ever moves inward, into
        /// the turn area. Null for an obstacle's turn line (walked as it is: its corners are the
        /// area's inside corners). Where a part of the turn area narrower than twice the radius (a
        /// neck) cuts the rounding in pieces, the piece both arcs are across from, the nearest to
        /// them; when no piece is across from both, null with <paramref name="acrossANeck"/> set: the
        /// turn line as it is is walked through the neck, and the caller makes no wide turn where that
        /// walk bends tighter than the radius. Taken as
        /// null for any neck, the whole field was walked corner to corner: a tester's field with a
        /// neck somewhere had the turn round its tip at 135° in 3 m as before the rounding (the farm
        /// job harness, R36, night of 30 Nov 2026). The pieces are kept for the line and the radius
        /// they were made for: a turn is built many times over in one plan.
        /// </summary>
        private List<Vec3>? WalkedTurnLine(YouTurnCreationInput input, Vec3 firstArcEnd, double firstHeading,
            TurnClosePoint inPt, Vec3 secondArcEnd, double secondHeading, TurnClosePoint outPt, bool firstSameWay,
            out bool acrossANeck)
        {
            acrossANeck = false;
            int turnLineNum = inPt.TurnLineNum;
            if (turnLineNum != 0 || input.BoundaryTurnLines.Count == 0) return null;
            var line = input.BoundaryTurnLines[0].Points;
            if (line.Count < 3 || input.TurnRadius < 0.5) return null;
            if (!ReferenceEquals(line, _walkedFor) || _walkedCount != line.Count || _walkedRadius != input.TurnRadius)
            {
                // Built aside and kept with its key only once whole: a throw part way leaves the last
                // line's pieces under the last line's key, never a part of them under this one's.
                var pieces = new List<List<Vec3>>();
                foreach (var piece in _polygonOffsetService.RoundOutsideCorners(
                    line.Select(p => new Vec2(p.Easting, p.Northing)).ToList(), input.TurnRadius))
                {
                    if (piece.Count >= 3) pieces.Add(_polygonOffsetService.CalculatePointHeadings(piece));
                }
                _walked = pieces;
                _walkedFor = line;
                _walkedCount = line.Count;
                _walkedRadius = input.TurnRadius;
                if (_walked.Count != 1)
                    _logger.LogDebug("[YouTurn] The turn line rounded to {R:F1} m is {N} pieces (a neck narrower than twice the radius)",
                        input.TurnRadius, _walked.Count);
            }
            if (_walked.Count == 1) return _walked[0];

            List<Vec3>? best = null;
            double nearest = double.PositiveInfinity;
            foreach (var piece in _walked)
            {
                FindInnerTurnPoints(firstArcEnd, firstHeading, inPt, firstSameWay, piece);
                if (closestTurnPt.TurnLineIndex < 0) continue;
                double d = Distance(firstArcEnd, closestTurnPt.ClosePt);
                FindInnerTurnPoints(secondArcEnd, secondHeading, outPt, !firstSameWay, piece);
                if (closestTurnPt.TurnLineIndex < 0) continue;
                d += Distance(secondArcEnd, closestTurnPt.ClosePt);
                if (d < nearest) { nearest = d; best = piece; }
            }
            acrossANeck = best == null && _walked.Count > 1;
            return best;
        }

        /// <summary>A walk along the outer turn line is a wide turn only with no bend under this share of the U-turn radius.</summary>
        internal const double WalkBendShare = 0.9;

        /// <summary>
        /// The tightest bend, as a share of the turn radius, a wide turn's raw path may make where the
        /// walk along the turn line joins its arcs (before the smoothing; <see cref="TightestBendAt"/>).
        /// </summary>
        internal const double JoinBendShare = 0.5;

        /// <summary>The chord <see cref="TightestBend"/> measures a bend over, either side, m.</summary>
        private const double BendChord = 2.0;

        /// <summary>The tightest bend of a path, m: the radius of the circle through each point and the
        /// points 2 m before and after it along the path (a 0.5 m path is smoothed at that scale).
        /// Infinite for a path with no point 2 m from both its ends.</summary>
        internal static double TightestBend(IReadOnlyList<Vec3> line)
        {
            int n = line.Count;
            if (n < 3) return double.PositiveInfinity;
            var cum = Cumulative(line);
            double tightest = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                if (cum[i] < BendChord || cum[i] > cum[n - 1] - BendChord) continue;
                tightest = Math.Min(tightest, BendAt(line, cum, i));
            }
            return tightest;
        }

        /// <summary>
        /// The tightest bend, m, of <paramref name="line"/> at its points <paramref name="from"/> to
        /// <paramref name="to"/> (both included), each measured as <see cref="TightestBend"/> does, with
        /// the rest of the line round them for the chords. <see cref="double.NaN"/> when one of them has
        /// not 2 m of the line either side to be measured over: a bend that can't be measured is not a
        /// bend that isn't there (a wide turn's walk shorter than two chords, or a join near an end of
        /// a slice of the path, read as no bend at all).
        /// </summary>
        internal static double TightestBendAt(IReadOnlyList<Vec3> line, int from, int to)
        {
            int n = line.Count;
            from = Math.Max(0, from);
            to = Math.Min(n - 1, to);
            if (n < 3 || from > to) return double.NaN;
            var cum = Cumulative(line);
            double tightest = double.PositiveInfinity;
            for (int i = from; i <= to; i++)
            {
                if (cum[i] < BendChord || cum[i] > cum[n - 1] - BendChord) return double.NaN;
                tightest = Math.Min(tightest, BendAt(line, cum, i));
            }
            return tightest;
        }

        private static double[] Cumulative(IReadOnlyList<Vec3> line)
        {
            var cum = new double[line.Count];
            for (int i = 1; i < line.Count; i++) cum[i] = cum[i - 1] + Distance(line[i - 1], line[i]);
            return cum;
        }

        // The circle through point i and the points BendChord before and after it along the line;
        // infinity where they are in a line.
        private static double BendAt(IReadOnlyList<Vec3> line, double[] cum, int i)
        {
            var a = PointAlong(line, cum, cum[i] - BendChord);
            var b = new Vec2(line[i].Easting, line[i].Northing);
            var c = PointAlong(line, cum, cum[i] + BendChord);
            double cross = Math.Abs((b.Easting - a.Easting) * (c.Northing - a.Northing) - (b.Northing - a.Northing) * (c.Easting - a.Easting));
            if (cross < 1e-9) return double.PositiveInfinity;
            return GeometryMath.Distance(a, b) * GeometryMath.Distance(b, c) * GeometryMath.Distance(c, a) / (2 * cross);
        }

        private static Vec2 PointAlong(IReadOnlyList<Vec3> line, double[] cum, double s)
        {
            int i = 1;
            while (i < line.Count - 1 && cum[i] < s) i++;
            double seg = cum[i] - cum[i - 1];
            double t = seg > 1e-9 ? (s - cum[i - 1]) / seg : 0;
            return new Vec2(line[i - 1].Easting + t * (line[i].Easting - line[i - 1].Easting),
                line[i - 1].Northing + t * (line[i].Northing - line[i - 1].Northing));
        }

        /// <summary>
        /// <paramref name="path"/> with a point <paramref name="metres"/> on straight past each end, the
        /// way the path runs there: a wide turn's leg that ran off its pass's end before a chord's length
        /// (the chords of <see cref="TightestBendAt"/> reach into the legs) is carried on straight. An end
        /// with no second point apart from it is repeated, so the path's points are always one further on.
        /// </summary>
        private static List<Vec3> WithStraightEnds(List<Vec3> path, double metres)
        {
            var result = new List<Vec3>(path.Count + 2);
            if (path.Count == 0) return result;
            result.Add(Away(path, 0, 1) ?? path[0]);
            result.AddRange(path);
            result.Add(Away(path, path.Count - 1, -1) ?? path[^1]);
            return result;

            Vec3? Away(List<Vec3> line, int end, int step)
            {
                var e = line[end];
                for (int i = end + step; i >= 0 && i < line.Count; i += step)
                {
                    double dE = e.Easting - line[i].Easting, dN = e.Northing - line[i].Northing, d = Math.Sqrt(dE * dE + dN * dN);
                    if (d > 0.01) return new Vec3(e.Easting + dE / d * metres, e.Northing + dN / d * metres, e.Heading);
                }
                return null;
            }
        }

        private List<Vec3>? _walkedFor;
        private int _walkedCount;
        private double _walkedRadius;
        private List<List<Vec3>> _walked = new();

        /// <summary>
        /// Which way to walk a closed turn line from <paramref name="from"/> to <paramref name="to"/>
        /// (each on the segment that starts at its <see cref="TurnClosePoint.TurnLineIndex"/>): the
        /// way that is shorter along the line. <paramref name="points"/> is how many of the line's
        /// points the walk passes: forward from <c>from</c>'s index + 1 to <c>to</c>'s index, back
        /// from <c>from</c>'s index to <c>to</c>'s index + 1.
        /// </summary>
        private static bool WalkTurnLineForward(IReadOnlyList<Vec3> line, TurnClosePoint from, TurnClosePoint to, out int points)
        {
            int n = line.Count, a = from.TurnLineIndex, b = to.TurnLineIndex;
            int forwardPoints = ((b - a) % n + n) % n;
            int backPoints = ((a - b) % n + n) % n;

            double forward = 0, back = 0;
            Vec3 at = from.ClosePt;
            for (int k = 1; k <= forwardPoints; k++)
            {
                var p = line[(a + k) % n];
                forward += GeometryMath.Distance(at, p);
                at = p;
            }
            forward += GeometryMath.Distance(at, to.ClosePt);
            at = from.ClosePt;
            for (int k = 0; k < backPoints; k++)
            {
                var p = line[((a - k) % n + n) % n];
                back += GeometryMath.Distance(at, p);
                at = p;
            }
            back += GeometryMath.Distance(at, to.ClosePt);

            bool walkForward = forward <= back;
            points = walkForward ? forwardPoints : backPoints;
            return walkForward;
        }

        private bool FindCurveOutTurnPoint(List<Vec3> nextCurve, TurnClosePoint startPt, bool isTurnLineSameWay)
        {
            int count = _currentInput.IsHeadingSameWay ? 1 : -1;
            int turnNum = 99;

            closestTurnPt = new TurnClosePoint();

            // Abreast of the tractor the next pass can be outside the field: rows skipped, a field
            // narrowing toward this end (#544). Walk on to where it comes in; the crossing is
            // where it leaves again. Without this the first point counted as the crossing, no
            // turn-line segment met it, and the omega was built instead.
            // With more rows skipped the next pass can end before the tractor's place, where the
            // field narrows toward this end (#577): nothing ahead is inside, so walk back to its
            // nearest part inside and take the crossing from there. AgOpenGPS starts at the
            // tractor's index too; its omega fallback then began the turn behind the tractor.
            int here = _currentInput.CurrentLocationIndex;
            int start = here;
            while (start > 0 && start < nextCurve.Count && _currentInput.IsPointInsideTurnArea(nextCurve[start]) != 0)
                start += count;
            if (start <= 0 || start >= nextCurve.Count)
            {
                start = here;
                while (start > 0 && start < nextCurve.Count && _currentInput.IsPointInsideTurnArea(nextCurve[start]) != 0)
                    start -= count;
            }

            for (int j = start; j > 0 && j < nextCurve.Count; j += count)
            {
                if (j < 0 || j >= nextCurve.Count) break;

                int turnIndex = _currentInput.IsPointInsideTurnArea(nextCurve[j]);
                if (turnIndex != 0)
                {
                    // A stretch outside the turn line that stays inside the fence, the pass back
                    // inside the turn line after it, is not where the next pass ends: the pass is
                    // driven through it when it is the tractor's own (PassEnds.Find), so its end at
                    // this end is beyond. Taken as the end, the next pass "ended" where it runs past
                    // a bulge of the fence nearer than the U-turn distance, and the wide turn
                    // followed the turn line there: 300 m round a corner of a tester's field,
                    // refused as malformed, with the next pass's real end 16 m from the turn's start.
                    // AgOpenGPS walks the turn line from the tractor's crossing instead, in the
                    // turn's direction (CYouTurn.FindCurveOutTurnPoint), and finds that end too.
                    // Beside a hard fence only where the rig fits along the stretch, as on the
                    // tractor's own pass.
                    if (_currentInput.IsPointDrivenThrough is { } drivenThrough
                        && PassEnds.IsDrivenThrough(nextCurve, j, count, p => _currentInput.IsPointInsideTurnArea(p) == 0, drivenThrough, out int on,
                            _currentInput.RigFitsBetween))
                    {
                        _logger.LogDebug("[YouTurn] The next pass runs outside the turn line from point {J} to {On}, inside the fence: driven through, its end is beyond",
                            j, on);
                        j = on;
                        continue;
                    }

                    // The flag (1 = outside), not a boundary index, as in FindCurveTurnPoint:
                    // AgOpenWeb has one turn line, so clamp into BoundaryTurnLines.
                    int boundaryIndex = Math.Min(turnIndex, _currentInput.BoundaryTurnLines.Count - 1);
                    if (boundaryIndex < 0) boundaryIndex = 0;
                    closestTurnPt.CurveIndex = j - count;
                    closestTurnPt.TurnLineNum = boundaryIndex;
                    turnNum = boundaryIndex;
                    break;
                }
            }

            if (turnNum == 99)
            {
                return false;
            }

            if (closestTurnPt.CurveIndex == -1 || turnNum >= _currentInput.BoundaryTurnLines.Count)
            {
                return false;
            }

            // Find exact intersection (including closing segment)
            var turnLinePoints = _currentInput.BoundaryTurnLines[turnNum].Points;
            for (int i = 0; i < turnLinePoints.Count; i++)
            {
                int nextI = (i + 1) % turnLinePoints.Count;  // Wrap around for closing segment
                int res = GetLineIntersection(
                    turnLinePoints[i].Easting,
                    turnLinePoints[i].Northing,
                    turnLinePoints[nextI].Easting,
                    turnLinePoints[nextI].Northing,
                    nextCurve[closestTurnPt.CurveIndex].Easting,
                    nextCurve[closestTurnPt.CurveIndex].Northing,
                    nextCurve[closestTurnPt.CurveIndex + count].Easting,
                    nextCurve[closestTurnPt.CurveIndex + count].Northing,
                    ref iE, ref iN);

                if (res == 1)
                {
                    var closePt = closestTurnPt.ClosePt;
                    closePt.Easting = iE;
                    closePt.Northing = iN;
                    closePt.Heading = nextCurve[closestTurnPt.CurveIndex].Heading;
                    closestTurnPt.ClosePt = closePt;
                    closestTurnPt.TurnLineIndex = i;
                    closestTurnPt.TurnLineNum = turnNum;
                    closestTurnPt.TurnLineHeading = turnLinePoints[i].Heading;

                    // The next pass crosses the turn line, so the turn leaves on it: not
                    // isOutSameCurve. In AgOpenGPS that flag means the next pass never reaches
                    // the turn line and the turn comes back onto the current curve where it
                    // crosses again, a case not built here. The port set it whenever the two
                    // crossings were on nearby turn-line segments, which is every ordinary turn
                    // on a straight headland, and that reversed the second arc's heading.
                    break;
                }
            }

            return closestTurnPt.TurnLineIndex != -1 && closestTurnPt.CurveIndex != -1;
        }

        #endregion

        #region Helper Methods - Utilities

        /// <summary>
        /// Calculate line intersection between two line segments.
        /// Returns 1 if lines intersect, 0 otherwise.
        /// </summary>
        private int GetLineIntersection(double p0x, double p0y, double p1x, double p1y,
                double p2x, double p2y, double p3x, double p3y, ref double iEast, ref double iNorth)
        {
            double s1x = p1x - p0x;
            double s1y = p1y - p0y;

            double s2x = p3x - p2x;
            double s2y = p3y - p2y;

            double s = (-s1y * (p0x - p2x) + s1x * (p0y - p2y)) / (-s2x * s1y + s1x * s2y);

            if (s >= 0 && s <= 1)
            {
                // Check other side
                double t = (s2x * (p0y - p2y) - s2y * (p0x - p2x)) / (-s2x * s1y + s1x * s2y);
                if (t >= 0 && t <= 1)
                {
                    // Collision detected
                    iEast = p0x + (t * s1x);
                    iNorth = p0y + (t * s1y);
                    return 1;
                }
            }

            return 0; // No collision
        }

        private static double Distance(Vec3 a, Vec3 b)
        {
            double dx = a.Easting - b.Easting;
            double dz = a.Northing - b.Northing;
            return Math.Sqrt((dx * dx) + (dz * dz));
        }

        private static double DistanceSquared(Vec3 a, Vec3 b)
        {
            double dx = a.Easting - b.Easting;
            double dz = a.Northing - b.Northing;
            return (dx * dx) + (dz * dz);
        }

        private bool IsGoingStraightThrough()
        {
            if (ytList.Count < 3) return false;
            return Math.PI - Math.Abs(Math.Abs(ytList[ytList.Count - 2].Heading - ytList[1].Heading) - Math.PI) < PI_BY_2;
        }

        /// <summary>The turn can't be built; <paramref name="reason"/> says why, for the log and the
        /// caller (<see cref="YouTurnCreationOutput.FailureReason"/>): every failure used to read the
        /// same "path invalid or out of bounds", and the fallback's refusal then blamed the boundary.</summary>
        private void FailCreate(string reason)
        {
            isOutOfBounds = true;
            youTurnPhase = 11;
            _failReason = reason;
            _logger.LogDebug("[YouTurn] Turn not built: {Reason}", reason);
        }

        private string? _failReason;

        /// <summary>The least, over every arc start tried, of how far the arc fell outside the turn
        /// line; MaxValue until a try fell outside. With <see cref="_neverFitted"/> it is what the
        /// best try lacked, told to the operator (<see cref="YouTurnCreationOutput.OutsideTurnLineBy"/>).</summary>
        private double _outsideBy = double.MaxValue;
        private bool _neverFitted;

        /// <summary>
        /// How far <paramref name="arc"/> falls outside the turn line: the farthest of its points
        /// outside it, 0 with all of them inside. Keeps the least over the tries (<see cref="_outsideBy"/>).
        /// </summary>
        private double OutsideTurnLineBy(YouTurnCreationInput input, List<Vec3> arc)
        {
            double worst = 0;
            IReadOnlyList<Vec3>? line = null;
            for (int i = 0; i < arc.Count; i++)
            {
                if (input.IsPointInsideTurnArea(arc[i]) == 0) continue;
                line ??= input.BoundaryTurnLines[Math.Clamp(closestTurnPt.TurnLineNum, 0, input.BoundaryTurnLines.Count - 1)].Points;
                double d = DistanceToRing(arc[i], line);
                // On the line itself (its own rounding) still counts as outside for the fit.
                if (d < 0.001) d = 0.001;
                if (d > worst) worst = d;
            }
            if (worst > 0 && worst < _outsideBy) _outsideBy = worst;
            return worst;
        }

        private static double DistanceToRing(Vec3 p, IReadOnlyList<Vec3> ring)
        {
            double best = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                double d = GeometryMath.PointToSegmentDistance(p.Easting, p.Northing, a.Easting, a.Northing, b.Easting, b.Northing);
                if (d < best) best = d;
            }
            return best;
        }

        #endregion

        #region Helper Classes

        /// <summary>
        /// Represents a close point on a turn line.
        /// </summary>
        private class TurnClosePoint
        {
            public Vec3 ClosePt { get; set; } = new Vec3();
            public int TurnLineNum { get; set; } = -1;
            public int TurnLineIndex { get; set; } = -1;
            public double TurnLineHeading { get; set; } = -1;
            public int CurveIndex { get; set; } = -1;

            public TurnClosePoint() { }

            public TurnClosePoint(TurnClosePoint other)
            {
                ClosePt = other.ClosePt;
                TurnLineNum = other.TurnLineNum;
                TurnLineIndex = other.TurnLineIndex;
                TurnLineHeading = other.TurnLineHeading;
                CurveIndex = other.CurveIndex;
            }
        }

        #endregion
    }
}
