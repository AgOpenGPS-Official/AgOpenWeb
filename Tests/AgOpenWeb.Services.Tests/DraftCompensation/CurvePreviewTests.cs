// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.DraftCompensation;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public class CurvePreviewTests
{
    [TestCase(1)]
    [TestCase(-1)]
    public void SimulatorTrimFadesOnExitAndDampingOpposesMotion(int sign)
    {
        Assert.That(CurvePreview.InsideTrim(sign*.4, -sign*.06, 0), Is.EqualTo(sign*.039).Within(1e-9));
        Assert.That(CurvePreview.InsideTrim(sign*.4, sign*.06, 0), Is.Zero);
        Assert.That(CurvePreview.InsideTrim(0, -sign*.06, 0), Is.Zero);
        Assert.That(CurvePreview.InsideTrim(sign*.4, -sign*.06, sign*.04), Is.Zero);
        Assert.That(CurvePreview.StraightDamping(0, sign*.04), Is.EqualTo(-sign*.02));
        Assert.That(CurvePreview.StraightDamping(.11, sign*.04), Is.Zero);
        Assert.That(CurvePreview.StraightDamping(.01, 0), Is.Zero);
    }

    [Test]
    public void CalibrationWaitsForHostBeforeStartingNextPhase()
    {
        var sim = new SimulatorConfig { Preview = new(-1, 1, "Start") };
        var initial = sim.Preview;
        var test = new DrillCalibration();
        var next = test.Step(sim, initial, true, 0, 0, 0, 0, 0, 2, 0);
        Assert.That(sim.Preview, Is.SameAs(initial));
        Assert.That(next.Seconds, Is.EqualTo(SimulatorConfig.TestRight));
        Assert.That(test.Step(sim, initial, true, 0, 0, 0, 0, 0, 2, .1), Is.SameAs(next));
    }

    [Test]
    public void CalibrationMeasuresMotionAfterCommandAndCancelsOnDropout()
    {
        var sim = new SimulatorConfig { Preview = new(-1, 1, "Start") };
        var test = new DrillCalibration();
        void Step(double t, double e, double offset, bool valid = true) =>
            sim.Preview = test.Step(sim, sim.Preview!, valid, 0, offset, e, 2*t, 0, 2, t);
        Step(0,0,0);
        Step(4,0,-.1);
        Step(5,-.04,-.1);
        Step(5.5,-.065,-.1);
        Assert.That(sim.Preview!.Seconds, Is.EqualTo(SimulatorConfig.Recentering));
        Step(6,0,0);
        Step(7,0,0);
        Assert.That(sim.Preview.Seconds, Is.EqualTo(SimulatorConfig.Recentering));
        Step(8,0,0);
        Assert.That(sim.Preview.Seconds, Is.EqualTo(SimulatorConfig.TestLeft));
        Step(9,0,.1);
        Step(9.5,-.07,.1);
        Assert.That(sim.Preview.Seconds, Is.EqualTo(SimulatorConfig.TestLeft));
        Step(10,.065,.1);
        Assert.That(sim.Preview.RightDriftSeconds, Is.EqualTo(1.5));
        Assert.That(sim.Preview.LeftDriftSeconds, Is.EqualTo(1));
        Assert.That(sim.Preview.Seconds, Is.EqualTo(1.25));
        sim.Preview = new(-1, 1, "Start");
        Step(10,0,0);
        Step(11,0,0,false);
        Assert.That(sim.Preview!.Seconds, Is.Zero);
    }

    [TestCase(0)]
    [TestCase(Math.PI)]
    public void ClosedSeamGivesSameOutwardCorrectionInBothTravelDirections(double heading)
    {
        var path = Enumerable.Range(0, 720).Select(i => {
            double angle = i * Math.Tau / 720;
            return new Vec3(50 * (1-Math.Cos(angle)), 50 * Math.Sin(angle), angle);
        }).ToList();
        double result = CurvePreview.Offset(path, true, 0, 0, heading, 2, 4, 1.2, 6, -1, .5);
        Assert.That(result, Is.EqualTo(50-Math.Sqrt(2500+36-1-.25)).Within(.005));
        Assert.That(CurvePreview.Offset(path, false, 0, 0, heading, 2, 4, 1.2, 6, -1, .5), Is.Zero);
    }

    [TestCase(2, 6, 1)]
    [TestCase(3, 8, -1)]
    [TestCase(1.5, 4, -1)]
    public void CompareSCurveExit(double speed, double tow, int side)
    {
        // Identical S course, first-order tractor and constrained trailer for both runs.
        const double dt=.2, delay=1.2;
        double step = speed*dt;
        var path = new List<Vec3>();
        double x=0,y=0,h=0;
        for (int i=0; i<520; i++)
        {
            path.Add(new Vec3(x,y,h));
            double k = i is >= 80 and < 180 ? side/55.0 : i is >= 230 and < 330 ? -side/55.0 : 0;
            h+=step*k;
            x+=step*Math.Sin(h);
            y+=step*Math.Cos(h);
        }
        double Run(bool preview)
        {
            var twol = new TwolPassiveController();
            double shift=0, e=0, n=0, sum=0;
            int count=0;
            for(int i=40;i<470;i++)
            {
                var p=path[i];
                double te=p.Easting+shift*Math.Cos(p.Heading), tn=p.Northing-shift*Math.Sin(p.Heading);
                double dx=e-te, dy=n-tn, length=Math.Sqrt(dx*dx+dy*dy);
                e=te+tow*dx/length;
                n=tn+tow*dy/length;
                Assert.That(PassiveCurvePass.TryError(path,false,te,tn,e,n,tow,out double error),Is.True);
                double feedback=twol.Update(DateTime.UnixEpoch.AddSeconds(i*dt),error,0,4,100,100,100,100,1,true);
                double feed=preview ? CurvePreview.Offset(path,false,te,tn,p.Heading,speed,4,delay,tow,0,0) : 0;
                shift+=(Math.Clamp(feedback+feed,-1,1)-shift)*(1-Math.Exp(-dt/delay));
                if(i is >= 180 and < 230 or >= 330 and < 380) {sum+=error*error;count++;}
            }
            return Math.Sqrt(sum/count);
        }
        var baseline=Run(false);
        var predictive=Run(true);
        TestContext.WriteLine($"Exit RMS speed={speed}, tow={tow}: {baseline:F4} -> {predictive:F4} m");
        Assert.That(predictive, Is.LessThan(baseline));
    }
}
