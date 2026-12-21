// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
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

namespace AgOpenWeb.VehicleToolScenarios.Tests;

/// <summary>Closed loop around the production passive service with an independent drawbar model.</summary>
internal static class PassiveCourse
{
    private const double Dt = .1, Inch = .0254;
    private const int Entry = 150, Exit = 750, Finish = 1150, Switch = (Entry + Exit) / 2;
    internal record Route(string Name, Func<int, double> Curvature, Func<int, double> Drift, bool Curve = false, int? Reversal = null);
    internal static readonly Route[] Routes =
    {
        new("Straight", _ => 0, _ => 0),
        new("Left drift", _ => 0, _ => -.16),
        new("Right drift", _ => 0, _ => .16),
        new("Slope reversal", _ => 0, i => i < Switch ? -.16 : .16, Reversal: Switch),
        new("Left exit", _ => -1d/60, _ => 0, true),
        new("Right exit", _ => 1d/60, _ => 0, true),
        new("S bends", i => Sin((i-Entry)*2*PI/(Exit-Entry))/45, _ => 0, true)
    };

    internal record Score(double Rms, double Bias, double Peak, double Tractor, int Crossings, double? Recovery, double? ReversalRecovery = null);

    public static void Run(Journal journal, string? only)
    {
        foreach (var route in Routes)
        {
            Measure(route, null);
            if (!route.Curve)
                foreach (string motor in new[] { "keya", "cytron", "danfoss" })
                    Measure(route, motor);
        }

        void Measure(Route route, string? motor)
        {
            string label = "Passive " + (motor == null ? "" : motor + " ") + route.Name;
            if (only != null && !label.Contains(only, StringComparison.OrdinalIgnoreCase)) return;
            var off = DriveRoute(route, false, motor: motor);
            var on = DriveRoute(route, true, motor: motor);
            int goal = route.Curve ? 2 : 1;
            string recovery = on.Recovery?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? "unsettled";
            string reversal = route.Reversal == null ? "—" :
                on.ReversalRecovery?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? "unsettled";
            journal.PassiveRows.Add(FormattableString.Invariant(
                $"| {label} | {off.Rms:F2} | {on.Rms:F2} | {on.Bias:F2} | {on.Peak:F2} | {on.Tractor:F2} | {on.Crossings} | {reversal} | {recovery} | {goal} in {(on.Rms <= goal ? "met" : "missed")} |"));
            if (off.Rms > .01 ? on.Rms >= off.Rms : on.Rms > .01)
                journal.Add(new Finding("PASSIVE-TRACKING", Severity.Bug, "Passive failed to reduce drift or introduced an error on center."), label);
            // Guard the repeatable model independently of the provisional field accuracy goals.
            if (motor == null && (on.Rms > 1 || on.Peak > 3))
                journal.Add(new Finding("PASSIVE-COURSE", Severity.Bug,
                    "Reference course exceeded 1 inch RMS or 3 inches peak error."), label);
            if (motor != null && on.Crossings > 3)
                journal.Add(new Finding("PASSIVE-HUNTING", Severity.Bug, "Over three half-inch crossings on an AB motor trial."), label);
            if (route.Reversal != null && (on.ReversalRecovery is null or > 8 || on.Recovery >= 4.8))
                journal.Add(new Finding("PASSIVE-RECOVERY", Severity.Bug,
                    "Reversal took over 8 seconds or release took at least 4.8 seconds."), label);
            if (on.Recovery == null)
                journal.Add(new Finding("PASSIVE-EXIT", Severity.Bug, "Implement did not settle after exit."), label);
        }
    }

    internal static Score DriveRoute(Route route, bool enabled, double tow = 6, double speed = 2,
        double response = 1.2, SimulatorConfig.ReceiverTest receiver = SimulatorConfig.ReceiverTest.Normal,
        string? motor = null)
    {
        if (motor != null && route.Curve) throw new ArgumentException("Motor trials require an AB line.");
        TruthMachine? machine = null;
        if (motor != null)
        {
            machine = new TruthMachine(Machines.Puma, Machines.Trailing6 with { HitchLength = tow },
                0, new SystemSpec(Motor: motor)) { SpeedKmh = speed * 3.6 };
            machine.Place(0, 0, 0);
        }
        var config = new ConfigurationStore();
        double step = speed * Dt;
        config.Simulator.DrillReceiver = receiver;
        var tool = config.Tool;
        tool.IsToolRearFixed = tool.IsToolFrontFixed = false;
        tool.IsToolTrailing = tool.CurveCompensation = true;
        tool.ContinuousDraftEnabled = enabled;
        tool.TrailingHitchLength = tow;
        var guidance = new GuidanceStep(config, null!, null!, null!, null!);
        var plane = new LocalPlane(new Wgs84(48,-97), new SharedFieldProperties());
        var now = DateTime.UnixEpoch;
        using var service = new PassiveGuidanceService(config, null, null, null, () => now);
        var pos = new Position { Speed = speed };
        var path = new List<Vec3>();
        double x = 0, y = 0, h = 0;
        for (int i = 0; i <= Finish + 100; i++)
        {
            path.Add(new Vec3(x,y,h));
            double turn = i >= Entry && i < Exit ? step * route.Curvature(i) : 0;
            x += step * Sin(h + turn/2);
            y += step * Cos(h + turn/2);
            h += turn;
        }
        var track = route.Curve ? TrackModel.FromCurve(route.Name, path.ToList(), false)
            : TrackModel.FromABLine(route.Name, path[0], path[^1]);
        track.NoPassOffset = true;
        double east = 0, north = -tow, offset = 0, sum = 0, squares = 0, peak = 0, tractor = 0;
        int side = 0, crossings = 0, lastOutside = Exit - 1;
        int lastReversalError = route.Reversal.GetValueOrDefault() - 1;
        for (int i = 0; i < Finish; i++)
        {
            now = now.AddMilliseconds(100);
            var p = path[i];
            double tx = p.Easting + offset * Cos(p.Heading), ty = p.Northing - offset * Sin(p.Heading);
            // Side slip per metre traveled, then enforce a rigid drawbar.
            double slip = i >= Entry && i < Exit ? route.Drift(i)*step/tow : 0;
            double hx = tx, hy = ty;
            if (machine != null)
            {
                tx = machine.E;
                ty = machine.N;
                (hx, hy) = machine.HitchPin;
                east = machine.ToolAxE;
                north = machine.ToolAxN;
            }
            double heading = machine?.Heading ?? p.Heading;
            double angle = Atan2(hx-east-slip*Cos(heading), hy-north+slip*Sin(heading));
            east = hx - tow*Sin(angle);
            north = hy - tow*Cos(angle);
            double target = service.Update(guidance, pos, track, plane, 0, 0, tx, ty, heading,
                new Vec3(east,north,angle), angle, supportedPass:true, tractorFixed:true,
                simulatorEnabled:true, virtualOnly:true, hasToolPosition:true, isToolReady:true,
                autoSteerEngaged:true, reverse:false, isInYouTurn:false, isYouTurnTriggered:false, hitch:new Vec3(hx,hy,heading));
            if (receiver != SimulatorConfig.ReceiverTest.Normal && service.Diagnostics.Prediction != 0)
                throw new InvalidOperationException($"Predictive trim active during {receiver} at fix {i}");
            if (!double.IsFinite(target) || Abs(target) > tool.DraftMaximumOffsetMeters ||
                (!enabled && target != 0) || (enabled && i >= Entry && !service.Feedback.HasValidImplementError))
                throw new InvalidOperationException($"{route.Name} invalid feedback or offset at fix {i}: {target}");
            tractor = Max(tractor, Abs(machine?.E ?? offset)/Inch);
            if (machine == null) offset += (target-offset)*(1-Exp(-Dt/response));
            else
            {
                machine.ToolAxE = east;
                machine.ToolAxN = north;
                // Pure pursuit of a point ahead on the parallel tractor target.
                // TruthMachine integrates the motor and linkage in ten substeps.
                const double ahead = 4.5;
                double dxTarget = target - tx;
                double sideDistance = dxTarget * Cos(heading) - ahead * Sin(heading);
                double curvature = 2 * sideDistance / (ahead*ahead + dxTarget*dxTarget);
                machine.Advance(Dt, Atan(machine.V.Wheelbase * curvature)*180/PI);
            }
            if (i < Entry) continue;
            // Independent ground truth. Search near the trailing station on the untouched pass.
            double best = double.PositiveInfinity, error = 0;
            for (int j = i-(int)Math.Ceiling(tow/step)-15; j < i; j++)
            {
                var a = path[j];
                double dx = east-a.Easting, dy = north-a.Northing;
                double distance = dx*dx + dy*dy;
                if (distance >= best) continue;
                best = distance;
                error = (dx*Cos(a.Heading)-dy*Sin(a.Heading))/Inch;
            }
            peak = Max(peak, Abs(error));
            if (Abs(error) > .5)
            {
                if (side != 0 && side != Sign(error)) crossings++;
                side = Sign(error);
            }
            if (route.Reversal is int change && i >= change && i < Exit && Abs(error) > 1) lastReversalError = i;
            if (i < Exit) { sum += error; squares += error*error; }
            else if (Abs(error) > 1) lastOutside = i;
        }
        return new Score(Sqrt(squares/(Exit-Entry)), sum/(Exit-Entry), peak, tractor, crossings,
            SettlingTime(Exit, Finish, lastOutside),
            route.Reversal is int start ? SettlingTime(start, Exit, lastReversalError) : null);
    }
    private static double? SettlingTime(int start, int end, int lastOutside) =>
        end - 1 - lastOutside >= 20 ? (lastOutside + 1 - start) * Dt : null;
}
