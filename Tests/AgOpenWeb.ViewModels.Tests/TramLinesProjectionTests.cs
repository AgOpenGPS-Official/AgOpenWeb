// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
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
}
