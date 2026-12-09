// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using System.Collections.Generic;

namespace AgOpenWeb.Models.YouTurn
{
    /// <summary>
    /// Input data for U-turn guidance (following) calculation.
    /// </summary>
    public class YouTurnGuidanceInput
    {
        // Turn path to follow
        public List<Vec3> TurnPath { get; set; } = new List<Vec3>();

        /// <summary>How far along the path the tractor had come on the last fix: the index of the point nearest it then
        /// (<c>YouTurnGuidanceOutput.Progress</c>), 0 on a turn's first fix. The nearest point is looked for round there.
        /// Negative: not known (a caller that keeps nothing), and the whole path is searched.</summary>
        public int Progress { get; set; } = -1;

        // Vehicle position
        public Vec3 PivotPosition { get; set; }      // For Pure Pursuit
        public Vec3 SteerPosition { get; set; }      // For Stanley

        // Vehicle configuration
        public double Wheelbase { get; set; }
        public double MaxSteerAngle { get; set; }

        // Guidance algorithm selection
        public bool UseStanley { get; set; }         // true = Stanley, false = Pure Pursuit

        // Stanley-specific parameters
        public double StanleyHeadingErrorGain { get; set; }
        public double StanleyDistanceErrorGain { get; set; }

        // Pure Pursuit-specific parameters
        public double GoalPointDistance { get; set; }
        public double UTurnCompensation { get; set; }   // Multiplier for steer angle

        // Vehicle state
        public double FixHeading { get; set; }
        public double AvgSpeed { get; set; }
        public bool IsReverse { get; set; }

        // U-turn style
        public int UTurnStyle { get; set; }          // For determining completion logic
    }
}
