// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models.Base;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>A boundary that crosses itself is kept but reported (#704).</summary>
[TestFixture]
public class BoundaryChecksTests
{
    private static BoundaryPolygon Ring(params (double E, double N)[] p) =>
        new() { Points = p.Select(q => new BoundaryPoint(q.E, q.N, 0)).ToList() };

    private static readonly BoundaryPolygon Square = Ring((0, 0), (100, 0), (100, 100), (0, 100));

    [Test]
    public void SoundSquare_HasNoProblem() =>
        Assert.That(BoundaryChecks.Describe(new Boundary { OuterBoundary = Square }), Is.Null);

    [Test]
    public void BowTie_IsReported()
    {
        var bow = Ring((0, 0), (100, 100), (100, 0), (0, 100));
        Assert.That(BoundaryChecks.Describe(new Boundary { OuterBoundary = bow }), Does.Contain("crosses itself"));
    }

    [Test]
    public void RingTouchingItsOwnVertex_IsNotACrossing()
    {
        var touch = Ring((0, 0), (100, 0), (50, 0), (50, 50)); // the third point lies on the first edge
        Assert.That(BoundaryChecks.Describe(new Boundary { OuterBoundary = touch }), Is.Null);
    }

    [Test]
    public void InnerInsideOuter_IsFine() =>
        Assert.That(BoundaryChecks.Describe(new Boundary
        {
            OuterBoundary = Square,
            InnerBoundaries = { Ring((40, 40), (60, 40), (60, 60), (40, 60)) },
        }), Is.Null);

    [Test]
    public void InnerSticksOut_IsReported() =>
        Assert.That(BoundaryChecks.Describe(new Boundary
        {
            OuterBoundary = Square,
            InnerBoundaries = { Ring((80, 40), (120, 40), (120, 60), (80, 60)) },
        }), Does.Contain("sticks out"));
}
