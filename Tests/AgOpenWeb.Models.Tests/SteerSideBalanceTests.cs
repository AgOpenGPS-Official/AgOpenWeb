// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>The left / right steering values (a single-rod cylinder, a valve that opens later one
/// way), kept in the vehicle profile's AutoSteer settings and sent in PGN 251 bytes 10 and 11.</summary>
[TestFixture]
public class SteerSideBalanceTests
{
    [Test]
    public void Both_are_0_by_definition_and_in_a_profile_saved_before_them()
    {
        Assert.That((new AutoSteerConfig().SideBalance, new AutoSteerConfig().SideMinExtra), Is.EqualTo((0, 0)));
        var dto = JsonSerializer.Deserialize<AutoSteerConfigDto>("{}");
        var a = new AutoSteerConfig { SideBalance = 20, SideMinExtra = -8 };
        a.ApplyFromDto(dto!);
        Assert.That((a.SideBalance, a.SideMinExtra), Is.EqualTo((0, 0)));
    }

    [TestCase(33, 33)]
    [TestCase(-18, -18)]
    [TestCase(80, 50)]
    [TestCase(-120, -50)]
    public void They_are_kept_within_50_either_side(int set, int expected)
    {
        var a = new AutoSteerConfig { SideBalance = set, SideMinExtra = set };
        Assert.That((a.SideBalance, a.SideMinExtra), Is.EqualTo((expected, expected)));
    }

    [Test]
    public void They_round_trip_through_the_profile_and_go_back_to_0_on_a_reset()
    {
        var a = new AutoSteerConfig { SideBalance = 31, SideMinExtra = -17 };
        var json = JsonSerializer.Serialize(a.ToDto());

        var b = new AutoSteerConfig();
        b.ApplyFromDto(JsonSerializer.Deserialize<AutoSteerConfigDto>(json)!);
        Assert.That((b.SideBalance, b.SideMinExtra), Is.EqualTo((31, -17)));

        b.ResetToDefaults();
        Assert.That((b.SideBalance, b.SideMinExtra), Is.EqualTo((0, 0)));
    }
}
