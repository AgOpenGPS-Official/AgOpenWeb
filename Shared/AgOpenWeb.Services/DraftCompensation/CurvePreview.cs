// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.DraftCompensation;

/// <summary>Simulator-only drawbar feedforward. All distances are metres in pass order.</summary>
internal static class CurvePreview
{
    // At steady curvature, trim only measured inside error. Fade the trim as
    // the drill recovers or curvature disappears, including on a curve exit.
    internal static double InsideTrim(double feed, double error, double rate)
    {
        if (error * feed >= 0) return 0;
        double limit = Math.Min(.05, Math.Abs(feed) * .25);
        double steady = Math.Clamp(1 - Math.Abs(rate) / .03, 0, 1);
        return Math.Clamp(-.65 * error, -limit, limit) * steady;
    }

    // Oppose lateral motion near center, leaving steady draft correction intact.
    internal static double StraightDamping(double error, double rate) =>
        -Math.Clamp(rate * .6, -.02, .02) * Math.Clamp(2 - Math.Abs(error) / .05, 0, 1);

    public static double Offset(IReadOnlyList<Vec3> path, bool closed, double east, double north,
        double heading, double speed, double lookAhead, double response, double tow, double hitch, double behind,
        int projectedSegment = -1)
    {
        if (path.Count < 3 || tow < .5 || speed < .7 || response < 0) return 0;
        int count = closed ? path.Count : path.Count - 1;
        int nearest = -1;
        double best = double.PositiveInfinity, along = 0, dot = 0;
        // Reuse only a projection from this same fix. Repeated fixes require a fresh search.
        bool known = projectedSegment >= 0 && projectedSegment < count;
        int end = known ? projectedSegment + 1 : count;
        for (int i = known ? projectedSegment : 0; i < end; i++)
        {
            var a = path[i];
            var b = path[(i+1)%path.Count];
            double dx = b.Easting-a.Easting, dy = b.Northing-a.Northing;
            double len = Math.Sqrt(dx*dx + dy*dy);
            if (len < 1e-6) continue;
            double x = east-a.Easting, y = north-a.Northing;
            double s = Math.Clamp((x*dx+y*dy)/len, 0, len);
            x -= s*dx/len;
            y -= s*dy/len;
            double d = x*x+y*y;
            if (d >= best) continue;
            nearest = i;
            best = d;
            along = s;
            dot = (dx*Math.Sin(heading)+dy*Math.Cos(heading))/len;
        }
        if (nearest < 0 || !double.IsFinite(dot) || Math.Abs(dot) < .5) return 0;

        // Walk the actual polyline by arc length. Never join the ends of an open pass.
        bool Sample(double distance, out Vec3 point)
        {
            int i = nearest;
            double s = along + distance;
            for (int j = 0; j <= count; j++)
            {
                var a = path[i];
                var b = path[(i+1)%path.Count];
                double dx = b.Easting-a.Easting, dy = b.Northing-a.Northing;
                double len = Math.Sqrt(dx*dx+dy*dy);
                if (s >= 0 && s <= len && len > 1e-6)
                {
                    point = new(a.Easting+dx*s/len, a.Northing+dy*s/len, 0);
                    return true;
                }
                if (s < 0)
                {
                    if (i == 0 && !closed) break;
                    i = (i+count-1)%count;
                    var prev = path[i];
                    dx = prev.Easting-a.Easting;
                    dy = prev.Northing-a.Northing;
                    s += Math.Sqrt(dx*dx+dy*dy);
                }
                else
                {
                    s -= len;
                    if (++i == count && !closed) break;
                    i %= count;
                }
            }
            point = default;
            return false;
        }

        double span = Math.Clamp(Math.Max(tow*.65, lookAhead*.5), 2, 15);
        double lead = Math.Min(speed*response, lookAhead + tow);
        double station = Math.Sign(dot) * (lead - .65*tow);
        if (!Sample(station-span, out var p) || !Sample(station, out var q)
            || !Sample(station+span, out var r)) return 0;
        double ax=q.Easting-p.Easting, ay=q.Northing-p.Northing;
        double bx=r.Easting-q.Easting, by=r.Northing-q.Northing;
        double denominator = Math.Sqrt((ax*ax+ay*ay)*(bx*bx+by*by)*
            ((ax+bx)*(ax+bx)+(ay+by)*(ay+by)));
        if (denominator < 1e-6 || ax*bx+ay*by <= 0) return 0;
        double k = 2*(ay*bx-ax*by)/denominator; // positive right, in stored pass order
        // Concentric steady-state paths: Rtractor² = Rwork² + tow² - hitch² - behind².
        double delta = tow*tow - hitch*hitch - behind*behind;
        double ratio = 1 + k*k*delta;
        if (!double.IsFinite(ratio) || ratio <= 0) return 0;
        return -k*delta/(1+Math.Sqrt(ratio));
    }
}
