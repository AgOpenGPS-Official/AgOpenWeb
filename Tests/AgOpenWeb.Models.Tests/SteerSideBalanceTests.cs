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

    // The Gain tab's Minimum To Move Right and Left: MinPwm is the lower (PGN 252), the difference
    // the extra (PGN 251 byte 11), + the right side.
    [TestCase(true, 39, 36, 3, 39, 36)]     // right needs 3 more
    [TestCase(false, 39, 36, -3, 36, 39)]   // left needs 3 more (a Puma: 36 right, 39 left)
    [TestCase(true, 30, 30, -6, 30, 36)]    // right lowered under the left: it is the lower now
    [TestCase(true, 120, 36, 50, 86, 36)]   // held within 50 of the other side
    [TestCase(false, 0, 1, 35, 36, 1)]      // within Min PWM's range, 1 to 200
    public void Each_side_s_minimum_sets_the_lower_one_and_the_difference(
        bool right, int value, int minPwm, int extra, int shownRight, int shownLeft)
    {
        var a = new AutoSteerConfig { MinPwm = 36 };
        a.SetSideMinPwm(right, value);
        Assert.That((a.MinPwm, a.SideMinExtra, a.MinPwmRight, a.MinPwmLeft), Is.EqualTo((minPwm, extra, shownRight, shownLeft)));
    }

    [Test]
    public void Setting_one_side_keeps_the_other()
    {
        var a = new AutoSteerConfig { MinPwm = 36 };
        a.SetSideMinPwm(right: false, 39);
        a.SetSideMinPwm(right: true, 41);
        Assert.That((a.MinPwmRight, a.MinPwmLeft, a.MinPwm, a.SideMinExtra), Is.EqualTo((41, 39, 39, 2)));
        a.SetSideMinPwm(right: true, 39);
        Assert.That((a.MinPwmRight, a.MinPwmLeft, a.MinPwm, a.SideMinExtra), Is.EqualTo((39, 39, 39, 0)), "both alike: the frame AgOpenGPS sends");
    }

    // The side that needs more goes up to 250 (the lower at most 200, Min PWM's own range, and 50 more):
    // a profile can hold one (Min PWM at 200 and the extra at 50), and changing either side kept it at
    // 200 and took the difference away.
    [TestCase(36, 1, 86)]
    [TestCase(1, 1, 51)]
    [TestCase(200, 150, 250)]
    [TestCase(230, 180, 200)]   // the other side is the higher: this one is the lower, at most 200
    [TestCase(250, 200, 200)]
    public void A_side_s_range_beside_the_other(int other, int min, int max) =>
        Assert.That(AutoSteerConfig.SideMinPwmRange(other), Is.EqualTo((min, max)));

    [Test]
    public void A_side_above_200_is_kept_when_either_side_is_changed()
    {
        var a = new AutoSteerConfig { MinPwm = 190, SideMinExtra = 40 };
        Assert.That((a.MinPwmRight, a.MinPwmLeft), Is.EqualTo((230, 190)));

        a.SetSideMinPwm(right: false, 185);
        Assert.That((a.MinPwmRight, a.MinPwmLeft, a.MinPwm, a.SideMinExtra), Is.EqualTo((230, 185, 185, 45)), "the left changed, the right kept");

        a.SetSideMinPwm(right: true, 235);
        Assert.That((a.MinPwmRight, a.MinPwmLeft, a.MinPwm, a.SideMinExtra), Is.EqualTo((235, 185, 185, 50)), "the right itself set above 200");

        a.SetSideMinPwm(right: false, 220);
        Assert.That((a.MinPwmRight, a.MinPwmLeft, a.MinPwm), Is.EqualTo((235, 200, 200)), "the lower never above 200");
    }
}
