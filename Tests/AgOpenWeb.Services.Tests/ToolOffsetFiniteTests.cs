// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The tool offset (<see cref="ToolConfig.Offset"/>) is always a number within the settings page's range. A profile
/// file may hold NaN and the infinities (the profile readers take named floating-point literals, and an AgOpenGPS file
/// is parsed as text), or a number the page refuses, and a screen sends finite numbers within the range only, so only a
/// file edited by hand gave one. Read as it was, NaN made every GPS cycle on a curve throw
/// (<c>ToolOffsetGuidanceTests</c>). Each profile reader holds it to the range, 0 for one that is no number, as they
/// already hold the U-turn values (<see cref="VehicleToolLimits.Hold"/>), and the setting keeps nothing else,
/// whoever sets it.
/// </summary>
[TestFixture]
public class ToolOffsetFiniteTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "aow-tooloffset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void The_setting_never_keeps_an_offset_that_is_not_a_number(double offset)
    {
        var tool = new ToolConfig { Offset = 1.25 };
        tool.Offset = offset;
        Assert.That(tool.Offset, Is.EqualTo(0), "no number is no offset");

        tool.Offset = -2.5;
        Assert.That(tool.Offset, Is.EqualTo(-2.5), "a number is kept as it is");
    }

    [TestCase(double.MaxValue, 25.0)]
    [TestCase(-double.MaxValue, -25.0)]
    [TestCase(1e6, 25.0)]
    [TestCase(30.0, 25.0)]
    [TestCase(-30.0, -25.0)]
    [TestCase(25.0, 25.0)]
    [TestCase(-25.0, -25.0)]
    [TestCase(24.5, 24.5)]
    public void The_setting_holds_an_offset_to_the_settings_range_whoever_sets_it(double offset, double kept)
    {
        var tool = new ToolConfig { Offset = offset };
        Assert.That(tool.Offset, Is.EqualTo(kept));
    }

    [Test]
    public void The_settings_page_refuses_what_the_setting_would_not_keep()
    {
        var store = new ConfigurationStore();
        Assert.That(VehicleToolLimits.Check("tool.offset", "25", store), Is.Null, "the furthest kept is taken");
        Assert.That(VehicleToolLimits.Check("tool.offset", "-25", store), Is.Null);
        Assert.That(VehicleToolLimits.Check("tool.offset", "25.01", store), Is.Not.Null, "further is refused");
        Assert.That(VehicleToolLimits.Check("tool.offset", "-25.01", store), Is.Not.Null);
    }

    [TestCase("NaN", 0.0)]
    [TestCase("Infinity", 0.0)]
    [TestCase("-Infinity", 0.0)]
    [TestCase("1.5", 1.5)]
    [TestCase("30", 25.0)]
    [TestCase("-30", -25.0)]
    public void A_tool_profile_edited_by_hand_reads_a_number_in_the_settings_range(string written, double read)
    {
        ToolProfileJsonService.Save(_dir, "Drill", new ConfigurationStore());
        var path = Path.Combine(_dir, "Drill.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        node["tool"]!.AsObject()["offset"] = Written(written);
        File.WriteAllText(path, node.ToJsonString());

        var store = new ConfigurationStore();
        store.Tool.Offset = 3; // the implement open before
        Assert.That(ToolProfileJsonService.Load(_dir, "Drill", store), Is.True, "the profile reads");
        Assert.That(store.Tool.Offset, Is.EqualTo(read));
    }

    [TestCase("NaN", 0.0)]
    [TestCase("Infinity", 0.0)]
    [TestCase("1.5", 1.5)]
    [TestCase("30", 25.0)]
    public void An_older_combined_profile_edited_by_hand_reads_a_number_in_the_settings_range(string written, double read)
    {
        ProfileJsonServiceV1.Save(_dir, "Old", new ConfigurationStore());
        var path = Path.Combine(_dir, "Old.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        node["tool"]!.AsObject()["offset"] = Written(written);
        File.WriteAllText(path, node.ToJsonString());

        var store = new ConfigurationStore();
        store.Tool.Offset = 3;
        Assert.That(ProfileJsonServiceV1.Load(_dir, "Old", store), Is.True, "the profile reads");
        Assert.That(store.Tool.Offset, Is.EqualTo(read));
    }

    [TestCase("NaN", 0.0)]
    [TestCase("Infinity", 0.0)]
    [TestCase("1e400", 0.0)] // read as an infinity
    [TestCase("0.4", 0.4)]
    [TestCase("30", 25.0)]
    public void An_AgOpenGPS_profile_reads_a_number_in_the_settings_range(string written, double read)
    {
        var store = new ConfigurationStore();
        store.Tool.Offset = 3;
        AgOpenGpsSettings.ApplyToStore(new Dictionary<string, string> { ["setVehicle_toolOffset"] = written },
            "Imported", "Imported.xml", store);
        Assert.That(store.Tool.Offset, Is.EqualTo(read));
    }

    // A number is written as a JSON number, NaN and the infinities as the named literals the readers take.
    private static JsonNode Written(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? JsonValue.Create(v)
            : JsonValue.Create(text);
}
