// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgOpenWeb.Models;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>Saving a field tells the operator once about a boundary that crosses itself,
/// and keeps the boundary as it is (#704).</summary>
[TestFixture]
public class FieldServiceBoundaryProblemTests
{
    private string _dir = "";

    [SetUp] public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "aow-bndprob-" + Guid.NewGuid().ToString("N"));
    [TearDown] public void TearDown() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static BoundaryPolygon Ring(params (double E, double N)[] p) =>
        new() { Points = p.Select(q => new BoundaryPoint(q.E, q.N, 0)).ToList() };

    private Field Field(BoundaryPolygon outer) => new()
    {
        Name = "f", DirectoryPath = _dir, Boundary = new Boundary { OuterBoundary = outer },
    };

    [Test]
    public void BowTie_IsReportedOnce_AndKept()
    {
        var service = new FieldService();
        var told = new List<string>();
        service.BoundaryProblemFound += told.Add;
        var field = Field(Ring((0, 0), (100, 100), (100, 0), (0, 100)));

        service.SaveField(field);
        service.SaveField(field); // a close-save with the same crossing

        Assert.That(told, Has.Count.EqualTo(1));
        Assert.That(told[0], Does.Contain("crosses itself"));
        Assert.That(service.LoadField(_dir).Boundary!.OuterBoundary!.Points, Has.Count.EqualTo(4));
    }

    [Test]
    public void SoundBoundary_SaysNothing()
    {
        var service = new FieldService();
        var told = new List<string>();
        service.BoundaryProblemFound += told.Add;
        service.SaveField(Field(Ring((0, 0), (100, 0), (100, 100), (0, 100))));
        Assert.That(told, Is.Empty);
    }
}
