// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Tram;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Scene's tram lines are projected once per change of the lines, not on every broadcast: the
/// fingerprint asks for them ten times a second to count them, and copying every line each time
/// held up a CM4's 100 Hz control tick on a large field (78 Hz with the field open).
/// </summary>
[TestFixture]
public class TramLinesProjectionTests
{
    private ConfigurationStore _config = null!;
    private TramLineService _tram = null!;
    private TramLinesProjection _projection = null!;

    [SetUp]
    public void SetUp()
    {
        _config = new ConfigurationStore();
        _tram = new TramLineService(new TramLineOffsetService(), NullLogger<TramLineService>.Instance, _config);
        _projection = new TramLinesProjection(_tram, _config.Tram);
        _config.Tram.DisplayMode = TramDisplayMode.All;
    }

    private static List<Vec2> Line(double e) => new() { new Vec2(e, 0), new Vec2(e, 100), new Vec2(e, 200) };

    [Test]
    public void Nothing_changed_gives_the_lines_already_projected()
    {
        _tram.AddTramLine(Line(0));
        _tram.AddTramLine(Line(24));

        var first = _projection.Lines();
        var second = _projection.Lines();

        Assert.That(second, Is.SameAs(first), "no copy of the lines when they have not changed");
        Assert.That(first.Select(l => l[0].E), Is.EqualTo(new[] { 0.0, 24.0 }));
    }

    [Test]
    public void New_lines_are_projected_again()
    {
        _tram.AddTramLine(Line(0));
        var before = _projection.Lines();

        _tram.AddTramLine(Line(24));
        var after = _projection.Lines();

        Assert.That(after, Is.Not.SameAs(before));
        Assert.That(after.Select(l => l[0].E), Is.EqualTo(new[] { 0.0, 24.0 }));

        _tram.Clear();
        Assert.That(_projection.Lines(), Is.Empty, "cleared lines are gone from the Scene");
    }

    [Test]
    public void The_display_mode_still_picks_the_lines()
    {
        _tram.AddTramLine(Line(0));
        Assert.That(_projection.Lines(), Has.Count.EqualTo(1));

        _config.Tram.DisplayMode = TramDisplayMode.OuterOnly;
        Assert.That(_projection.Lines(), Is.Empty, "Outer only leaves out the parallel lines");

        _config.Tram.DisplayMode = TramDisplayMode.LinesOnly;
        Assert.That(_projection.Lines(), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_straight_line_is_sent_as_its_two_ends()
    {
        // As the service gives it: a point every 2 m, here across the field at an angle.
        _tram.AddTramLine(Enumerable.Range(0, 200).Select(i => new Vec2(-150 + i * 1.2, 40 + i * 1.6)).ToList());

        var line = _projection.Lines().Single();

        Assert.That(line.Select(p => (p.E, p.N)), Is.EqualTo(new[] { (-150.0, 40.0), (-150 + 199 * 1.2, 40 + 199 * 1.6) }));
    }

    [Test]
    public void A_bent_line_keeps_its_shape_to_2_mm()
    {
        // Straight, a quarter turn of 12 m radius and straight again, a point every half metre.
        var line = new List<Vec2>();
        for (double n = 0; n < 100; n += 0.5) line.Add(new Vec2(0, n));
        for (double a = 0; a < Math.PI / 2; a += 0.5 / 12) line.Add(new Vec2(12 - 12 * Math.Cos(a), 100 + 12 * Math.Sin(a)));
        for (double e = 12; e <= 80; e += 0.5) line.Add(new Vec2(e, 112));

        var sent = TramLinesProjection.Drawn(line);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.LessThan(50), $"of {line.Count} points: those of the bend");
            Assert.That((sent[0].E, sent[0].N), Is.EqualTo((0.0, 0.0)));
            Assert.That((sent[^1].E, sent[^1].N), Is.EqualTo((80.0, 112.0)));
            Assert.That(line.Max(p => DistanceTo(sent, p)), Is.LessThanOrEqualTo(TramLinesProjection.ToleranceM + 1e-9));
        });
    }

    [Test]
    public void A_ring_that_ends_where_it_starts_keeps_its_corners()
    {
        var ring = new List<Vec2>();
        for (double e = 0; e < 60; e += 1) ring.Add(new Vec2(e, 0));
        for (double n = 0; n < 40; n += 1) ring.Add(new Vec2(60, n));
        for (double e = 60; e > 0; e -= 1) ring.Add(new Vec2(e, 40));
        for (double n = 40; n >= 0; n -= 1) ring.Add(new Vec2(0, n));

        Assert.That(TramLinesProjection.Drawn(ring).Select(p => (p.E, p.N)),
            Is.EqualTo(new[] { (0.0, 0.0), (60.0, 0.0), (60.0, 40.0), (0.0, 40.0), (0.0, 0.0) }));
    }

    private static double DistanceTo(IReadOnlyList<Vec2Dto> line, Vec2 p)
    {
        double nearest = double.MaxValue;
        for (int i = 1; i < line.Count; i++)
        {
            double de = line[i].E - line[i - 1].E, dn = line[i].N - line[i - 1].N;
            double along = Math.Clamp(((p.Easting - line[i - 1].E) * de + (p.Northing - line[i - 1].N) * dn) / (de * de + dn * dn), 0, 1);
            nearest = Math.Min(nearest, Math.Sqrt(Math.Pow(line[i - 1].E + along * de - p.Easting, 2) + Math.Pow(line[i - 1].N + along * dn - p.Northing, 2)));
        }
        return nearest;
    }
}
