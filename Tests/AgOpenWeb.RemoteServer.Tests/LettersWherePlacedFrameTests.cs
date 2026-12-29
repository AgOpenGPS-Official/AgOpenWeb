// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The letters A and B on the map are where the operator put them, not where the line was run on to (#1292): the Scene
/// carries the two places of the line in use, and the page draws the letters there, or at the line's two ends without them.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class LettersWherePlacedFrameTests
{
    private static (SceneProjector Projector, TrackModel Line) Field()
    {
        var state = new ApplicationState();
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var projector = new SceneProjector(state, Substitute.For<ISectionControlService>(),
            Substitute.For<IToolPositionService>(), new ConfigurationStore(), Substitute.For<ICoverageMapService>(),
            Substitute.For<IJobService>(), Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(),
            Substitute.For<ISmartWasCalibrationService>(), Substitute.For<IUdpCommunicationService>(),
            Substitute.For<INtripProfileService>(), Substitute.For<IFieldService>(), settings,
            Substitute.For<IVehicleProfileService>(), Substitute.For<IPersistentStateService>());
        state.Field.Tracks.Add(new TrackModel
        {
            Name = "Other", Type = TrackType.ABLine, IsVisible = true,
            Points = new List<Vec3> { new(50, -20, 0), new(50, 120, 0) },
        }.PlacedAt(new Vec3(50, 0, 0), new Vec3(50, 100, 0)));
        var line = new TrackModel
        {
            Name = "In use", Type = TrackType.ABLine, IsVisible = true, IsActive = true,
            Points = new List<Vec3> { new(0, -60, 0), new(0, 180, 0) },
        }.PlacedAt(new Vec3(0, 10, 0), new Vec3(0, 90, 0));
        state.Field.Tracks.Add(line);
        return (projector, line);
    }

    [Test]
    public void The_letters_of_the_line_in_use_are_drawn_where_they_were_put_and_at_its_ends_when_that_is_not_known()
    {
        var (projector, line) = Field();
        byte[] put = WireCodec.EncodeScene(projector.BuildScene(1));
        long before = projector.SceneFingerprint();
        line.Placed = null;
        byte[] notKnown = WireCodec.EncodeScene(projector.BuildScene(2));

        Assert.That(projector.SceneFingerprint(), Is.Not.EqualTo(before), "the Scene is sent again when only they change");
        Assert.That(Letters(put), Is.EqualTo("0,10 0,90"));
        Assert.That(Letters(notKnown), Is.EqualTo("0,-60 0,180"));
    }

    // The frame read by the page's transport.js, and where its activeAbPoints puts the two letters.
    private static string Letters(byte[] frame)
    {
        var draw = File.ReadAllText(Path.Combine(WwwRoot(), "js", "map-draw.js")).Replace("\r\n", "\n");
        int from = draw.IndexOf("function activeAbPoints(", StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThanOrEqualTo(0), "activeAbPoints in map-draw.js");
        var function = draw[from..(draw.IndexOf("\n}\n", from, StringComparison.Ordinal) + 3)];
        return Node("""
            const sockets = [];
            globalThis.window = { addEventListener() {} };
            globalThis.document = { hidden: false, addEventListener() {} };
            globalThis.location = { protocol: 'http:', host: 'host', reload() {} };
            globalThis.setInterval = () => 0;
            globalThis.setTimeout = () => 0;
            class FakeSocket {
              constructor() { this.readyState = 0; sockets.push(this); }
              send() {}
              close() {}
            }
            FakeSocket.CONNECTING = 0; FakeSocket.OPEN = 1;
            globalThis.WebSocket = FakeSocket;

            """ + File.ReadAllText(Path.Combine(WwwRoot(), "transport.js")) + "\n" + $$"""
            let scene = null;
            const drawPts = [], abFlow = null;
            {{function}}
            const b = Buffer.from('{{Convert.ToBase64String(frame)}}', 'base64');
            window.RemoteTransport.create({ onScene: s => { scene = s; process.stdout.write(activeAbPoints().map(p => p.e + ',' + p.n).join(' ')); } }).start();
            sockets[0].readyState = 1; sockets[0].onopen();
            sockets[0].onmessage({ data: b.buffer.slice(b.byteOffset, b.byteOffset + b.length) });
            """);
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-letters-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
