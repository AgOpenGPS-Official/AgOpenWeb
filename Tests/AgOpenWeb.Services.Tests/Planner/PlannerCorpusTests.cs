// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>The corpus is what it says it is (step 1.1 of Plans/UTURN_PLANNER_BUILD_PLAN.md).</summary>
[TestFixture]
public class PlannerCorpusTests
{
    private static double Area(IReadOnlyList<Vec2> ring)
    {
        double a = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            a += ring[j].Easting * ring[i].Northing - ring[i].Easting * ring[j].Northing;
        return Math.Abs(a) / 2;
    }

    private static (double EastWest, double NorthSouth) Span(IReadOnlyList<Vec2> ring) =>
        (ring.Max(p => p.Easting) - ring.Min(p => p.Easting), ring.Max(p => p.Northing) - ring.Min(p => p.Northing));

    [Test]
    public void The_farm_fields_come_with_their_obstacles()
    {
        var farm = PlannerCorpus.Farm.ToDictionary(f => f.Name);
        Assert.That(farm.Keys, Is.EquivalentTo(new[] { "Quinta Torta", "Baetas", "Couto Ribeira", "Olival", "Tapada da Casa" }));
        // The sizes the spike's export listed for them, and the obstacles the job harness drives them with.
        Assert.That(Area(farm["Quinta Torta"].Fence) / 10000, Is.EqualTo(15.3).Within(0.1));
        Assert.That(Area(farm["Olival"].Fence) / 10000, Is.EqualTo(3.8).Within(0.1));
        Assert.That(farm["Olival"].Obstacles, Has.Count.EqualTo(13));
        Assert.That(farm["Tapada da Casa"].Obstacles, Has.Count.EqualTo(82));
        Assert.That(farm["Quinta Torta"].Tracks.Select(t => t.Name), Is.EqualTo(new[] { "AB 0°", "AB 25°", "AB 70°", "Curve" }));
        Assert.That(farm["Quinta Torta"].Tracks[3].Points, Has.Count.EqualTo(101));
        // Olival's obstacles: eleven of 1 to 7 square metres and two of about 52 (the round of 4 Dec, job J2).
        var sizes = farm["Olival"].Obstacles.Select(Area).OrderBy(a => a).ToList();
        Assert.That(sizes.Take(11), Has.All.InRange(0.5, 8));
        Assert.That(sizes.Skip(11), Has.All.InRange(45, 60));
    }

    [Test]
    public void The_generated_fields_are_the_spikes()
    {
        Assert.That(PlannerCorpus.Generated, Has.Count.EqualTo(36));
        Assert.That(PlannerCorpus.GeneratedWithObstacles, Has.Count.EqualTo(18));
        // As the spike's export of them to AgOpenGPS listed them (fields.txt, 4 Dec 2026).
        var g04 = PlannerCorpus.Field("G04 sidebay");
        Assert.That(Area(g04.Fence) / 10000, Is.EqualTo(5.9).Within(0.06));
        Assert.That(Span(g04.Fence).EastWest, Is.EqualTo(367).Within(1));
        Assert.That(Span(g04.Fence).NorthSouth, Is.EqualTo(346).Within(1));
        Assert.That(g04.Tracks[0].Name, Is.EqualTo("AB 108 deg"));
        Assert.That(g04.Tracks[0].Points[0].Easting, Is.EqualTo(-47.7).Within(0.06));
        Assert.That(g04.Tracks[0].Points[0].Northing, Is.EqualTo(15.1).Within(0.06));
        var i01 = PlannerCorpus.Field("I01 blob");
        Assert.That(Area(i01.Fence) / 10000, Is.EqualTo(8.9).Within(0.06));
        Assert.That(Span(i01.Fence).EastWest, Is.EqualTo(325).Within(1));
        Assert.That(Span(i01.Fence).NorthSouth, Is.EqualTo(425).Within(1));
        Assert.That(i01.Obstacles, Has.Count.EqualTo(2));
        Assert.That(i01.Tracks[0].Name, Is.EqualTo("AB 40 deg"));
    }

    [Test]
    public void The_fields_from_issues_come_after_the_others_as_their_dumps_had_them()
    {
        // Last: a field added there leaves every other case, and so the samples of the corpus, where they were.
        Assert.That(PlannerCorpus.Fields.TakeLast(PlannerCorpus.FromIssues.Count), Is.EqualTo(PlannerCorpus.FromIssues));
        Assert.That(PlannerCorpus.FromIssues.Select(f => f.Name), Has.All.StartWith("#"));
        // #1307: the dump's field, 3.02 ha, with the curve drawn from one rounded corner to the other.
        var rounded = PlannerCorpus.Field("#1307 rounded");
        Assert.That(Area(rounded.Fence) / 10000, Is.EqualTo(3.022).Within(0.001));
        Assert.That(rounded.Tracks.Single().Points, Has.Count.EqualTo(376));
    }

    [Test]
    public void Every_field_is_made_the_same_each_time()
    {
        string Print(CorpusField f) => f.Name + ":" + string.Join(" ", f.Fence.Concat(f.Obstacles.SelectMany(o => o)).Select(p => $"{p.Easting:R},{p.Northing:R}"))
            + "|" + string.Join("|", f.Tracks.Select(t => t.Name + string.Join(" ", t.Points.Select(p => $"{p.Easting:R},{p.Northing:R}"))));
        var first = PlannerCorpus.Fields.Select(Print).ToList();
        Assert.That(first, Is.Unique);
        Assert.That(first, Has.Count.EqualTo(5 + 36 + 18 + PlannerCorpus.FromIssues.Count));
        // Made a second time from nothing, not read from what was kept.
        var again = (IReadOnlyList<CorpusField>)typeof(PlannerCorpus)
            .GetMethod("Generate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, new object[] { 36, 7, false })!;
        Assert.That(again.Select(Print), Is.EqualTo(PlannerCorpus.Generated.Select(Print)));
    }

    [Test]
    public void Every_track_has_a_pass_the_judge_can_measure_against()
    {
        foreach (var field in PlannerCorpus.Fields)
        {
            Assert.That(field.Fence, Has.Count.GreaterThanOrEqualTo(4), field.Name);
            Assert.That(field.Tracks, Is.Not.Empty, field.Name);
            for (int t = 0; t < field.Tracks.Count; t++)
            {
                var judge = new TurnJudge(PlannerCorpus.Inputs(field, t, PlannerCorpus.Rigs[1], hard: false));
                Assert.That(judge.Line(0, Along.WithTrack).Count, Is.GreaterThanOrEqualTo(2), $"{field.Name} {field.Tracks[t].Name}");
                // The track itself runs through the field: some point of it is inside the fence.
                Assert.That(field.Tracks[t].Points.Any(p => judge.FenceDistance(p.Easting, p.Northing) > 0)
                    || field.Tracks[t].Points.Count == 2, $"{field.Name} {field.Tracks[t].Name} is nowhere in the field");
            }
        }
    }

    [Test]
    public void The_cases_are_every_field_track_rig_fence_and_mode()
    {
        int tracks = PlannerCorpus.Fields.Sum(f => f.Tracks.Count);
        var cases = PlannerCorpus.Cases().ToList();
        Assert.That(cases, Has.Count.EqualTo(tracks * 4 * 2 * 4));
        Assert.That(cases.Select(c => c.Id), Is.Unique);
        var one = cases.First(c => c.Id == "Olival|AB 159 deg|12m-r8|hard|skip1");
        Assert.That(one.Inputs.Field.FenceIsHard);
        Assert.That(one.Inputs.Field.Obstacles, Has.Count.EqualTo(13));
        Assert.That(one.Inputs.Rig.PassSpacing, Is.EqualTo(12));
        Assert.That(one.Inputs.Settings, Is.EqualTo(new TurnSettings(8, 3, PlannerCorpus.MaxTurnLength)));
        Assert.That(one.Mode, Is.EqualTo(new TurnMode(TurnOrder.Normal, 1)));
    }

    [Test]
    public void What_AgOpenGPS_did_is_recorded_against_fields_tracks_and_rigs_of_the_corpus()
    {
        foreach (var drive in PlannerCorpus.AgOpenGpsDrives)
        {
            var field = PlannerCorpus.Field(drive.Field);
            Assert.That(field.Tracks.Select(t => t.Name), Does.Contain(drive.Track), drive.Field);
            Assert.That(PlannerCorpus.Rigs.Select(r => r.Name), Does.Contain(drive.Rig), drive.Field);
            Assert.That(PlannerCorpus.Modes.Select(m => m.Name), Does.Contain(drive.Mode), drive.Field);
        }
    }
}
