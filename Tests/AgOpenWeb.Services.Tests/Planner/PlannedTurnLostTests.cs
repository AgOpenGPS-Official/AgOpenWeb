// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A U-turn the tractor ran more than 4 m wide of. The turn was taken as done and AutoSteer went on:
/// the line of the next pass, 20 to 35 m away, steered the tractor to it and across it (up to 119 m off it with the
/// beta robot on a round field, 15 km/h where the app asked 8, 27 Dec 2026). Now AutoSteer goes off and says why.
/// Wheels slower than the turn asks stand for the speed: the rig drives at one speed.
/// </summary>
[TestFixture]
public class PlannedTurnLostTests
{
    // The tractor's own time, a tenth of a second a fix, so a run does not hang on how busy the computer is
    // (GuidanceStep picks the nearest pass again every 0.66 s with AutoSteer off).
    private readonly TestClock _clock = new();

    [SetUp]
    public void TractorsTime() => Clock.Set(_clock);

    [TearDown]
    public void ComputersTime() => Clock.Reset();

    private static readonly FieldInfo PoseE = PoseField("_e"), PoseN = PoseField("_n"), PoseH = PoseField("_h");

    private static FieldInfo PoseField(string name) =>
        typeof(PlannedTurnRig).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException($"PlannedTurnRig has no {name}: the tractor's pose is kept elsewhere now");

    // Without the fix the tractor was 27.0, 26.9 and 33.2 m off the next pass with AutoSteer on.
    [TestCase("Olival", "6m-r6", 10.0, false), TestCase("Quinta Torta", "12m-r8", 7.5, false),
     TestCase("Couto Ribeira", "3m-r6", 10.0, false), TestCase("Olival", "6m-r6", 10.0, true)]
    public void A_turn_the_tractor_runs_wide_of_takes_AutoSteer_off(string fieldName, string rigName, double rate, bool stanley)
    {
        using var rig = RigOn(fieldName, rigName, stanley);
        double wheels = 0, worst = 0;
        GpsCycleResult? stopped = null;
        bool driven = false;
        for (int i = 0; i < 2500 && stopped == null; i++)
        {
            driven |= rig.Last?.YouTurn is { IsExecuting: true };
            var r = FixWithSlowWheels(rig, ref wheels, rate);
            if (!rig.AutoSteerOn) stopped = r;
            else if (r.YouTurn is not { IsExecuting: true } && r.Guidance is { } g) worst = Math.Max(worst, Math.Abs(g.CrossTrackError));
        }

        Assert.That(driven, Is.True, "no U-turn was driven");
        Assert.That(worst, Is.LessThan(4), "AutoSteer steered to a pass from this far, in metres");
        Assert.That(stopped, Is.Not.Null, "AutoSteer stayed on in a turn the tractor ran wide of");
        Assert.That(stopped!.AutoSteerDisengagedThisCycle, Is.True);
        Assert.That(stopped.DisengageReason, Is.EqualTo(GpsPipelineService.TurnLostReason));

        // The turn is let go, and AutoSteer stays off until the operator engages it.
        var after = FixWithSlowWheels(rig, ref wheels, rate);
        Assert.That(rig.AutoSteerOn, Is.False);
        Assert.That(after.YouTurn is { IsExecuting: true }, Is.False);
    }

    [Test]
    public void Wheels_that_follow_the_turn_drive_it_with_AutoSteer_on()
    {
        using var rig = RigOn("Olival", "6m-r6", stanley: false);
        double wheels = 0;
        for (int i = 0; i < 2500 && rig.AutoSteerOn && rig.Turns.Count == 0; i++) FixWithSlowWheels(rig, ref wheels, 40);
        Assert.That(rig.Turns, Is.Not.Empty);
        Assert.That(rig.AutoSteerOn, Is.True);
    }

    // The path ends going north at 0, 10. A fix that comes late, past it on its line, is a turn driven.
    [TestCase(0.5, 15, 10, true, TestName = "Past the end on the pass: driven")]
    [TestCase(2.0, 15, 10, false, TestName = "Past the end beside the pass: lost")]
    [TestCase(0.5, 15, 80, false, TestName = "Past the end across the pass: lost")]
    [TestCase(0.5, 5, 0, false, TestName = "Before the end: lost")]
    [TestCase(double.NaN, 15, 0, false, TestName = "A place that is no number: lost")]
    public void Past_the_turns_end(double e, double n, double headingDeg, bool past)
    {
        var path = new List<Vec3> { new(5, 5, 0), new(0, 9, 0), new(0, 10, 0) };
        Assert.That(GuidanceStep.IsPastTurnEnd(path, e, n, headingDeg * Math.PI / 180), Is.EqualTo(past));
    }

    private static PlannedTurnRig RigOn(string fieldName, string rigName, bool stanley)
    {
        var rig = new PlannedTurnRig(new CorpusCase(PlannerCorpus.Farm.Single(f => f.Name == fieldName), 0,
            PlannerCorpus.Rigs.Single(r => r.Name == rigName), false, new TurnMode(TurnOrder.Normal), "normal"), stanley: stanley);
        rig.PutOn(0, rig.Planner!.Stretches(0)[0].Entry(Along.WithTrack) + 5, Along.WithTrack);
        return rig;
    }

    // One fix of the rig, then the tractor's step made again with the wheels turning at most rate degrees a second
    // towards the app's angle.
    private GpsCycleResult FixWithSlowWheels(PlannedTurnRig rig, ref double wheels, double rate)
    {
        _clock.AdvanceMs(100);
        const double wheelbase = 2.9; // PlannedTurnRig's
        double e = rig.Position.Easting, n = rig.Position.Northing, h = rig.Heading;
        var r = rig.Fix();
        double step = Math.Sqrt(Math.Pow(rig.Position.Easting - e, 2) + Math.Pow(rig.Position.Northing - n, 2));
        double most = rate * 0.1;
        wheels += Math.Clamp(rig.Pipeline.SimulatorSteerAngle - wheels, -most, most);
        h += step / wheelbase * Math.Tan(wheels * Math.PI / 180.0);
        PoseE.SetValue(rig, e + Math.Sin(h) * step);
        PoseN.SetValue(rig, n + Math.Cos(h) * step);
        PoseH.SetValue(rig, h);
        return r;
    }
}
