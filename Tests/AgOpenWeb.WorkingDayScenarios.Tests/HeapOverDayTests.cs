// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.WorkingDayScenarios.Tests;

/// <summary>The day's heap readings without a rig (#1077, HEAP-GROWS-OVER-THE-DAY).</summary>
[TestFixture]
[Category("Unit")]
public class HeapOverDayTests
{
    private static readonly DateTime Day = new(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc);
    private static HeapOverDay.Reading R(string code, string field, double hours, double mb) => new(code, field, Day.AddHours(hours), mb);

    /// <summary>The nightly of 2027-01-01: each reading is the size of the field closed last. From the reading
    /// after the phone read again (B-J3) every later one was higher, and "at least 20 MB in 4 h" was reported.
    /// After the same field the heap did not grow: Baetas 92.2 then 92.1 MB; Olival 39.9 then 46.7 MB.</summary>
    [Test]
    public void Readings_after_different_fields_are_not_compared()
    {
        var day = new[]
        {
            R("B-J1", "Olival", 1, 39.9), R("B-J2", "Quinta Torta", 2, 36.2), R("B-J3", "Olival", 4, 46.7),
            R("B-J4", "Tapada da Casa", 6, 67.1), R("B-J5", "Baetas", 8, 92.2), R("B-END", "Baetas", 8.5, 92.1),
        };
        var whole = HeapOverDay.Most(day, Day)!;
        Assert.That(whole.First.Field, Is.EqualTo("Olival"));
        Assert.That(whole.MB, Is.EqualTo(6.8).Within(0.01));
        var afterPhone = HeapOverDay.Most(day, Day.AddHours(4))!;
        Assert.That(afterPhone.First.Code, Is.EqualTo("B-J5"));
        Assert.That(afterPhone.MB, Is.EqualTo(-0.1).Within(0.01));
    }

    /// <summary>A leak is in every later reading after the same field: the lowest of them over the first.</summary>
    [Test]
    public void A_leak_shows_after_the_same_field()
    {
        var day = new[] { R("B-J1", "Olival", 1, 40), R("B-J2", "Baetas", 2, 90), R("B-J3", "Olival", 4, 75), R("B-J4", "Olival", 6, 58) };
        Assert.That(HeapOverDay.Most(day, Day)!.MB, Is.EqualTo(18).Within(0.01));
    }

    [Test]
    public void No_field_closed_twice_is_nothing_to_compare() =>
        Assert.That(HeapOverDay.Most(new[] { R("B-J1", "Olival", 1, 40), R("B-J2", "Baetas", 2, 90) }, Day), Is.Null);
}
