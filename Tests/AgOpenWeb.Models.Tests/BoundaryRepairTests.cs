// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models.Base;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>The proposed fix for a ring that crosses itself (#704).</summary>
[TestFixture]
public class BoundaryRepairTests
{
    private static BoundaryPolygon Ring(params (double E, double N)[] p) =>
        new() { Points = p.Select(q => new BoundaryPoint(q.E, q.N, 0)).ToList() };

    [Test]
    public void SoundRing_HasNothingToRepair() =>
        Assert.That(BoundaryRepair.Repair(Ring((0, 0), (100, 0), (100, 100), (0, 100)).Points), Is.Null);

    [Test]
    public void BowTie_KeepsOneHalf_WithTheCrossingAsAPoint()
    {
        var fixedRing = BoundaryRepair.Repair(Ring((0, 0), (100, 100), (100, 0), (0, 100)).Points)!;
        var poly = new BoundaryPolygon { Points = fixedRing };
        Assert.That(GeometryMath.FindSelfCrossing(fixedRing), Is.Null);
        Assert.That(poly.AreaSquareMeters, Is.EqualTo(2500).Within(1));
        Assert.That(fixedRing.Any(p => System.Math.Abs(p.Easting - 50) < 1e-6 && System.Math.Abs(p.Northing - 50) < 1e-6));
    }

    [Test]
    public void SmallTwistOnABigField_GoesAndTheFieldStays()
    {
        // a twist in the south edge: 40,-10 → 60,10 crosses 60,-10 → 40,10
        var twisted = Ring((0, 0), (40, -10), (60, 10), (60, -10), (40, 10), (100, 0), (100, 100), (0, 100));
        var fixedRing = BoundaryRepair.Repair(twisted.Points)!;
        Assert.That(GeometryMath.FindSelfCrossing(fixedRing), Is.Null);
        Assert.That(new BoundaryPolygon { Points = fixedRing }.AreaSquareMeters, Is.GreaterThan(9000));
    }

    [Test]
    public void TheInputRingIsNotChanged()
    {
        var bow = Ring((0, 0), (100, 100), (100, 0), (0, 100));
        BoundaryRepair.Repair(bow.Points);
        Assert.That(bow.Points, Has.Count.EqualTo(4));
    }
}

[TestFixture]
public class BoundaryRepairProposerTests
{
    private static BoundaryPolygon Ring(params (double E, double N)[] p) =>
        new() { Points = p.Select(q => new BoundaryPoint(q.E, q.N, 0)).ToList() };

    [Test]
    public void ProposalRepairsTheCrossingRing_AndLeavesTheGivenBoundaryAlone()
    {
        var pond = Ring((40, 40), (60, 40), (60, 60), (40, 60));
        var boundary = new Boundary
        {
            OuterBoundary = Ring((0, 0), (100, 100), (100, 0), (0, 100)),
            InnerBoundaries = { pond },
        };
        var p = BoundaryRepairProposer.Propose(boundary)!;
        Assert.That(BoundaryChecks.Describe(p.Draft), Is.Null);
        Assert.That(p.Draft.InnerBoundaries[0], Is.SameAs(pond));
        Assert.That(boundary.OuterBoundary!.Points, Has.Count.EqualTo(4));
        Assert.That(p.NewHectares, Is.LessThan(p.OldHectares + 1));
    }

    [Test]
    public void SoundBoundary_GetsNoProposal() =>
        Assert.That(BoundaryRepairProposer.Propose(new Boundary { OuterBoundary = Ring((0, 0), (100, 0), (100, 100), (0, 100)) }), Is.Null);
}
