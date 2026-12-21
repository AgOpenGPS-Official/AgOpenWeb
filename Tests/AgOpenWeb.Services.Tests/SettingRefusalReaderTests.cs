// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Profile;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Every file that fills the store goes through the store's rules (#1098): a profile, the AutoSteer
/// file, <c>appsettings.json</c>, the AgOpenGPS import. A value no setting takes (a file edited by
/// hand, a build with other limits, <c>1e400</c> read as an infinity) is refused, the setting keeps
/// the value it had, and the operator is told once which setting, which value and which file.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton + per-test temp dirs.
public class SettingRefusalReaderTests
{
    private string _root = null!;
    private string _vehicles = null!;
    private string _tools = null!;
    private ConfigurationStore _store = null!;
    private List<(string Source, List<SettingRefusal> Refused)> _told = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-refusal-" + Guid.NewGuid().ToString("N"));
        _vehicles = Path.Combine(_root, "Vehicles");
        _tools = Path.Combine(_root, "Tools");
        Directory.CreateDirectory(_vehicles);
        Directory.CreateDirectory(_tools);
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        _told = new();
        _store.FileSettingsRefused += (source, refused) => _told.Add((source, refused.ToList()));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    // A profile file with one value set as JSON allows it (the readers take "NaN" and "Infinity").
    private static void Patch(string path, string section, string key, JsonNode value)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        root[section]![key] = value;
        File.WriteAllText(path, root.ToJsonString());
    }

    private static string OnlyJson(string dir) => Directory.GetFiles(dir, "*.json").Single();

    // #1095: a NaN tool offset made every GPS cycle on a curve throw, so guidance stopped.
    [Test]
    public void A_tool_profile_with_a_NaN_offset_opens_the_operator_is_told_and_guidance_runs()
    {
        var good = new ConfigurationStore();
        good.Tool.Offset = 0.4;
        ToolProfileJsonService.Save(_tools, "Sprayer", good);
        Patch(OnlyJson(_tools), "tool", "offset", "NaN");

        Assert.That(ToolProfileJsonService.Load(_tools, "Sprayer", _store), Is.True, "the profile opens");

        Assert.That(_store.Tool.Offset, Is.EqualTo(0), "the value before is kept");
        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(_told[0].Source, Is.EqualTo("Tool profile 'Sprayer'"));
        Assert.That(_told[0].Refused.Single().Reason, Is.EqualTo("Tool offset must be a number (not NaN)"));

        // The offset pass of a curve with a sharp inside bend, where the NaN threw.
        var curve = new List<Vec3>();
        for (int i = 0; i <= 40; i++)
        {
            double a = i * Math.PI / 40;
            curve.Add(new Vec3(20 * Math.Cos(a), 20 * Math.Sin(a), Math.PI / 2 + a));
        }
        var pass = CurveProcessing.CreateOffsetCurve(curve, 6 + _store.Tool.Offset);
        Assert.That(pass, Is.Not.Empty);
        Assert.That(pass.All(p => double.IsFinite(p.Easting) && double.IsFinite(p.Northing)), Is.True);
    }

    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("-Infinity")]
    public void A_vehicle_profile_with_a_wheelbase_that_is_no_number_keeps_the_one_before(string bad)
    {
        var good = new ConfigurationStore();
        good.Vehicle.Wheelbase = 3.1;
        VehicleProfileJsonService.Save(_vehicles, "Tractor", good);
        Patch(OnlyJson(_vehicles), "vehicle", "wheelbase", bad);
        _store.Vehicle.Wheelbase = 2.7;

        Assert.That(VehicleProfileJsonService.Load(_vehicles, "Tractor", _store), Is.True);

        Assert.That(_store.Vehicle.Wheelbase, Is.EqualTo(2.7));
        Assert.That(_told.Single().Source, Is.EqualTo("Vehicle profile 'Tractor'"));
        Assert.That(_told.Single().Refused.Single().Setting, Is.EqualTo("Vehicle.Wheelbase"));
    }

    [Test]
    public void A_vehicle_profile_with_values_past_their_range_reports_each_once()
    {
        var good = new ConfigurationStore();
        VehicleProfileJsonService.Save(_vehicles, "Tractor", good);
        string path = OnlyJson(_vehicles);
        Patch(path, "vehicle", "wheelbase", -2.88);       // steers away from the line
        Patch(path, "vehicle", "antennaHeight", 300);     // centimetres in a metre box
        Patch(path, "guidance", "goalPointLookAheadHold", 0);

        VehicleProfileJsonService.Load(_vehicles, "Tractor", _store);

        Assert.That(_told, Has.Count.EqualTo(1), "one notice for the file");
        Assert.That(_told[0].Refused.Select(r => r.Setting),
            Is.EquivalentTo(new[] { "Vehicle.Wheelbase", "Vehicle.AntennaHeight", "Guidance.GoalPointLookAheadHold" }));
        Assert.That(_store.Vehicle.Wheelbase, Is.EqualTo(2.5));
        Assert.That(_store.Vehicle.AntennaHeight, Is.EqualTo(3.0));
    }

    [Test]
    public void Loading_a_tool_always_disarms_passive_even_if_the_file_requests_engagement()
    {
        var saved = new ConfigurationStore();
        saved.Tool.ContinuousDraftEnabled = true;
        saved.Tool.PassiveAggressiveness = 110;
        ToolProfileJsonService.Save(_tools, "Drill", saved);
        Patch(OnlyJson(_tools), "tool", "continuousDraftEnabled", true);
        _store.Tool.ContinuousDraftEnabled = true;

        Assert.That(ToolProfileJsonService.Load(_tools, "Drill", _store), Is.True);
        Assert.That(_store.Tool.ContinuousDraftEnabled, Is.False);
        Assert.That(_store.Tool.PassiveAggressiveness, Is.EqualTo(110));
    }

    [Test]
    public void Bad_passive_settings_are_reported_together_and_keep_their_previous_values()
    {
        ToolProfileJsonService.Save(_tools, "Drill", new ConfigurationStore());
        var path = OnlyJson(_tools);
        Patch(path, "tool", "passiveAggressiveness", 151);
        Patch(path, "tool", "implementGpsAntennaHeight", "NaN");
        Patch(path, "tool", "draftMaximumOffsetMeters", 0);
        _store.Tool.PassiveAggressiveness = 115;
        _store.Tool.ImplementGpsAntennaHeight = 2;
        _store.Tool.DraftMaximumOffsetMeters = .6;

        Assert.That(ToolProfileJsonService.Load(_tools, "Drill", _store), Is.True);
        Assert.That(_store.Tool.PassiveAggressiveness, Is.EqualTo(115));
        Assert.That(_store.Tool.ImplementGpsAntennaHeight, Is.EqualTo(2));
        Assert.That(_store.Tool.DraftMaximumOffsetMeters, Is.EqualTo(.6));
        Assert.That(_told.Single().Refused.Select(r => r.Setting), Is.EquivalentTo(new[] {
            "Tool.PassiveAggressiveness", "Tool.ImplementGpsAntennaHeight", "Tool.DraftMaximumOffsetMeters" }));
    }

    [Test]
    public void A_tool_profile_U_turn_value_out_of_range_is_refused_not_held_in_silence()
    {
        // VehicleToolLimits.Hold clamped these without a word; now the operator is told.
        var good = new ConfigurationStore();
        ToolProfileJsonService.Save(_tools, "Drill", good);
        Patch(OnlyJson(_tools), "youTurn", "turnRadius", 0.5);
        _store.Guidance.UTurnRadius = 9;

        ToolProfileJsonService.Load(_tools, "Drill", _store);

        Assert.That(_store.Guidance.UTurnRadius, Is.EqualTo(9));
        Assert.That(_told.Single().Refused.Single().Reason, Is.EqualTo("U-turn radius must be 2 to 100 m (not 0.5 m)"));
    }

    [Test]
    public void A_first_format_profile_with_a_bad_value_is_reported()
    {
        var good = new ConfigurationStore();
        good.Vehicle.Name = "Old";
        ProfileJsonServiceV1.Save(_vehicles, "Old", good);
        Patch(OnlyJson(_vehicles), "vehicle", "wheelbase", "Infinity");

        Assert.That(ProfileJsonServiceV1.Load(_vehicles, "Old", _store), Is.True);

        Assert.That(_store.Vehicle.Wheelbase, Is.EqualTo(2.5));
        Assert.That(_told.Single().Source, Is.EqualTo("Profile 'Old'"));
    }

    [Test]
    public void The_app_settings_with_bad_values_are_refused_and_reported()
    {
        var settings = new AppSettings { GpsUpdateRate = 0, NtripCasterPort = 999999, ExtraGuidelinesCount = 99, UiScale = 120 };
        var settingsService = Substitute.For<ISettingsService>();
        settingsService.Settings.Returns(settings);
        var service = new ConfigurationService(Substitute.For<IVehicleProfileService>(), Substitute.For<IToolProfileService>(),
            settingsService, _store);

        service.LoadAppSettings();

        Assert.That(_store.Connections.GpsUpdateRate, Is.EqualTo(10));
        Assert.That(_store.Connections.NtripCasterPort, Is.EqualTo(2101));
        Assert.That(_store.Display.ExtraGuidelinesCount, Is.EqualTo(10));
        Assert.That(_store.Display.UiScale, Is.EqualTo(100));
        Assert.That(_told.Single().Source, Is.EqualTo("The app's settings (appsettings.json)"));
        Assert.That(_told.Single().Refused, Has.Count.EqualTo(4));
    }

    [Test]
    public void The_AutoSteer_file_with_bad_values_is_refused_and_reported()
    {
        var vehicles = new Vehicles(_vehicles);
        var tools = new Tools(_tools);
        var settingsService = Substitute.For<ISettingsService>();
        settingsService.Settings.Returns(new AppSettings());
        var service = new ConfigurationService(vehicles, tools, settingsService, _store);
        service.SaveProfiles("Tractor", "Tractor");
        string autoSteer = Path.Combine(_vehicles, "Tractor.AutoSteer.json");
        var json = JsonNode.Parse(File.ReadAllText(autoSteer))!;
        json["MaxPwm"] = 9999;
        json["CountsPerDegree"] = 0;
        File.WriteAllText(autoSteer, json.ToJsonString());

        Assert.That(service.LoadProfiles("Tractor", "Tractor"), Is.True);

        Assert.That(_store.AutoSteer.MaxPwm, Is.EqualTo(180));
        Assert.That(_store.AutoSteer.CountsPerDegree, Is.EqualTo(110));
        var notice = _told.Single(t => t.Source == "AutoSteer settings of 'Tractor'");
        Assert.That(notice.Refused.Select(r => r.Setting), Is.EquivalentTo(new[] { "AutoSteer.MaxPwm", "AutoSteer.CountsPerDegree" }));
    }

    [Test]
    public void An_AgOpenGPS_import_with_a_bad_value_saves_the_default_and_reports_it()
    {
        // AgOpenGPS writes text: 1e400 reads as an infinity.
        string file = Path.Combine(_root, "VehicleProfiles", "Case.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.AppendLine("<configuration><userSettings><AgOpenGPS.Properties.Settings>");
        sb.AppendLine("<setting name=\"setVehicle_wheelbase\" serializeAs=\"String\"><value>1e400</value></setting>");
        sb.AppendLine("<setting name=\"setVehicle_antennaHeight\" serializeAs=\"String\"><value>2.9</value></setting>");
        sb.AppendLine("</AgOpenGPS.Properties.Settings></userSettings></configuration>");
        File.WriteAllText(file, sb.ToString());

        var result = AgOpenGpsProfileImport.Run(_root, _vehicles, new Tools(_tools), (_, _) => { }, _store);

        Assert.That(result.Vehicles, Is.EqualTo(new[] { "Case" }), "the rest of the tractor is imported");
        var imported = new ConfigurationStore();
        VehicleProfileJsonService.Load(_vehicles, "Case", imported);
        Assert.That(imported.Vehicle.Wheelbase, Is.EqualTo(2.5), "the default, not an infinity");
        Assert.That(imported.Vehicle.AntennaHeight, Is.EqualTo(2.9));
        Assert.That(_told.Single().Source, Is.EqualTo("AgOpenGPS file 'Case.xml'"));
        Assert.That(_told.Single().Refused.Single().Reason, Is.EqualTo("Wheelbase must be a number (not Infinity)"));
    }

    [Test]
    public void The_reporter_logs_every_refusal_and_holds_a_notice_until_someone_listens()
    {
        var reporter = new SettingRefusalReporter(_store, NullLogger<SettingRefusalReporter>.Instance);
        using (SettingSource.File(_store, "Tool profile 'Sprayer'"))
        {
            _store.Tool.Offset = double.NaN;
            _store.Tool.Overlap = 99;
        }

        var told = new List<string>();
        reporter.Tell(told.Add);
        using (SettingSource.File(_store, "Vehicle profile 'Tractor'"))
            _store.Vehicle.Wheelbase = 0;

        Assert.That(told, Is.EqualTo(new[]
        {
            "Tool profile 'Sprayer': Tool offset must be a number (not NaN); Overlap / gap must be -10 to 10 m (not 99 m). These settings keep the values they had.",
            "Vehicle profile 'Tractor': Wheelbase must be 0.5 to 20 m (not 0 m). This setting keeps the value it had.",
        }));
    }

    [Test]
    public void A_notice_names_three_and_counts_the_rest()
    {
        var refused = Enumerable.Range(1, 5).Select(i => new SettingRefusal("X", "X", "0", "Reason " + i, "f")).ToList();
        Assert.That(SettingRefusalReporter.Notice("f", refused),
            Is.EqualTo("f: Reason 1; Reason 2; Reason 3; and 2 more (see the log). These settings keep the values they had."));
    }

    private sealed class Vehicles : VehicleProfileService
    {
        public Vehicles(string dir) : base(NullLogger<VehicleProfileService>.Instance, dir) { }
    }

    private sealed class Tools : ToolProfileService
    {
        public Tools(string dir) : base(NullLogger<ToolProfileService>.Instance, dir) { }
    }
}
