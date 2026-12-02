// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Models.YouTurn
{
    /// <summary>
    /// Input data for U-turn path creation.
    /// </summary>
    public class YouTurnCreationInput
    {
        // Turn style and direction
        public YouTurnType TurnType { get; set; }
        public bool IsTurnLeft { get; set; }
        public GuidanceLineType GuidanceType { get; set; }

        // Boundary data
        public List<BoundaryTurnLine> BoundaryTurnLines { get; set; } = new List<BoundaryTurnLine>();

        /// <summary>
        /// Function to check if a point is inside the turn area.
        /// Returns: 0 if inside field, non-zero boundary index if inside turn area.
        /// </summary>
        public Func<Vec3, int> IsPointInsideTurnArea { get; set; }

        /// <summary>
        /// True where a pass may run outside the turn line without ending there: inside the field's
        /// outer boundary (the test the tractor's own pass gets in PassEnds.Find). The next pass's
        /// end is found with it too. Null when the field is not known: every point outside the
        /// turn line is then an end.
        /// </summary>
        public Func<Vec3, bool>? IsPointDrivenThrough { get; set; }

        /// <summary>
        /// Whether the rig fits beside a hard fence from one point of the next pass to the next
        /// point (the implement's ends and the tractor's wheels inside it), that pass walked from
        /// abreast of the tractor towards this end, against the way it will be driven: a stretch
        /// outside the turn line is driven through only where it does, as on the tractor's own pass.
        /// Null with a soft fence: the stretch is judged by the pass's line alone.
        /// </summary>
        public Func<Vec3, Vec3, bool>? RigFitsBetween { get; set; }

        // Guidance line data
        /// <summary>
        /// For curves: List of curve points.
        /// For AB lines: Can be empty (AB line defined by heading and reference point).
        /// </summary>
        public List<Vec3> GuidancePoints { get; set; } = new List<Vec3>();

        /// <summary>
        /// Current location index in the guidance points (for curves).
        /// </summary>
        public int CurrentLocationIndex { get; set; }

        /// <summary>
        /// The pass's first point outside the turn area on the plan's first try, when a turn is tried
        /// again with the turn lines moved in (the clearance from a hard fence, a landing on a bend):
        /// the turn is then seated back from that end, at the moved turn line's crossing nearest to
        /// it. Null on the first try. Moved in, the fence's turn line can cross the pass much earlier
        /// where the fence comes in beside it, and the turn was made there.
        /// </summary>
        public int? TurnLineEndIndex { get; set; }

        /// <summary>
        /// For curves: the BASE (path 0) reference curve points with headings.
        /// <see cref="GuidancePoints"/> is the current pass — this base track offset
        /// by <see cref="HowManyPathsAway"/> — whereas the destination pass for the
        /// exit leg is built by offsetting THIS reference curve (matches AgOpen's
        /// CABCurve.BuildNewOffsetList, which always offsets the reference curve).
        /// </summary>
        public List<Vec3> ReferenceCurvePoints { get; set; } = new List<Vec3>();

        /// <summary>
        /// For curves: Is vehicle heading same way as curve direction?
        /// For AB: Is vehicle heading same way as AB line direction?
        /// </summary>
        public bool IsHeadingSameWay { get; set; }

        /// <summary>
        /// For AB lines: AB line heading in radians.
        /// </summary>
        public double ABHeading { get; set; }

        /// <summary>
        /// For AB lines: Reference point on AB line (rEast, rNorth).
        /// </summary>
        public Vec2 ABReferencePoint { get; set; }

        // Vehicle position and configuration
        public Vec3 PivotPosition { get; set; }
        public double ToolWidth { get; set; }
        public double ToolOverlap { get; set; }
        public double ToolOffset { get; set; }
        public double TurnRadius { get; set; }

        // Turn parameters
        public int RowSkipsWidth { get; set; }
        public int TurnStartOffset { get; set; }  // How far before/after boundary to start turn

        /// <summary>
        /// Pre-calculated turn offset in meters: the tractor's sideways move to the next line,
        /// signed in the turn direction (<see cref="IsTurnLeft"/>), as AgOpenGPS's turnOffset.
        /// Negative when a tool offset over half the pass spacing puts the tractor's next line on
        /// the other side; the arc then goes round the other way (<see cref="ArcTurnLeft"/>).
        /// When set (non-zero), this value is used instead of calculating from RowSkipsWidth.
        /// This ensures the U-turn arc matches the cyan next-track line exactly.
        /// </summary>
        public double TurnOffset { get; set; }

        /// <summary>The side the arc goes to: <see cref="IsTurnLeft"/> (which also picks the
        /// next pass), the other side when <see cref="TurnOffset"/> is negative.</summary>
        public bool ArcTurnLeft => IsTurnLeft ^ (TurnOffset < 0);

        /// <summary>
        /// How many paths away from current line (negative or positive).
        /// </summary>
        public int HowManyPathsAway { get; set; }

        /// <summary>
        /// Nudge distance for track mode.
        /// </summary>
        public double NudgeDistance { get; set; }

        /// <summary>Reference line to pass 0's centre: half a width, or 0 for a
        /// boundary-follow track (PassGeometry.EdgeOffset).</summary>
        public double PassEdgeOffset { get; set; }

        /// <summary>
        /// Track mode (for determining if this is a special mode like waterPivot).
        /// </summary>
        public int TrackMode { get; set; }

        // State machine
        /// <summary>
        /// Counter to prevent making turns too frequently (must be >= 4).
        /// </summary>
        public int MakeUTurnCounter { get; set; }

        /// <summary>
        /// List of worked tracks (for IgnoreWorkedTracks mode).
        /// </summary>
        public HashSet<int> WorkedTracks { get; set; } = new HashSet<int>();

        /// <summary>
        /// U-turn leg extension multiplier. The straight legs before/after the turn arc
        /// are extended by this factor times the turn diameter.
        /// Typical values are 2-3 (default 2.5).
        /// Only used if LegLength is not set.
        /// </summary>
        public double YouTurnLegExtensionMultiplier { get; set; } = 2.5;

        /// <summary>
        /// The headland width in meters. Used to ensure U-turn legs extend
        /// far enough to guide the tractor through the entire headland area.
        /// </summary>
        public double HeadlandWidth { get; set; } = 20.0;

        /// <summary>
        /// Direct leg length in meters. If > 0, this is used directly for the
        /// entry/exit legs instead of calculating from HeadlandWidth * Multiplier.
        /// This is the user's UTurnExtension setting.
        /// </summary>
        public double LegLength { get; set; } = 0;
    }
}
