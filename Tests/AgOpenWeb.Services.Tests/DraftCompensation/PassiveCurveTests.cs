// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.DraftCompensation;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Pipeline;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public sealed class PassiveCurveTests
{
    private sealed class Replay : IDisposable
    {
        private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly ImplementGpsUdpReceiver _receiver = new();
        private readonly LocalPlane _plane = new(new Wgs84(48.4, -97.5), new SharedFieldProperties());
        private readonly ContinuousDraftGuidance _guide;

        public Replay() => _guide = new(_receiver, () => _now);
        public void Dispose() { _guide.Dispose(); _receiver.Dispose(); }
        public void Wait() => _now = _now.AddSeconds(2);

        public double Step(TrackModel track, IReadOnlyList<Vec3>? nominal, double offset, Vec3 tractor, Vec3 implement,
            bool enabled = true, bool reverse = false, bool turn = false, bool fresh = true, int quality = 4)
        {
            _now = _now.AddMilliseconds(200);
            if (fresh)
            {
                var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(implement.Northing, implement.Easting));
                static double Dm(double x) => Math.Floor(Math.Abs(x)) * 100 + (Math.Abs(x) % 1) * 60;
                var body = FormattableString.Invariant($"PAOGI,123456.00,{Dm(w.Latitude):0000.00000000},{(w.Latitude >= 0 ? "N" : "S")},{Dm(w.Longitude):00000.00000000},{(w.Longitude >= 0 ? "E" : "W")},{quality},12,0.9,100,0,4.86,0,0,0,0,W1,D1");
                int check = 0;
                foreach (char c in body) check ^= c;
                _receiver.ProcessDatagram(Encoding.ASCII.GetBytes("$" + body + $"*{check:X2}"), _now);
                Assert.That(_receiver.LatestFix?.ReceivedUtc, Is.EqualTo(_now));
            }
            return _guide.Update(2.5, tractor.Easting, tractor.Northing, track, _plane,
                offset, enabled, true, reverse, turn, 0, 0, 1, nominalCurve: nominal);
        }
    }

    private static Vec3 Point(double radius, int side, double theta, double offset = 0)
        => new(side * radius * (1 - Math.Cos(theta)) + offset * Math.Cos(theta),
            radius * Math.Sin(theta) - side * offset * Math.Sin(theta), side * theta);

    private static TrackModel Circle(double radius, int side, bool closed)
    {
        double step = 2 * Math.PI / 500;
        return TrackModel.FromCurve("arc", Enumerable.Range(-250, closed ? 500 : 501)
            .Select(i => Point(radius, side, i * step)).ToList(), closed);
    }

    [TestCase(0.0)]
    [TestCase(2.0)]
    public void OpenCurveUsesFixedToolPassThroughEntryWithSideOffset(double nudge)
    {
        var config = new ConfigurationStore();
        config.Tool.Offset = .7;
        var step = new GuidanceStep(config, null!, null!, null!, null!);
        var track = TrackModel.FromCurve("entry", Enumerable.Range(0, 81)
            .Select(i => Point(120, 1, i / 120.0)).ToList(), false);
        track.NoPassOffset = true;
        var path = step.NominalCurvePass(track, 0, nudge)!;
        Assert.That(path[0].Northing, Is.LessThan(-10));
        Assert.That(path.Min(p => Math.Abs(p.Easting - nudge) + Math.Abs(p.Northing)), Is.LessThan(.1));
        config.Tool.Offset = -.7;
        Assert.That(step.NominalCurvePass(track, 0, nudge), Is.SameAs(path));
        using var replay = new Replay();
        var tractor = Point(120, 1, .2, nudge);
        var implement = Point(120, 1, .15, nudge + .35);
        double correction = 0;
        for (int i = 0; i < 35; i++) correction = replay.Step(track, path, nudge, tractor, implement);
        Assert.That(correction, Is.LessThan(0));
        Assert.That(step.NominalCurvePass(track, 0, nudge), Is.SameAs(path));
    }

    [TestCase(1, 0, .4, false)]
    [TestCase(-1, 6, -.4, false)]
    [TestCase(1, -6, .4, true)]
    public void CorrectsEitherSideOfTheSelectedPassAndKeepsTurnDropoutAndReverseGates(
        int side, double selected, double error, bool closed)
    {
        using var replay = new Replay();
        const double radius = 100;
        var track = Circle(radius, side, closed);
        var nominal = CurveProcessing.CreateOffsetCurve(track.Points, selected);
        var tractor = Point(radius, side, .06, selected);
        double Step(bool turn = false, bool reverse = false, bool fresh = true, int quality = 4)
            => replay.Step(track, nominal, selected, tractor, Point(radius, side, 0, selected + error),
                reverse: reverse, turn: turn, fresh: fresh, quality: quality);

        double WaitForCorrection()
        {
            for (int i = 0; i < 30; i++)
            {
                double correction = Step();
                if (Math.Abs(correction) > 1e-6) return correction;
            }
            Assert.Fail("No correction after the controller interval");
            return 0;
        }

        for (int i = 0; i < 20; i++)
            Assert.That(replay.Step(track, nominal, selected, tractor, Point(radius, side, 0, selected)),
                Is.EqualTo(0).Within(0.005), "centered on the parallel pass, not the original curve");
        Assert.That(Math.Sign(WaitForCorrection()), Is.EqualTo(-Math.Sign(error)));
        Assert.That(Step(turn: true), Is.Zero);
        Assert.That(Step(), Is.Zero);
        Assert.That(WaitForCorrection(), Is.Not.Zero);
        Assert.That(Step(reverse: true), Is.Zero);
        Assert.That(Step(), Is.Zero);
        Assert.That(WaitForCorrection(), Is.Not.Zero);
        Assert.That(Step(quality: 5), Is.Zero);
        Assert.That(Step(), Is.Zero);
        Assert.That(WaitForCorrection(), Is.Not.Zero);
        replay.Wait();
        Assert.That(Step(fresh: false), Is.Zero);
        Assert.That(Step(), Is.Zero);
        Assert.That(replay.Step(track, nominal, selected + 6, tractor, Point(radius, side, 0, selected + error)),
            Is.Zero, "pass change clears learned correction");
    }

    [Test]
    public void ClosedPassWrapsAndAmbiguousCrossingIsRejected()
    {
        var loop = Circle(60, 1, true);
        Vec3 tractor = Point(60, 1, -Math.PI + .035);
        Vec3 implement = Point(60, 1, Math.PI - .035, .3);
        Assert.That(PassiveCurvePass.TryError(loop.Points, true,
            tractor.Easting, tractor.Northing, implement.Easting, implement.Northing, 4.3, out double error),
            Is.True);
        Assert.That(error, Is.EqualTo(.3).Within(.01));

        Vec3[] bow = [new(-40, -40, 0), new(40, 40, 0), new(-40, 40, 0), new(40, -40, 0)];
        Assert.That(PassiveCurvePass.TryError(bow, false, 3, 3, 0, 0, 4.3, out _), Is.False);
    }

    [TestCase(25, 1, 1, 0)]
    [TestCase(45, -1, -1, 0)]
    [TestCase(100, 1, -1, 6)]
    [TestCase(150, -1, 1, -6)]
    public void MatchedCircularTowSimulationReducesImplementError(double radius, int side, int travel, double selected)
    {
        var track = Circle(radius, side, true);
        var nominal = CurveProcessing.CreateOffsetCurve(track.Points, selected);
        (double Rms, double PeakOffset) Run(bool enabled)
        {
            using var replay = new Replay();
            const double dt = .2, speed = 2.5, tow = 6;
            double theta = 0, correction = 0, peak = 0, ss = 0;
            Vec3 tool = Point(radius, side, -travel * tow / radius, selected);
            int count = 0;
            for (int i = 0; i < 600; i++)
            {
                theta += travel * speed * dt / (radius - side * selected);
                Vec3 tractor = Point(radius, side, theta, selected + correction);
                // Quasistatic towed axle: move only along the hitch-to-axle line
                // and preserve the drawbar length. No hardware or GNSS socket.
                double dx = tool.Easting - tractor.Easting, dy = tool.Northing - tractor.Northing;
                double len = Math.Sqrt(dx * dx + dy * dy);
                tool = new(tractor.Easting + dx * tow / len, tractor.Northing + dy * tow / len, 0);
                double updated = replay.Step(track, nominal, selected, tractor, tool, enabled);
                Assert.That(Math.Abs(updated - correction), Is.LessThanOrEqualTo(.20000001));
                correction = updated;
                peak = Math.Max(peak, Math.Abs(correction));
                if (i < 200) continue;
                double actualR = Math.Sqrt(Math.Pow(tool.Easting - side * radius, 2) + tool.Northing * tool.Northing);
                double error = actualR - (radius - side * selected);
                ss += error * error;
                count++;
            }
            return (Math.Sqrt(ss / count), peak);
        }
        var off = Run(false);
        var on = Run(true);
        TestContext.WriteLine($"R={radius}m turn={side} travel={travel} pass={selected}m RMS={off.Rms:F5}m -> {on.Rms:F5}m peak correction={on.PeakOffset:F3}m");
        Assert.That(on.PeakOffset, Is.InRange(.01, 1.0));
        Assert.That(on.Rms, Is.LessThan(off.Rms * .55));
    }
}
