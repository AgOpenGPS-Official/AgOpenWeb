// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Threading;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Opening a field reads its contour strips off the host loop (#1159): a 5.9 MB contours.geojson held
/// the loop for over a second on a CM4, and everything posted to it waited (the page's commands, the
/// simulator's fixes). The file here is a named pipe, so its read lasts until the test writes it: the
/// host loop must run other work meanwhile, and the strips still reach the GPS cycle, from the loop.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore.Instance
public class ContoursReadOffHostLoopTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("named pipes in the file system (mkfifo) are Unix only");
        _root = Path.Combine(Path.GetTempPath(), "aow-contours-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        if (_root != null && Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Test]
    public async Task The_host_loop_runs_while_the_contours_are_read()
    {
        // A field with one contour strip; its file made as the app makes it, then turned into a pipe.
        string dir = Path.Combine(_root, "Contour field");
        Directory.CreateDirectory(dir);
        GeoJsonFieldService.Save(new Field
        {
            Name = "Contour field", DirectoryPath = dir, Origin = new Position { Latitude = 47.41, Longitude = 8.55 },
            Boundary = new Boundary { OuterBoundary = Square(-100, -100, 200) },
        }, new[] { Track.FromABLine("AB", new Vec3(0, -100, 0), new Vec3(0, 100, 0)) });
        GeoJsonFieldService.AppendContours(dir, new List<List<Vec3>> { new() { new(0, 0, 0), new(0, 10, 0), new(0, 20, 0) } });
        string contours = Path.Combine(dir, GeoJsonFieldService.ContoursFileName);
        string text = File.ReadAllText(contours);
        File.Delete(contours);
        var mkfifo = new ProcessStartInfo("mkfifo") { ArgumentList = { contours } };
        using (var made = Process.Start(mkfifo)!) made.WaitForExit();

        using var loop = new HostLoopDispatcher();
        var b = new MainViewModelBuilder { FieldService = new FieldService(), Dispatcher = loop };
        b.SettingsService.Settings.Returns(new AppSettings { FieldsDirectory = _root });
        var loaded = new List<(int Strips, bool OnLoop)>();
        b.GpsPipelineService.When(p => p.LoadContours(Arg.Any<IEnumerable<List<Vec3>>>()))
            .Do(c => loaded.Add((c.Arg<IEnumerable<List<Vec3>>>().Count(), loop.CheckAccess())));
        MainViewModel vm = null!;
        await loop.InvokeAsync(() => vm = b.Build());

        var opened = new TaskCompletionSource();
        loop.Post(async () =>
        {
            try { await vm.OpenFieldAsync(dir, "Contour field"); opened.SetResult(); }
            catch (Exception ex) { opened.SetException(ex); }
        });

        // Opening the pipe to write waits for its reader: the contour read has started.
        var open = Task.Run(() => new FileStream(contours, FileMode.Open, FileAccess.Write));
        Assert.That(await Task.WhenAny(open, Task.Delay(10_000)), Is.SameAs(open), "the field's contours were never read");
        bool loopRan;
        await using (var writer = await open)
        {
            loopRan = loop.InvokeAsync(() => { }).Wait(TimeSpan.FromSeconds(2));
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            await writer.WriteAsync(bytes); // the read ends here, whatever the result above
        }
        Assert.That(await Task.WhenAny(opened.Task, Task.Delay(10_000)), Is.SameAs(opened.Task), "the field never finished opening");
        await opened.Task;

        Assert.Multiple(() =>
        {
            Assert.That(loopRan, Is.True, "the host loop waited for the contour file to be read");
            Assert.That(loaded.Where(l => l.Strips > 0).ToList(), Is.EqualTo(new[] { (1, true) }),
                "the field's one strip handed to the GPS cycle once, from the host loop");
        });
    }

    private static BoundaryPolygon Square(double e0, double n0, double side)
    {
        var p = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (e0, n0), (e0 + side, n0), (e0 + side, n0 + side), (e0, n0 + side) })
            p.Points.Add(new BoundaryPoint(e, n, 0));
        p.UpdateBounds();
        return p;
    }
}
