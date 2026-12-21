// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;
using NUnit.Framework;
using System.Text.Json;

namespace AgOpenWeb.Services.Tests.DraftCompensation;

public class CalibrationProfileTests
{
    private DirectoryInfo _dir = null!;
    private string Root => _dir.FullName;
    [SetUp] public void Create() => _dir = Directory.CreateTempSubdirectory();
    [TearDown] public void Cleanup() => _dir.Delete(true);

    private ConfigurationStore Pair(string vehicle, string tool) =>
        new() { ActiveVehicleProfileName = vehicle, ActiveToolProfileName = tool };

    private void Save(string vehicle, string tool, double delay)
    {
        var c = Pair(vehicle, tool);
        ToolProfileJsonService.Save(Root, tool, c);
        PassiveCalibrationStore.Save(Root, c, new(delay, SimulatorConfig.ResponseSettings.Capture(c), delay+.1, delay-.1));
    }

    private SimulatorConfig.Calibration? Reload(string vehicle, string tool)
    {
        var c = Pair(vehicle, tool);
        Assert.That(ToolProfileJsonService.Load(Root, tool, c), Is.True);
        return c.Simulator.ForProfile(c);
    }

    [Test]
    public void SeparatePairsSurviveRestartAndRecalibration()
    {
        Save("A","Planter",1.2);
        Save("B","Planter",.9);
        Save("A","Drill",1.6);
        Save("A","Planter",1.4);
        Assert.That(Reload("A","Planter")!.LeftDriftSeconds, Is.EqualTo(1.3).Within(1e-8));
        Assert.That(Reload("B","Planter")!.RightDriftSeconds, Is.EqualTo(1));
        Assert.That(Reload("A","Drill")!.Seconds, Is.EqualTo(1.6));
        Assert.That(Reload("B","Drill"), Is.Null);
        Assert.That(File.ReadAllText(Path.Combine(Root,"Planter.json")), Does.Not.Contain("simulatorCalibration"));
    }

    [Test]
    public void LegacyCalibrationBelongsToTheOriginalTractor()
    {
        var c = Pair("B","Drill");
        var before = new SimulatorConfig.Calibration(1.25,
            SimulatorConfig.ResponseSettings.Capture(c) with { Vehicle = "A", Tool = null }, 1, 1.5);
        string path = Path.Combine(Root,"Drill.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { tool = new { simulatorCalibration = before } }));
        Assert.That(ToolProfileJsonService.Load(Root,"Drill",c), Is.True);
        Assert.That(c.Simulator.ForProfile(c), Is.Null);
        ToolProfileJsonService.Save(Root,"Drill",c);
        Assert.That(File.ReadAllText(path), Does.Not.Contain("simulatorCalibration"));
        Assert.That(Reload("A","Drill")!.LeftDriftSeconds, Is.EqualTo(1.5));
        Assert.That(Reload("B","Drill"), Is.Null);
    }

    [Test]
    public void GeometryAndPairChangesRejectStaleResults()
    {
        var c = Pair("A","Drill");
        var result = new SimulatorConfig.Calibration(1, SimulatorConfig.ResponseSettings.Capture(c));
        c.Tool.Offset = .1;
        Assert.That(result.Matches(c), Is.False);
        c.Tool.Offset = 0;
        c.ActiveToolProfileName = "Planter";
        Assert.Throws<InvalidDataException>(() => PassiveCalibrationStore.Save(Root,c,result));
    }

    [Test]
    public void DamagedFileCannotOverwriteOtherPairs()
    {
        Save("A","Drill",1.1);
        string path = Path.Combine(Root,"Calibrations","passive.json");
        File.WriteAllText(path, "{");
        Assert.That(Reload("A","Drill"), Is.Null);
        Assert.Throws<InvalidDataException>(() => Save("B","Drill",1.2));
        Assert.That(File.ReadAllText(path), Is.EqualTo("{"));
    }

    [Test]
    public void BackupRestoresEarlierCalibration()
    {
        Save("A","Drill",1.1);
        Save("A","Drill",1.2);
        File.WriteAllText(Path.Combine(Root,"Calibrations","passive.json"), "{");
        Assert.That(Reload("A","Drill")!.Seconds, Is.EqualTo(1.1));
    }

    [Test]
    public void RenameAndDeleteOnlyAffectMatchingPairs()
    {
        Save("A","Drill",1.1);
        Save("B","Drill",1.2);
        var c = Pair("A","Drill");
        PassiveCalibrationStore.ChangeProfile(Root,c,true,"A","C");
        Assert.That(Reload("C","Drill")!.Seconds, Is.EqualTo(1.1));
        Assert.That(Reload("A","Drill"), Is.Null);
        PassiveCalibrationStore.ChangeProfile(Root,c,true,"C",null);
        Assert.That(Reload("C","Drill"), Is.Null);
        Assert.That(Reload("B","Drill")!.Seconds, Is.EqualTo(1.2));
    }
}
