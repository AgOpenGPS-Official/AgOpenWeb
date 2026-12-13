// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// How fast a U-turn is comfortable to sit through, and the notice to the operator who comes to one faster.
/// <para>What throws the operator about in a turn is the sideways acceleration: the speed squared over the turn's
/// radius. An operator is not asked for an acceleration: the radius is theirs (<c>UTurnRadius</c>), the
/// acceleration is one figure here, and what they are shown is a speed.</para>
/// <para>A notice only: nothing slows the tractor, and no turn is refused for it.</para>
/// <para><b>Thread.</b> No state: any thread may ask.</para>
/// </summary>
public static class TurnSpeed
{
    /// <summary>The sideways acceleration a turn is comfortable up to, m/s²: what operators were measured at in
    /// an ordinary 180 degree headland turn (a sprayer at 19.3 km/h on an 18.2 m radius: Huerta-Musil, Iowa State
    /// University, 2023). Railways hold seated passengers, who do not see the curve coming, to 0.8 to 1.4.
    /// The page shows the same speed beside the radius (<c>js/cfg-controls.js</c>, <c>turnComfortKmh</c>).</summary>
    public const double ComfortAcceleration = 1.5;

    /// <summary>A notice is given from this much over the comfortable speed, km/h: none for a speed that reads
    /// the same on the screen.</summary>
    public const double NoticeOverKmh = 1.0;

    /// <summary>The speed a turn of <paramref name="radius"/> metres is comfortable up to, m/s.</summary>
    public static double Comfortable(double radius) => Math.Sqrt(ComfortAcceleration * Math.Max(0, radius));

    /// <summary>What the operator is told when they come to a turn of <paramref name="radius"/> metres at
    /// <paramref name="speed"/> m/s (either way counted alike), or null when that is comfortable.</summary>
    public static OperatorText? Notice(double speed, double radius)
    {
        if (!(radius > 0) || !double.IsFinite(speed)) return null;
        double comfortableKmh = Comfortable(radius) * 3.6;
        if (Math.Abs(speed) * 3.6 < comfortableKmh + NoticeOverKmh) return null;
        return OperatorText.Say("Slow to {speed} for the turn.", OperatorText.Speed("speed", comfortableKmh));
    }
}
