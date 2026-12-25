// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>How the frames write text: the same bytes as an array of each string gives, and nothing left behind for
/// each one, nor for the frame itself, written in a buffer that is kept. The App Info frame carries the last 200 log lines
/// and is sent again at every line logged; the Scene is sent again at each U-turn laid out.</summary>
[TestFixture]
public class WireStringTests
{
    private static AppInfoDto AppInfo(params string[] messages) =>
        new("26.12", "abc1234", "pt", new[] { new AppLangDto("pt", "português (pt)") }, Array.Empty<AppDirDto>(),
            Array.Empty<AppHotkeyDto>(), messages.Select(m => new AppLogDto("12:34:56", 2, m)).ToArray(), "", "");

    [Test]
    public void Text_is_its_length_in_bytes_and_its_UTF8_bytes_whatever_its_length()
    {
        // Short, empty, accents and a character outside the BMP, and either side of the length kept on the stack
        // (170 characters) up to one longer than any log line.
        var messages = new[] { "", "Passagem 3R à direita, 12 °, 🚜", new string('é', 169), new string('é', 170),
            new string('a', 171), new string('€', 5000) };

        byte[] frame = WireCodec.EncodeAppInfo(AppInfo(messages));

        using var r = new BinaryReader(new MemoryStream(frame));
        string Read()
        {
            int length = r.ReadInt32();
            return new UTF8Encoding(false, true).GetString(r.ReadBytes(length));
        }
        Assert.That(r.ReadByte(), Is.EqualTo(WireCodec.AppInfo));
        Assert.That(new[] { Read(), Read(), Read() }, Is.EqualTo(new[] { "26.12", "abc1234", "pt" }));
        Assert.That(r.ReadInt32(), Is.EqualTo(1));
        Assert.That(new[] { Read(), Read() }, Is.EqualTo(new[] { "pt", "português (pt)" }));
        Assert.That(new[] { r.ReadInt32(), r.ReadInt32() }, Is.EqualTo(new[] { 0, 0 }), "directories, hotkeys");
        Assert.That(r.ReadInt32(), Is.EqualTo(messages.Length));
        foreach (string message in messages)
        {
            Assert.That(Read(), Is.EqualTo("12:34:56"));
            Assert.That(r.ReadInt32(), Is.EqualTo(2));
            Assert.That(Read(), Is.EqualTo(message));
        }
        Assert.That(new[] { Read(), Read() }, Is.EqualTo(new[] { "", "" }));
        Assert.That(r.BaseStream.Position, Is.EqualTo(frame.Length), "nothing after the last text");
    }

    [Test]
    public void Two_hundred_log_lines_cost_the_frame_and_nothing_more()
    {
        var info = AppInfo(Enumerable.Range(0, 200).Select(i => "[YouTurn] Planner: a line of the log, number " + i).ToArray());

        // The frame itself. An array for each of the 400 texts is some 22 KB more, and a buffer for the frame at least
        // as much as the frame.
        AssertCostsTheFrame(() => WireCodec.EncodeAppInfo(info));
    }

    [Test]
    public void A_scene_costs_the_frame_and_nothing_more()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var projector = new SceneProjector(new ApplicationState(), Substitute.For<ISectionControlService>(),
            Substitute.For<IToolPositionService>(), new ConfigurationStore(), Substitute.For<ICoverageMapService>(),
            Substitute.For<IJobService>(), Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(),
            Substitute.For<ISmartWasCalibrationService>(), Substitute.For<IUdpCommunicationService>(),
            Substitute.For<INtripProfileService>(), Substitute.For<IFieldService>(), settings,
            Substitute.For<IVehicleProfileService>(), Substitute.For<IPersistentStateService>());
        var scene = projector.BuildScene(1) with
        {
            TramLines = Enumerable.Range(0, 40).Select(l => (IReadOnlyList<Vec2Dto>)Enumerable.Range(0, 200).Select(i => new Vec2Dto(l * 24, i * 2)).ToList()).ToList(),
        };

        AssertCostsTheFrame(() => WireCodec.EncodeScene(scene));
    }

    [Test]
    public void A_frame_holds_nothing_of_a_longer_one_written_before_it()
    {
        byte[] shortAlone = WireCodec.EncodeAppInfo(AppInfo("one line"));
        WireCodec.EncodeAppInfo(AppInfo(Enumerable.Range(0, 300).Select(i => "a longer frame, line " + i).ToArray()));

        Assert.That(WireCodec.EncodeAppInfo(AppInfo("one line")), Is.EqualTo(shortAlone));
    }

    [Test]
    public void Frames_written_on_several_threads_at_once_are_each_their_own()
    {
        var infos = Enumerable.Range(0, 8).Select(t => AppInfo(Enumerable.Range(0, 50 + 20 * t).Select(i => $"thread {t}, line {i}").ToArray())).ToArray();
        var alone = infos.Select(WireCodec.EncodeAppInfo).ToArray();

        var wrong = new ConcurrentBag<int>();
        Parallel.For(0, 800, i =>
        {
            if (!WireCodec.EncodeAppInfo(infos[i % 8]).AsSpan().SequenceEqual(alone[i % 8])) wrong.Add(i);
        });

        Assert.That(wrong, Is.Empty);
    }

    // Other tests run beside this one and may hold the kept buffer for a moment, so the least of a few looks counts.
    private static void AssertCostsTheFrame(Func<byte[]> encode)
    {
        int frame = encode().Length;
        long least = long.MaxValue;
        for (int i = 0; i < 20; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            encode();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.That(least, Is.LessThan(frame + 4 * 1024), $"a frame of {frame} bytes");
    }
}
