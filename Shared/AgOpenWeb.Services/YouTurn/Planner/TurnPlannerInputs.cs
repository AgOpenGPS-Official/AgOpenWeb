// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.Services.YouTurn.Planner;

/// <summary>Which way a pass is driven: the way the track runs from A to B, or against it.</summary>
public enum Along
{
    WithTrack = 1,
    AgainstTrack = -1,
}

/// <summary>
/// The ground a turn is planned in (Plans/UTURN_PLANNER_BUILD_PLAN.md). Points are the field's own
/// eastings and northings, in metres.
/// </summary>
/// <param name="Fence">The outer boundary.</param>
/// <param name="FenceIsHard">Beside a hard fence the whole implement keeps the U-turn distance in a
/// turn; beside a soft one only the tractor does.</param>
/// <param name="Obstacles">The inner boundaries that are not drive-through. The tractor always
/// keeps the U-turn distance from one, and in a turn the whole implement does too.</param>
/// <param name="WorkArea">The operator's headland line, where there is one: the ground that is
/// worked. It decides the first turn's side, and when the field is done: a stretch with nothing of it inside is
/// not ground left (#1145); nothing else: a turn is laid out against the fence and
/// <see cref="TurnSettings.DistanceFromBoundary"/>, never against the headland.</param>
public sealed record PlannerField(
    IReadOnlyList<Vec2> Fence,
    bool FenceIsHard,
    IReadOnlyList<IReadOnlyList<Vec2>> Obstacles,
    IReadOnlyList<Vec2>? WorkArea = null);

/// <summary>The track the passes are laid beside, as the operator has it now.</summary>
/// <param name="Points">The reference line: two points for an AB line, more for a curve. A point's
/// heading is not read.</param>
/// <param name="IsClosed">A curve that ends where it starts.</param>
/// <param name="IsPivot">A water pivot: its passes are circles about the middle of its points, as
/// the app makes them (<see cref="Track.PivotCircle"/>).</param>
/// <param name="NoPassOffset">A track driven on the line itself (<see cref="Track.NoPassOffset"/>).</param>
/// <param name="Nudge">The track's nudge, metres, positive to the right of A to B.</param>
public sealed record PlannerTrack(
    IReadOnlyList<Vec3> Points,
    bool IsClosed = false,
    bool NoPassOffset = false,
    double Nudge = 0,
    bool IsPivot = false);

/// <summary>The tractor's implement, and how far apart it puts the passes.</summary>
/// <param name="Tool">Where the tool hangs and its size (<see cref="RigGeometry.Geometry"/>).</param>
/// <param name="PassSpacing">The tool's width less the overlap, metres.</param>
public sealed record PlannerRig(ToolGeometry Tool, double PassSpacing);

/// <summary>The operator's U-turn settings.</summary>
/// <param name="Radius">The tightest bend a turn may have (<c>UTurnRadius</c>).</param>
/// <param name="DistanceFromBoundary">How near the fence and the obstacles a turn may come
/// (<c>UTurnDistanceFromBoundary</c>).</param>
/// <param name="MaxTurnLength">The longest turn that is made, the whole turn in metres. A turn that
/// would be longer is refused, with the length it needs.</param>
/// <param name="LandingRoom">How much of a pass must lie ahead of where a turn lands on it: in the app the
/// operator's Extension (<c>UTurnExtension</c>), which is the tool's.</param>
public sealed record TurnSettings(
    double Radius,
    double DistanceFromBoundary,
    double MaxTurnLength,
    double LandingRoom = TurnSettings.DefaultLandingRoom)
{
    /// <summary>The 20 m the Extension is installed with (AgOpenGPS's too), for a planner made without the app's settings.</summary>
    public const double DefaultLandingRoom = 20.0;

    /// <summary>Max Turn Length as installed: longer than any turn of the spike's 181,000 (the
    /// longest was 368 m; 99 % were under 136 m). The operator lowers it: the U-turn setting
    /// (<see cref="Models.Configuration.GuidanceConfig.MaxTurnLength"/>) is installed with this value.</summary>
    public const double DefaultMaxTurnLength = Models.Configuration.GuidanceConfig.DefaultMaxTurnLength;
}

/// <summary>
/// How hard the planner looks for a turn. These are not the operator's: they are what the spike of
/// December 2026 measured as working (Plans/UTURN_PLANNER_PLAN.md, "What it costs"), kept in one
/// place so that a test can change one. The budget counts poses, never time: the same question has
/// the same answer on every machine.
/// </summary>
/// <param name="MaxPoses">A search stops after expanding this many poses.</param>
/// <param name="StopAfterNoGain">A search that has a turn stops when this many poses have not
/// bettered it.</param>
/// <param name="StepLength">The length of one step of the search, metres.</param>
/// <param name="BodyCost">A metre driven in the body of the field costs this many metres driven at
/// its edge: a turn is made at the edge.</param>
/// <param name="EarlyTurnCost">A metre of pass a turn gives up by turning early (leaving the stretch before its end, landing
/// in from where the next is entered) costs a metre of turn while half of that stretch is still worked, and this many
/// beyond. A plain turn in open ground gives up 10 to 20 m of the pass it leaves, which is the turn the operator
/// expects and stays at its price; at a metre for a metre throughout, a turn gave up 18 m of a 20 m stretch to be
/// 27 m shorter, and so along a whole row of them (Plans/UTURN_PLANNER_WIRING_PLAN.md, step 5).</param>
/// <param name="ExcessTurnCost">A radian the tractor is turned beyond what the plain turn between the two passes turns
/// it (half a turn; the loop of three arcs for passes nearer than twice the radius) costs this many metres of turn:
/// 0.7 m a degree. Without it the cheapest turn at a slanted end, for passes 8 m apart and a radius of 8 m, left the
/// pass 3 m before its end, went 290 degrees round away from the next pass and 110 back: it worked 24 m more of the
/// pass than the loop begun earlier, and no driver makes it (a bug report of 10 Dec 2026). By the angle, not by the
/// metre of bend: it is the turning that throws the operator about, and counted by the metre the same turn cost less
/// at a smaller radius (at 3 m a metre it held at a radius of 8 and not at 6, the same evening).</param>
/// <param name="MostSwingOut">How much further than the plain turn swings out a turn may turn the tractor away from
/// where the turn takes it, at either end, radians (30 degrees; the loop for passes 8 m apart at a radius of 6 swings
/// out 34 degrees each side, a half circle not at all). A turn that swings further throws the operator hard one way
/// and then the other, which no seat is made for and no driver does: it is no turn
/// (<see cref="RefusalReason.NoTurnADriverMakes"/>). Bends either way along a fence leave the heading where it was
/// and are not swings.</param>
/// <param name="Curls">A turn may come round over the pass it left, the pass it lands on or itself. Off as the
/// planner is made: such a turn is no turn. On only to show what a search does without the rule.</param>
/// <param name="FarWayWeight">What the priced way to a landing far off counts for in the order poses are looked at:
/// more than its metres. At 1 a search looks at every pose that could yet be part of the cheapest turn, and for a
/// turn of 330 m round a corner of the field that is 30,000 poses and more: the budget ran out and a bay could not
/// be left (a drive of 11 Dec 2026). At 1.25 the same turn is found in 2,800, some metres longer (1.5 %). Only the way
/// priced over the ground is weighted, which a search has after 100 poses without a turn: a turn found sooner is
/// as it was.</param>
/// <param name="FarWayFrom">How far from a landing the priced way starts to count for more, metres: only the part of
/// it beyond this is weighted. Poses nearer than this are ordered as at a weight of 1, so a turn onto a pass near by
/// is the one it was (weighted, a loop onto the next pass of 34.7 m came out 39.2 m, with a second change of hand),
/// and a far turn is found after the same poses: all its far poses lose the same from their price.</param>
/// <param name="AlongTheEdge">A turn onto a pass more than twice the radius away runs along the edge of the field
/// where it can (<see cref="TurnSearch"/>, "A wide turn"). Off for the search's own turn there, as it was.</param>
/// <param name="RoundTheObstacle">A way round an obstacle runs along the obstacle's outline where that costs no
/// more than the search's own (<see cref="TurnSearch"/>, "A way round: along the obstacle's outline"). Off for the
/// ways round as they were.</param>
public sealed record SearchOptions(
    int MaxPoses = SearchOptions.DefaultMaxPoses,
    int StopAfterNoGain = 1000,
    double StepLength = 1.5,
    double BodyCost = 3.0,
    double EarlyTurnCost = 3.0,
    double ExcessTurnCost = 40.0,
    double MostSwingOut = Math.PI / 6,
    bool Curls = false,
    double FarWayWeight = 1.25,
    double FarWayFrom = 40.0,
    bool KeptLines = true,
    bool AlongTheEdge = true,
    bool RoundTheObstacle = true)
{
    /// <summary>
    /// The answer time allowed, seconds: how long an asker waits for a search on the slowest hardware supported
    /// (the Pi 4B). One number: the budget is what fits in it (<see cref="DefaultMaxPoses"/>), and a distance that
    /// depends on it is what the tractor drives in it (<see cref="DrivenInAnswerTime"/>), never metres of its own.
    /// An answer that comes later is asked again from where the tractor then is. (A whole second was walked too:
    /// at 18 km/h a turn asked at a landing could then not leave within 5 m of the tractor, and 159 turns of
    /// 67,227 became moves by hand, for the one search in a hundred that takes longer than half a second.)
    /// </summary>
    public const double AnswerTime = 0.5;

    /// <summary>
    /// Poses a search expands in a second on the Pi 4B: 100 µs a pose, the 99th centile. Measured there on 825
    /// searches of the corpus (~/planner-cost, 5 Dec 2026): 40 µs a pose at the median, 71 µs at the 90th centile,
    /// 107 µs at the 99th; four searches were slower than 200 µs, all among Quinta Torta's obstacles with the 21 m
    /// rig (to 437 µs: the longest search with a turn 0.9 s, the longest refusal 2.1 s). Half the searches take
    /// under 30 ms, 99 in 100 under 0.32 s.
    /// </summary>
    public const double PiPosesPerSecond = 10000;

    /// <summary>The budget: what the Pi searches in the answer time allowed. Counted in poses so that the same
    /// question has the same answer on every machine.</summary>
    public const int DefaultMaxPoses = (int)(AnswerTime * PiPosesPerSecond);

    /// <summary>How far a tractor at this speed (m/s) drives in the answer time allowed, metres: how far ahead of
    /// the tractor a turn asked now may first leave its pass.</summary>
    public static double DrivenInAnswerTime(double metresPerSecond) => Math.Abs(metresPerSecond) * AnswerTime;
}

/// <summary>Everything a planner is made for. When any of it changes, a new planner is made.</summary>
public sealed record PlannerInputs(
    PlannerField Field,
    PlannerTrack Track,
    PlannerRig Rig,
    TurnSettings Settings,
    SearchOptions? Search = null)
{
    public SearchOptions Search { get; init; } = Search ?? new SearchOptions();

    /// <summary>The same inputs as <paramref name="other"/> point for point, in lists of their own or not: a planner
    /// made for one is the planner for the other. (The record's own equality compares the lists as objects.)</summary>
    public bool SameAs(PlannerInputs? other)
    {
        if (other == null) return false;
        if (ReferenceEquals(this, other)) return true;
        static bool Ring(IReadOnlyList<Vec2>? a, IReadOnlyList<Vec2>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Easting != b[i].Easting || a[i].Northing != b[i].Northing) return false;
            return true;
        }
        var (f, g) = (Field, other.Field);
        if (f.FenceIsHard != g.FenceIsHard || !Ring(f.Fence, g.Fence) || !Ring(f.WorkArea, g.WorkArea)
            || f.Obstacles.Count != g.Obstacles.Count) return false;
        for (int i = 0; i < f.Obstacles.Count; i++)
            if (!Ring(f.Obstacles[i], g.Obstacles[i])) return false;
        var (t, u) = (Track, other.Track);
        if (t.IsClosed != u.IsClosed || t.NoPassOffset != u.NoPassOffset || t.Nudge != u.Nudge || t.IsPivot != u.IsPivot
            || t.Points.Count != u.Points.Count) return false;
        for (int i = 0; i < t.Points.Count; i++)
            if (t.Points[i].Easting != u.Points[i].Easting || t.Points[i].Northing != u.Points[i].Northing) return false;
        return Rig == other.Rig && Settings == other.Settings && Search == other.Search;
    }

    /// <summary>
    /// What is wrong with these inputs, in words, or null when nothing is: a point that is not a
    /// number, a fence with no area, a track with fewer than two points, a pass spacing or a radius
    /// that is not more than nothing. Such input is reported where it comes from, never worked round.
    /// </summary>
    public string? Fault()
    {
        static bool Finite(double v) => double.IsFinite(v);
        static bool AllFinite(IEnumerable<Vec2> ring) => ring.All(p => Finite(p.Easting) && Finite(p.Northing));
        static double Area(IReadOnlyList<Vec2> ring)
        {
            double twice = 0;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                twice += ring[j].Easting * ring[i].Northing - ring[i].Easting * ring[j].Northing;
            return Math.Abs(twice) / 2;
        }

        if (Field.Fence.Count < 3 || !AllFinite(Field.Fence) || !(Area(Field.Fence) > 0))
            return "The field's boundary has no area, or a point that is not a number.";
        if (Field.Obstacles.Any(o => o.Count < 3 || !AllFinite(o) || !(Area(o) > 0)))
            return "An obstacle has no area, or a point that is not a number.";
        if (Field.WorkArea is { } work && !AllFinite(work))
            return "The headland has a point that is not a number.";
        if (Track.Points.Count < 2 || Track.Points.Any(p => !Finite(p.Easting) || !Finite(p.Northing)) || !Finite(Track.Nudge))
            return "The track has fewer than two points, or a point or nudge that is not a number.";
        if (!(Rig.PassSpacing > 0))
            return FormattableString.Invariant($"The tool's width less its overlap is {Rig.PassSpacing:0.##} m: passes need more than nothing between them.");
        if (!Finite(Rig.Tool.Offset) || !Finite(Rig.Tool.AttachX) || !Finite(Rig.Tool.Width))
            return "The tool's offset, width or hitch is not a number.";
        if (!(Settings.Radius > 0) || !Finite(Settings.Radius))
            return FormattableString.Invariant($"The U-turn radius is {Settings.Radius:0.##} m: it must be more than nothing.");
        if (!(Settings.DistanceFromBoundary >= 0) || !Finite(Settings.DistanceFromBoundary))
            return FormattableString.Invariant($"The U-turn distance from the boundary is {Settings.DistanceFromBoundary:0.##} m: it must not be less than nothing.");
        if (!(Settings.MaxTurnLength > 0))
            return FormattableString.Invariant($"Max Turn Length is {Settings.MaxTurnLength:0.##} m: it must be more than nothing.");
        return null;
    }

    /// <summary>Where pass <paramref name="pass"/> lies on the ground: metres from the track, positive
    /// to the right of A to B. The same as <see cref="PassGeometry.Offset"/> gives the app.</summary>
    public double PassOffset(int pass) =>
        Rig.PassSpacing * pass + (Track.NoPassOffset ? 0 : 0.5 * Rig.PassSpacing) + Track.Nudge;

    /// <summary>The line the tractor steers so that the tool runs on pass <paramref name="pass"/>
    /// driven <paramref name="way"/>: with a tool to one side, the tractor is beside the pass.</summary>
    public double SteerOffset(int pass, Along way) =>
        PassOffset(pass) - PassGeometry.ToolShift(Rig.Tool.Offset, way == Along.WithTrack);
}
