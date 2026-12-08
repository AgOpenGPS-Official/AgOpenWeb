// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// PGN 251 bytes 10 and 11 carry the left / right values, signed (a firmware that reads them takes
/// them as int8). AgOpenGPS sends 0 there, and so does this app while both are 0, so a module that
/// does not read them gets the frame it always got (<see cref="PgnFramesMatchAgOpenGpsTests"/>).
/// </summary>
[TestFixture]
public class SteerConfigSideBalanceTests
{
    [TestCase(0, 0, (byte)0, (byte)0)]
    [TestCase(33, 0, (byte)33, (byte)0)]
    [TestCase(-29, -18, (byte)0xE3, (byte)0xEE)]
    [TestCase(50, -50, (byte)50, (byte)0xCE)]
    public void Bytes_10_and_11_are_the_two_values_signed(int balance, int extra, byte b10, byte b11)
    {
        var c = new AutoSteerConfig { SideBalance = balance, SideMinExtra = extra };
        var pgn = PgnBuilder.BuildSteerConfigPgn(c);

        Assert.That((pgn[10], pgn[11], pgn[12]), Is.EqualTo((b10, b11, (byte)0)));
        Assert.That(((sbyte)pgn[10], (sbyte)pgn[11]), Is.EqualTo(((sbyte)balance, (sbyte)extra)), "as the firmware reads them");
    }

    [Test]
    public void The_checksum_covers_them()
    {
        var pgn = PgnBuilder.BuildSteerConfigPgn(new AutoSteerConfig { SideBalance = -29, SideMinExtra = 12 });
        int sum = 0;
        for (int i = 2; i < pgn.Length - 1; i++) sum += pgn[i];
        Assert.That(pgn[^1], Is.EqualTo((byte)sum));
    }
}
