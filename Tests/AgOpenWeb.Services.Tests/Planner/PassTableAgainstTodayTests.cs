// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// Step 1.3 of Plans/UTURN_PLANNER_BUILD_PLAN.md: where the pass table ends a pass, against where the
/// present method does (<see cref="PassEnds.Find"/>, asked as the state machine asks it), on the farm
/// fields' AB lines with a soft fence and no obstacles. The two share no code: the table reads a grid of
/// distances, the present method walks the app's own pass against the turn line as a polygon.
/// </summary>
[TestFixture]
public class PassTableAgainstTodayTests
{
    public sealed record Difference(string Case, int Pass, Along Way, double Table, double Today, string What);

    public static (int Cases, List<Difference> Differences) Compare()
    {
        var differences = new List<Difference>();
        int cases = 0;
        var offset = new PolygonOffsetService();
        foreach (var field in PlannerCorpus.Farm)
            for (int t = 0; t < field.Tracks.Count; t++)
            {
                if (field.Tracks[t].Points.Count != 2) continue;
                foreach (var rig in PlannerCorpus.Rigs)
                {
                    var inputs = PlannerCorpus.Inputs(field, t, rig, hard: false);
                    inputs = inputs with { Field = inputs.Field with { Obstacles = Array.Empty<IReadOnlyList<Vec2>>() } };
                    var table = PassTable.Build(inputs, AllowedArea.Build(inputs.Field));
                    if (table.PassRange is not { } range) continue;

                    var fence = field.Fence.ToList();
                    var inward = offset.CreateInwardOffset(fence, rig.FromBoundary);
                    if (inward is not { Count: > 2 }) continue;
                    var turnLine = offset.CalculatePointHeadings(inward);
                    var outer = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(), IsHard = false };
                    Func<Vec3, bool> insideTurn = q => GeometryMath.IsPointInPolygon(turnLine, q.Easting, q.Northing);
                    Func<Vec3, bool> insideField = q => outer.IsPointInside(q.Easting, q.Northing);
                    var a = inputs.Track.Points[0]; var b = inputs.Track.Points[1];
                    double h = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
                    var track = Models.Track.Track.FromABLine("AB", new Vec3(a.Easting, a.Northing, h), new Vec3(b.Easting, b.Northing, h));
                    double AlongAb(double e, double n) => (e - a.Easting) * Math.Sin(h) + (n - a.Northing) * Math.Cos(h);

                    for (int k = range.Lowest; k <= range.Highest; k++)
                    {
                        var stretches = table.Stretches(k);
                        if (stretches.Count == 0) continue;
                        var pts = YouTurnCreationService.PassForTurn(track, outer.Points, PassGeometry.Offset(track, k, rig.Width)).Pass;
                        if (pts.Count < 2) continue;
                        bool orderForward = AlongAb(pts[^1].Easting, pts[^1].Northing) > AlongAb(pts[0].Easting, pts[0].Northing);
                        foreach (var st in stretches)
                            foreach (var way in new[] { Along.WithTrack, Along.AgainstTrack })
                            {
                                // The tractor a metre onto the stretch, driving it to its far end.
                                var from = table.PointOn(k, st.Entry(way) + (int)way * 1.0, way);
                                int near = PassEnds.NearestIndex(pts, from.Easting, from.Northing);
                                var end = PassEnds.Find(pts, near, orderForward == (way == Along.WithTrack), insideTurn, turnLine, insideField);
                                double today = end is { } pe ? AlongAb(pe.Crossing.Easting, pe.Crossing.Northing) : double.NaN;
                                cases++;
                                if (Math.Abs(today - st.Exit(way)) <= 1.0) continue;
                                // Why: read from the fence itself, between the two ends, every 10 cm.
                                var judge = new TurnJudge(inputs);
                                // Three metres in from each end the table has the pass well inside the turn line.
                                double inFrom = Math.Min(3, st.Length / 2);
                                bool todayHasIt = insideTurn(table.PointOn(k, st.From + inFrom, way)) || insideTurn(table.PointOn(k, st.To - inFrom, way));
                                string why;
                                if (!todayHasIt) why = "A today's turn line is not round this part of the field";
                                else if (double.IsNaN(today)) why = "B today finds no end";
                                else
                                {
                                    double lo = Math.Min(today, st.Exit(way)), hi = Math.Max(today, st.Exit(way)), least = double.MaxValue, inside = 0, longest = 0;
                                    for (double s = lo; s <= hi; s += 0.1)
                                    {
                                        var q = table.PointOn(k, s, way);
                                        double d = judge.FenceDistance(q.Easting, q.Northing);
                                        least = Math.Min(least, d);
                                        inside = d >= rig.FromBoundary ? inside + 0.1 : 0;
                                        longest = Math.Max(longest, inside);
                                    }
                                    bool todayFurther = (today - st.Exit(way)) * (int)way > 0;
                                    why = least < 0 ? (todayFurther ? "C today drives on over the fence" : "D the table drives on over the fence")
                                        : least <= PassTable.InsideFence ? (todayFurther ? "E today drives on within half a metre of the fence" : "F the table drives on within half a metre of the fence")
                                        // A pass that leaves the turn line at under 3 degrees is on it a metre or two more.
                                        : !todayFurther && least >= rig.FromBoundary - PassTable.OnTurnLine - 0.01 ? "K the table drives on along the turn line, on it"
                                        : longest < 20 ? (todayFurther ? "G today drives on to a run under 20 m" : "H the table drives on to a run under 20 m")
                                        : todayFurther ? "I today drives on, the table stops" : "J the table drives on, today stops";
                                    why += FormattableString.Invariant($" (nearest the fence {least:F2} m, longest run between {longest:F1} m)");
                                }
                                differences.Add(new Difference($"{field.Name}|{field.Tracks[t].Name}|{rig.Name}", k, way, st.Exit(way), today,
                                    $"{why}; stretch {st.From:F1}..{st.To:F1} of {stretches.Count}"));
                            }
                    }
                }
            }
        return (cases, differences);
    }

    [Test]
    public void Where_a_pass_ends_the_table_and_the_present_method_agree()
    {
        var (cases, differences) = Compare();
        TestContext.Out.WriteLine($"{cases} ends; {differences.Count} more than 1 m apart");
        foreach (var g in differences.GroupBy(d => d.What[..1]).OrderBy(g => g.Key))
            TestContext.Out.WriteLine($"GROUP {g.Count()} {g.First().What.Split(" (")[0].Split(";")[0]}");
        foreach (var d in differences.Where(d => d.What[0] is not 'A'))
            TestContext.Out.WriteLine(FormattableString.Invariant($"  {d.Case} pass {d.Pass} {d.Way}: table {d.Table:F1}, today {d.Today:F1} ({d.What})"));
        Assert.That(cases, Is.GreaterThan(5000));
        // Where the two differ, the fence itself says the table is right, or that the two rules differ as meant.
        // D, F, H: the table would drive where it may not. I: it would stop with nothing to stop it.
        Assert.That(differences.Where(d => d.What[0] is 'D' or 'F' or 'H' or 'I').Select(d => $"{d.Case} pass {d.Pass} {d.Way}: {d.What}"), Is.Empty);
        Assert.That(differences.Count(d => d.What[0] is not 'A'), Is.LessThanOrEqualTo(25), "differences that are not a part of the field today's turn line leaves out");
    }
}
