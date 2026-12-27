// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.RemoteServer;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A screen that loses control by accident leaves its work on for a grace (ControlLossGrace, #1221), and only that
/// screen may pick it up: the seat is kept for it. Another screen taking the empty seat at once (an observer fills
/// it on the control frame) made it the operator of the work, and the cab screen, back a second later, an observer
/// with no way to get it back.
/// </summary>
public class ControlAuthorityKeptSeatTests
{
    private readonly Guid _cab = Guid.NewGuid(), _phone = Guid.NewGuid();

    private ControlAuthority Working()
    {
        var a = new ControlAuthority();
        a.SetScreen(_cab, "cab");
        a.SetScreen(_phone, "phone");
        Assert.That(a.Acquire(_cab, "Browser"), Is.True);
        Assert.That(a.Acquire(_phone, "Browser"), Is.False, "the phone observes");
        return a;
    }

    [Test]
    public void A_screen_whose_link_closed_gets_its_seat_back_and_no_other_screen_takes_it()
    {
        var a = Working();

        a.Drop(_cab); // the link closed
        bool phoneTook = a.Acquire(_phone, "Browser");
        var back = Guid.NewGuid(); // the cab tab's new link
        bool newLinkTookAtConnect = a.Acquire(back, "Browser"); // the implicit acquire, before the page says its screen
        bool backTook = a.SetScreen(back, "cab");

        Assert.Multiple(() =>
        {
            Assert.That(phoneTook, Is.False, "another screen took the seat kept for the cab");
            Assert.That(newLinkTookAtConnect, Is.False, "a link that has not said its screen");
            Assert.That(backTook, Is.True);
            Assert.That(a.IsHolder(back), Is.True);
            Assert.That(a.KeptFor, Is.Null);
        });
    }

    [Test]
    public async Task A_screen_the_deadman_revoked_gets_its_seat_back_on_the_same_link()
    {
        var a = Working();
        await Task.Delay(1700); // past the deadman's 1.5 s
        Assert.That(a.SweepStale(), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(a.Acquire(_phone, "Browser"), Is.False);
            Assert.That(a.Acquire(_cab, "Browser"), Is.True, "the page claims the seat when it hears the host again");
        });
    }

    [Test]
    public void Freed_the_seat_goes_to_any_screen_and_the_screens_are_told()
    {
        var a = Working();
        ControlStateDto? told = null;
        a.SeatFreed += st => told = st;
        a.Drop(_cab);

        a.FreeKeptSeat();

        Assert.Multiple(() =>
        {
            Assert.That(told, Is.Not.Null);
            Assert.That(told!.Held, Is.False);
            Assert.That(a.Acquire(_phone, "Browser"), Is.True);
        });
    }

    [Test]
    public void Released_on_purpose_the_seat_is_not_kept()
    {
        var a = Working();
        a.Release(_cab);
        Assert.That(a.Acquire(_phone, "Browser"), Is.True);
    }

    [Test]
    public void A_link_that_never_said_its_screen_leaves_the_seat_to_any_screen()
    {
        var a = new ControlAuthority();
        var old = Guid.NewGuid();
        a.SetScreen(_phone, "phone");
        Assert.That(a.Acquire(old, "Browser"), Is.True);

        a.Drop(old);

        Assert.That(a.Acquire(_phone, "Browser"), Is.True);
    }
}
