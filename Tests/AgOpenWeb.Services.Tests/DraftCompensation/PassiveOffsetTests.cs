// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.DraftCompensation;
using TrackModel = AgOpenWeb.Models.Track.Track;
using static System.Math;
using AgOpenWeb.Models.Track;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public class PassiveOffsetTests
{
    private const double Inch = .0254, Tow = 6, Radius = 100;

    // Signed inches relative to travel. Measure the working centre against the
    // analytic line or circle, independently of the receiver and its projector.
    private record Score(double Tractor, double Bias, double Rms, double Peak, double Projection);

    private static Score Drive(bool curve, int direction, bool enabled, double antenna, double drift)
    {
        var config = new ConfigurationStore();
        var tool = config.Tool;
        tool.IsToolRearFixed = tool.IsToolFrontFixed = false;
        tool.IsToolTrailing = tool.CurveCompensation = true;
        tool.ContinuousDraftEnabled = enabled;
        tool.TrailingHitchLength = Tow;
        tool.Offset = 6 * Inch;
        tool.ImplementGpsAntennaRight = antenna * Inch;
        var guidance = new GuidanceStep(config, null!, null!, null!, null!);
        var plane = new LocalPlane(new Wgs84(48,-97), new SharedFieldProperties());
        var now = DateTime.UnixEpoch;
        using var service = new PassiveGuidanceService(config, null, null, () => now);
        var pos = new Position { Speed = 2 };
        Vec3 Point(double s) => curve
            ? new Vec3(Radius*(1-Cos(s/Radius)), Radius*Sin(s/Radius), s/Radius)
            : new Vec3(0,s,0);
        var track = curve ? TrackModel.FromCurve("arc", Enumerable.Range(-600,1201)
            .Select(i => Point(i*.2)).ToList(), false) : TrackModel.FromABLine("AB",Point(-120),Point(120));
        track.NoPassOffset = true;
        var start = Point(-90*direction);
        double x = start.Easting - direction*Tow*Sin(start.Heading);
        double y = start.Northing - direction*Tow*Cos(start.Heading);
        double offset = 0, sum = 0, squares = 0, peak = 0, tractor = 0, projection = 0;
        for (int i = 0; i < 900; i++)
        {
            now = now.AddMilliseconds(100);
            var p = Point(direction*(i*.2-90));
            double h = p.Heading + (direction < 0 ? PI : 0);
            double tx = p.Easting + offset*Cos(h), ty = p.Northing - offset*Sin(h);
            double slip = i >= 150 ? drift*Inch*.2/Tow : 0;
            double a = Atan2(tx-x-slip*Cos(h),ty-y+slip*Sin(h));
            x = tx - Tow*Sin(a);
            y = ty - Tow*Cos(a);
            double correction = service.Update(guidance,pos,track,plane,0,0,tx,ty,h,
                new Vec3(x,y,a),a,true,true,true,true,true,true,true,false,false,false,new Vec3(tx,ty,h));
            if (enabled && !service.Feedback.HasValidImplementError) Assert.Fail($"No feedback at {i}");
            if (!enabled && correction != 0) Assert.Fail("Correction while disabled");
            // Reproduce GuidanceStep's target composition, then model tractor lag.
            double shift = PassGeometry.ToolShift(tool.Offset,direction > 0);
            double target = direction*(PassGeometry.Offset(track,0,config.ActualToolWidth,0,shift)+correction);
            if (i >= 600)
            {
                double ex = x + 6*Inch*Cos(a), ny = y - 6*Inch*Sin(a);
                double error = direction*(curve ? Radius-Sqrt((Radius-ex)*(Radius-ex)+ny*ny) : ex)/Inch;
                if (enabled) projection = Max(projection,Abs(direction*service.Feedback.ImplementCrossTrackErrorMeters/Inch-error));
                sum += error;
                squares += error*error;
                peak = Max(peak,Abs(error));
                tractor += offset/Inch;
            }
            offset += (target-offset)*(1-Exp(-.1/1.2));
        }
        return new(tractor/300,sum/300,Sqrt(squares/300),peak,projection);
    }

    [TestCase(0, 1)]
    [TestCase(180, -1)]
    public void KnownAntennaCoordinateRecoversWorkingCenter(int heading, int direction)
    {
        // Tractor 10 in left, planter 6 in right plus 4 in drift, antenna 12 in right.
        var track = TrackModel.FromABLine("AB", new Vec3(0,0,0), new Vec3(0,100,0));
        track.NoPassOffset = true;
        double tractor = PassGeometry.Offset(track, 0, 1, 0,
            PassGeometry.ToolShift(6*Inch, direction > 0)) - direction*4*Inch;
        Assert.That(tractor/Inch, Is.EqualTo(-10*direction).Within(1e-9));
        Assert.That(ImplementWorkingPoint.TryProject(direction*12*Inch, 0, 0, 12*Inch,
            0, heading, 0, true, out double east, out double north), Is.True);
        Assert.That(east, Is.EqualTo(0).Within(1e-9));
        Assert.That(north, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void CombinedOffsets([Values(false,true)] bool curve, [Values(1,-1)] int direction,
        [Values(0,4,-4)] int drift)
    {
        var off = Drive(curve,direction,false,12,drift);
        var on = Drive(curve,direction,true,12,drift);
        var centered = Drive(curve,direction,true,0,drift);
        TestContext.Progress.WriteLine(FormattableString.Invariant(
            $"OFFSET,{curve},{direction},{drift},{off.Bias:F4},{on.Tractor:F4},{on.Bias:F4},{on.Rms:F4},{on.Peak:F4},{on.Projection:F4},{Abs(on.Bias-centered.Bias):F6}"));
        Assert.That(on.Projection, Is.LessThan(.05));
        Assert.That(on.Bias, Is.EqualTo(centered.Bias).Within(.01));
        Assert.That(off.Tractor, Is.EqualTo(-6).Within(.01));
        if (!curve) Assert.That(off.Bias, Is.EqualTo(drift).Within(.05));
        if (curve || drift != 0) Assert.That(on.Rms, Is.LessThan(off.Rms));
        if (!curve) Assert.That(on.Tractor, Is.EqualTo(-6-drift).Within(.5));
    }
}
