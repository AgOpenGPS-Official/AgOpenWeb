// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Bug Report Dumps get attached to public GitHub issues. They must carry the GPS /
/// dual-antenna / IMU / AutoSteer settings needed to diagnose heading and steering reports
/// (#157 had none), and must never carry credentials.
/// </summary>
[TestFixture, NonParallelizable]
public class DebugDumpContentTests
{
    private string _dir = null!;

    [SetUp] public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "dumptest_" + Guid.NewGuid().ToString("N"));
    [TearDown] public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    private Dictionary<string, string> MakeDump(AppSettings settings, ConfigurationStore store)
    {
        var svc = Substitute.For<ISettingsService>();
        svc.Settings.Returns(settings);
        var zip = DebugDumpService.CreateDump(svc, RuntimeStateCapture.From(new ApplicationState()), store, outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        return a.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());
    }

    [Test]
    public void Dump_includes_gps_dual_imu_and_autosteer_settings()
    {
        var store = new ConfigurationStore();
        store.Connections.IsDualGps = true;
        store.Connections.DualHeadingOffset = 90;
        store.Connections.AutoDualFix = true;
        store.Connections.DualSwitchSpeed = 1.2;
        store.Ahrs.IsRollInvert = true;
        store.AutoSteer.CountsPerDegree = 142;

        var files = MakeDump(new AppSettings(), store);
        using var cfg = JsonDocument.Parse(files["configuration.json"]);
        var gps = cfg.RootElement.GetProperty("Gps");

        Assert.Multiple(() =>
        {
            Assert.That(gps.GetProperty("IsDualGps").GetBoolean(), Is.True);
            Assert.That(gps.GetProperty("DualHeadingOffset").GetDouble(), Is.EqualTo(90));
            Assert.That(gps.GetProperty("AutoDualFix").GetBoolean(), Is.True);
            Assert.That(gps.GetProperty("DualSwitchSpeed").GetDouble(), Is.EqualTo(1.2));
            Assert.That(cfg.RootElement.GetProperty("Ahrs").GetProperty("IsRollInvert").GetBoolean(), Is.True);
            Assert.That(cfg.RootElement.GetProperty("AutoSteer").GetProperty("CountsPerDegree").GetDouble(), Is.EqualTo(142));
        });
    }

    /// <summary>
    /// #1346 reported tram lines in the wrong place and its dump had not one tram setting in it
    /// (#1350): what the tool's Tram tab sets, the Field Builder's tram systems, and what is on the map.
    /// </summary>
    [Test]
    public void Dump_includes_the_tram_settings_the_tram_systems_and_the_lines_on_the_map()
    {
        var store = new ConfigurationStore();
        store.Tram.TramWidth = 15;
        store.Tram.IsOuterInverted = true;
        store.Tram.StartPass = 1;
        store.Tram.DisplayMode = TramDisplayMode.All;
        store.Guidance.TramPasses = 5;
        store.Guidance.TramLine = 2;
        store.Tram.Systems.Add(new AgOpenWeb.Models.Tram.TramSystem
        {
            Name = "Sprayer", ReferenceTrackName = "AB 90", TramWidth = 15, Offset = 1.5, PassCount = 4,
            Mode = AgOpenWeb.Models.Tram.TramSystemMode.Edge, Direction = AgOpenWeb.Models.Tram.TramDirection.Left
        });
        var line = new List<AgOpenWeb.Models.Base.Vec2> { new(0, 0), new(0, 100) };
        var tram = Substitute.For<ITramLineService>();
        tram.HasTramLines.Returns(true);
        tram.OuterBoundaryTrack.Returns(new List<AgOpenWeb.Models.Base.Vec2>());
        tram.InnerBoundaryTrack.Returns(new List<AgOpenWeb.Models.Base.Vec2>());
        tram.BoundaryExtraLines.Returns(new List<IReadOnlyList<AgOpenWeb.Models.Base.Vec2>>());
        tram.ParallelTramLines.Returns(new List<IReadOnlyList<AgOpenWeb.Models.Base.Vec2>> { line, line, line });

        var svc = Substitute.For<ISettingsService>();
        svc.Settings.Returns(new AppSettings());
        var snap = DebugDumpService.Capture(svc, RuntimeStateCapture.From(new ApplicationState()), store, tramLines: tram);
        var zip = DebugDumpService.WriteDump(snap, outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        var files = a.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());

        using var cfg = JsonDocument.Parse(files["configuration.json"]);
        var t = cfg.RootElement.GetProperty("Tram");
        var sys = t.GetProperty("Systems")[0];
        using var run = JsonDocument.Parse(files["runtime_state.json"]);
        var onMap = run.RootElement.GetProperty("TramLines");

        Assert.Multiple(() =>
        {
            Assert.That(t.GetProperty("TramWidth").GetDouble(), Is.EqualTo(15));
            Assert.That(t.GetProperty("TramPasses").GetInt32(), Is.EqualTo(5));
            Assert.That(t.GetProperty("FirstTramPass").GetInt32(), Is.EqualTo(2));
            Assert.That(t.GetProperty("StartPass").GetInt32(), Is.EqualTo(1));
            Assert.That(t.GetProperty("IsOuterInverted").GetBoolean(), Is.True);
            Assert.That(t.GetProperty("DisplayMode").GetString(), Is.EqualTo("All"));
            Assert.That(t.GetProperty("Systems").GetArrayLength(), Is.EqualTo(1));
            Assert.That(sys.GetProperty("Name").GetString(), Is.EqualTo("Sprayer"));
            Assert.That(sys.GetProperty("ReferenceTrackName").GetString(), Is.EqualTo("AB 90"));
            Assert.That(sys.GetProperty("TramWidth").GetDouble(), Is.EqualTo(15));
            Assert.That(sys.GetProperty("Offset").GetDouble(), Is.EqualTo(1.5));
            Assert.That(sys.GetProperty("Mode").GetString(), Is.EqualTo("Edge"));
            Assert.That(sys.GetProperty("Direction").GetString(), Is.EqualTo("Left"));
            Assert.That(sys.GetProperty("PassCount").GetInt32(), Is.EqualTo(4));
            Assert.That(onMap.GetProperty("HasTramLines").GetBoolean(), Is.True);
            Assert.That(onMap.GetProperty("ParallelLines").GetInt32(), Is.EqualTo(3));
            // The rest of the runtime state is still there.
            Assert.That(run.RootElement.TryGetProperty("Field", out _), Is.True);
        });
    }

    [Test]
    public void Dump_never_contains_credentials()
    {
        var store = new ConfigurationStore();
        store.Connections.NtripUsername = "farmer-bob";
        store.Connections.NtripPassword = "hunter2-secret";
        store.Connections.AgShareApiKey = "agshare-key-123";
        var settings = new AppSettings
        {
            NtripUsername = "farmer-bob",
            NtripPassword = "hunter2-secret",
            AgShareApiKey = "agshare-key-123",
        };

        var files = MakeDump(settings, store);

        foreach (var (name, text) in files)
            foreach (var secret in new[] { "farmer-bob", "hunter2-secret", "agshare-key-123" })
                Assert.That(text, Does.Not.Contain(secret), $"{secret} leaked into {name}");
        Assert.That(files["appsettings.json"], Does.Contain("REDACTED"));
    }

    [Test]
    public void Empty_credentials_stay_empty()
    {
        var json = DebugDumpService.RedactSecrets("{\"NtripPassword\":\"\",\"AgShareApiKey\":\"\",\"NtripCasterPort\":2101}");
        Assert.That(json, Does.Not.Contain("REDACTED"), "an unset credential should still read as unset");
        Assert.That(json, Does.Contain("2101"));
    }
}

/// <summary>
/// #175: coverage display bugs could not be reproduced from a dump because it carried only
/// the field folder's files, not the job's coverage tiles under <c>jobs/</c>, and not the
/// section widths that set the pass spacing and painted width.
/// </summary>
[TestFixture, NonParallelizable]
public class DebugDumpJobContentTests
{
    private string _dir = null!;

    [SetUp] public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "dumptest_" + Guid.NewGuid().ToString("N"));
    [TearDown] public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    private static ISettingsService Settings()
    {
        var svc = Substitute.For<ISettingsService>();
        svc.Settings.Returns(new AppSettings());
        return svc;
    }

    [Test]
    public void Dump_includes_the_active_jobs_coverage_tiles_and_nothing_from_other_jobs()
    {
        var fieldDir = Path.Combine(_dir, "Fields", "monte");
        Directory.CreateDirectory(Path.Combine(fieldDir, "jobs", "2026-09-23", "coverage"));
        Directory.CreateDirectory(Path.Combine(fieldDir, "jobs", "other-job", "coverage"));
        File.WriteAllText(Path.Combine(fieldDir, "field.geojson"), "{}");
        File.WriteAllText(Path.Combine(fieldDir, "jobs", "2026-09-23", "job.json"), "{}");
        File.WriteAllBytes(Path.Combine(fieldDir, "jobs", "2026-09-23", "coverage", "tile_0_0.bin"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(fieldDir, "jobs", "other-job", "coverage", "tile_0_0.bin"), new byte[] { 9 });

        var state = new ApplicationState();
        state.Field.ActiveField = new Field { Name = "monte", DirectoryPath = fieldDir };

        var zip = DebugDumpService.CreateDump(Settings(), RuntimeStateCapture.From(state), new ConfigurationStore(),
            outputDirectory: _dir, activeJobTaskName: "2026-09-23");
        using var a = ZipFile.OpenRead(zip);
        var names = a.Entries.Select(e => e.FullName).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(names, Does.Contain("field/field.geojson"));
            Assert.That(names, Does.Contain("field/jobs/2026-09-23/job.json"));
            Assert.That(names, Does.Contain("field/jobs/2026-09-23/coverage/tile_0_0.bin"));
            Assert.That(names.Where(n => n.Contains("other-job")), Is.Empty, "only the active job");
        });
    }

    // The field's background image is several MB of PNG: deflating it again took most of a
    // dump's time on a slow tablet, for nothing. Text still compresses.
    [Test]
    public void Dump_stores_already_compressed_files_and_deflates_text()
    {
        var fieldDir = Path.Combine(_dir, "Fields", "img");
        Directory.CreateDirectory(fieldDir);
        var noise = new byte[200_000];
        new Random(1).NextBytes(noise);
        File.WriteAllBytes(Path.Combine(fieldDir, "background.png"), noise);
        File.WriteAllText(Path.Combine(fieldDir, "field.geojson"), string.Concat(Enumerable.Repeat("{\"type\":\"Feature\"}\n", 5000)));
        var state = new ApplicationState();
        state.Field.ActiveField = new Field { Name = "img", DirectoryPath = fieldDir };

        var zip = DebugDumpService.CreateDump(Settings(), RuntimeStateCapture.From(state), new ConfigurationStore(), outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        var png = a.GetEntry("field/background.png")!;
        var geo = a.GetEntry("field/field.geojson")!;
        Assert.Multiple(() =>
        {
            Assert.That(png.CompressedLength, Is.EqualTo(png.Length), "PNG stored");
            Assert.That(geo.CompressedLength, Is.LessThan(geo.Length / 10), "text deflated");
        });
    }

    // The report shows the state when the button was pressed: Capture reads it on the host loop,
    // and what changes while WriteDump runs in the background doesn't reach the dump.
    [Test]
    public void Dump_carries_the_state_captured_not_the_state_when_written()
    {
        var store = new ConfigurationStore();
        store.AutoSteer.CountsPerDegree = 100;
        var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()), store);
        store.AutoSteer.CountsPerDegree = 200;

        var zip = DebugDumpService.WriteDump(snap, outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        using var cfg = JsonDocument.Parse(new StreamReader(a.GetEntry("configuration.json")!.Open()).ReadToEnd());
        Assert.That(cfg.RootElement.GetProperty("AutoSteer").GetProperty("CountsPerDegree").GetDouble(), Is.EqualTo(100));
    }

    // #922: the dump said "Unix 36.0.0.0, localhost, 8 processors" of an Android tablet, and
    // nothing of how the modules were connected (a USB Ethernet adapter, taken for Wi-Fi).
    [Test]
    public void Dump_carries_the_device_and_what_is_connected_to_it()
    {
        var head = Substitute.For<IDeviceInfoProvider>();
        head.Describe().Returns("Model: Xiaomi 25040RP0AE\nUSB devices:\n  0bda:8153 Realtek USB 10/100/1000 LAN\n");
        string report = DeviceReport.Build(head, _dir);
        var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()), new ConfigurationStore());

        using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir, deviceInfo: report));
        string text = new StreamReader(a.GetEntry("device_info.txt")!.Open()).ReadToEnd();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Match(@"Memory: this process \d+ MB"));
            Assert.That(text, Does.Match(@"Data folder: \d+ MB free of \d+ MB"));
            Assert.That(text, Does.Contain("Device:\n  Model: Xiaomi 25040RP0AE\n  USB devices:\n    0bda:8153 Realtek USB 10/100/1000 LAN"),
                "the head's lines, under their heading");
            Assert.That(text, Does.Contain("Network interfaces (.NET):"));
            Assert.That(text, Does.Not.Match("(?i)([0-9a-f]{2}[:-]){5}[0-9a-f]{2}"), "no hardware address");
        });
    }

    [Test]
    public void A_head_that_cannot_describe_its_device_leaves_the_rest_of_the_report()
    {
        var head = Substitute.For<IDeviceInfoProvider>();
        head.Describe().Returns(_ => throw new InvalidOperationException("no such service"));

        string text = DeviceReport.Build(head, _dir);

        Assert.That(text, Does.Contain("Device: not read (InvalidOperationException: no such service)"));
        Assert.That(text, Does.Contain("Network interfaces (.NET):"));
    }

    // With no head to ask (the desktop), the make, model and USB devices are read in shared code.
    [Test]
    public void A_desktop_names_its_model_itself()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) Assert.Ignore("not a desktop");
        string text = DeviceReport.Build(null, _dir);
        Assert.That(text, Does.Match(@"Memory: \d+ MB, this process \d+ MB"));
        Assert.That(text, Does.Match(@"Device:\n  Model: \S"));
    }

    // How each browser draws the map ends system_info.txt, so a slow map on a tablet without a
    // GPU driver is seen at once.
    [Test]
    public void System_info_ends_with_the_display_quality_and_the_browsers()
    {
        string SystemInfo(string? browsers)
        {
            var store = new ConfigurationStore();
            store.Display.DisplayResolutionMultiplier = 1.0;
            var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()),
                store, browsersSummary: browsers);
            using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir));
            return new StreamReader(a.GetEntry("system_info.txt")!.Open()).ReadToEnd();
        }

        Assert.Multiple(() =>
        {
            Assert.That(SystemInfo("Browser (in control, reported 5 s ago):\n  GPU renderer: Mali-G52 (Panfrost)\n"),
                Does.Contain("GPU renderer: Mali-G52 (Panfrost)"));
            Assert.That(SystemInfo(null), Does.Contain("Browsers: none reported"));
            Assert.That(SystemInfo(null), Does.Contain("Display quality: Ultra (coverage resolution multiplier 1)"));
        });
    }

    // A report says which U-turn method made its turns: the planner, or the one before it turned on by name.
    [Test]
    public void System_info_says_which_u_turn_method_runs()
    {
        string SystemInfo()
        {
            var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()), new ConfigurationStore());
            using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir));
            return new StreamReader(a.GetEntry("system_info.txt")!.Open()).ReadToEnd();
        }

        var before = FeatureSwitches.Enabled;
        try
        {
            FeatureSwitches.Enabled = SwitchedFeature.None;
            Assert.That(SystemInfo(), Does.Contain("U-turn method: search planner"));
            FeatureSwitches.Enabled = SwitchedFeature.OldUTurn;
            Assert.That(SystemInfo(), Does.Contain("U-turn method: the one before the planner"));
        }
        finally { FeatureSwitches.Enabled = before; }
    }

    [Test]
    public void Dump_without_a_job_has_no_job_entries()
    {
        var fieldDir = Path.Combine(_dir, "Fields", "monte");
        Directory.CreateDirectory(Path.Combine(fieldDir, "jobs", "x", "coverage"));
        File.WriteAllBytes(Path.Combine(fieldDir, "jobs", "x", "coverage", "t.bin"), new byte[] { 1 });
        var state = new ApplicationState();
        state.Field.ActiveField = new Field { Name = "monte", DirectoryPath = fieldDir };

        var zip = DebugDumpService.CreateDump(Settings(), RuntimeStateCapture.From(state), new ConfigurationStore(), outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        Assert.That(a.Entries.Select(e => e.FullName).Where(n => n.StartsWith("field/jobs/")), Is.Empty);
    }

    [Test]
    public void Dump_configuration_carries_section_widths_and_the_actual_tool_width()
    {
        var store = new ConfigurationStore();
        store.Tool.Width = 6;
        store.NumSections = 2;
        store.Tool.SetSectionWidth(0, 600);
        store.Tool.SetSectionWidth(1, 600);

        var zip = DebugDumpService.CreateDump(Settings(), RuntimeStateCapture.From(new ApplicationState()), store, outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        var cfgText = new StreamReader(a.GetEntry("configuration.json")!.Open()).ReadToEnd();
        using var cfg = JsonDocument.Parse(cfgText);
        var widths = cfg.RootElement.GetProperty("SectionWidthsCm").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(widths, Is.EqualTo(new[] { 600.0, 600.0 }));
            Assert.That(cfg.RootElement.GetProperty("ActualToolWidth").GetDouble(), Is.EqualTo(12));
        });
    }

    [Test]
    public void Dump_carries_the_uturn_settings_and_skip_state()
    {
        // #418: the radius alone doesn't say where a turn goes; the skip picks its target pass.
        var store = new ConfigurationStore();
        store.Guidance.UTurnRadius = 8;
        store.Guidance.UTurnExtension = 25;
        store.Guidance.UTurnDistanceFromBoundary = 3;
        store.Guidance.UTurnStyle = 1;
        store.Guidance.UTurnSmoothing = 9;
        var state = new ApplicationState();
        state.FieldTools.UTurnSkipRows = 2;
        state.FieldTools.IsUTurnSkipRowsEnabled = true;

        var zip = DebugDumpService.CreateDump(Settings(), RuntimeStateCapture.From(state), store, outputDirectory: _dir);
        using var a = ZipFile.OpenRead(zip);
        using var cfg = JsonDocument.Parse(new StreamReader(a.GetEntry("configuration.json")!.Open()).ReadToEnd());
        using var rt = JsonDocument.Parse(new StreamReader(a.GetEntry("runtime_state.json")!.Open()).ReadToEnd());
        var g = cfg.RootElement.GetProperty("Guidance");
        var ft = rt.RootElement.GetProperty("FieldTools");
        Assert.Multiple(() =>
        {
            Assert.That(g.GetProperty("UTurnRadius").GetDouble(), Is.EqualTo(8));
            Assert.That(g.GetProperty("UTurnExtension").GetDouble(), Is.EqualTo(25));
            Assert.That(g.GetProperty("UTurnDistanceFromBoundary").GetDouble(), Is.EqualTo(3));
            Assert.That(g.GetProperty("UTurnStyle").GetInt32(), Is.EqualTo(1));
            Assert.That(g.GetProperty("UTurnSmoothing").GetInt32(), Is.EqualTo(9));
            Assert.That(ft.GetProperty("UTurnSkipRows").GetInt32(), Is.EqualTo(2));
            Assert.That(ft.GetProperty("IsUTurnSkipRowsEnabled").GetBoolean(), Is.True);
        });
    }

    // The control loop's delivered rate belongs in system_info.txt: it is the number that
    // explains "my 2 s section delay takes 3 s" — a requested 100 Hz that Windows' 15.6 ms
    // timer actually runs at ~65 Hz. Invariant formatting, as the whole file.
    [Test]
    public void Dump_carries_the_control_loops_delivered_rate()
    {
        var loop = Substitute.For<ISteerMachineLoopService>();
        loop.MeasuredHz.Returns(64.5);
        loop.FrequencyHz.Returns(100);
        loop.WorstTickMs.Returns(17.1);

        var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()),
            new ConfigurationStore(), controlLoop: loop);
        using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir));
        string text = new StreamReader(a.GetEntry("system_info.txt")!.Open()).ReadToEnd();

        Assert.That(text, Does.Contain("Control loop: 64.5 Hz (requested 100 Hz, worst tick gap 17.1 ms)"),
            "the rate the loop delivered, not the one it asked for, with a dot decimal separator");
    }

    // A dump taken before the loop has measured a full second says nothing rather than "0.0 Hz",
    // and must not call a loop that simply has not measured yet "not ticking".
    [Test]
    public void Dump_with_no_rate_measured_yet_omits_the_line()
    {
        var loop = Substitute.For<ISteerMachineLoopService>();
        loop.MeasuredHz.Returns(0);
        loop.IsRunning.Returns(true);
        loop.IsStalled.Returns(false);
        loop.FrequencyHz.Returns(100);

        var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()),
            new ConfigurationStore(), controlLoop: loop);
        using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir));
        string text = new StreamReader(a.GetEntry("system_info.txt")!.Open()).ReadToEnd();

        Assert.That(text, Does.Not.Contain("Control loop:"));
    }

    // A loop that is running but not ticking steers nothing, and the dump must not read as "fine"
    // by leaving the line out: it says so.
    [Test]
    public void Dump_says_so_when_the_control_loop_is_not_ticking()
    {
        var loop = Substitute.For<ISteerMachineLoopService>();
        loop.MeasuredHz.Returns(0);
        loop.IsRunning.Returns(true);
        loop.IsStalled.Returns(true);
        loop.FrequencyHz.Returns(100);

        var snap = DebugDumpService.Capture(Settings(), RuntimeStateCapture.From(new ApplicationState()),
            new ConfigurationStore(), controlLoop: loop);
        using var a = ZipFile.OpenRead(DebugDumpService.WriteDump(snap, outputDirectory: _dir));
        string text = new StreamReader(a.GetEntry("system_info.txt")!.Open()).ReadToEnd();

        Assert.That(text, Does.Contain("Control loop: not ticking (requested 100 Hz)"));
    }
}
