// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Performance;

[NonParallelizable]
public class DisabledPassiveTests
{
    // Same drive on develop and the fork. Keep every fix, including acquisition.
    private static byte[] Drive(PassTrack track, double offset, Action<ConfigurationStore> configure)
    {
        using var rig = new HotPathHarness(track, Skip.Normal, fieldWorked: false);
        var config = ConfigurationStore.Instance;
        config.Tool.IsToolFrontFixed = config.Tool.IsToolRearFixed = false;
        config.Tool.IsToolTrailing = true;
        config.Tool.TrailingHitchLength = 6;
        config.Tool.Offset = offset;
        rig.Pipeline.SetSimulatorEnabled(true);
        configure(config);
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        int guided = 0;
        rig.Pipeline.CycleCompleted += fix =>
        {
            writer.Write(fix.Easting);
            writer.Write(fix.Northing);
            writer.Write(fix.Heading);
            writer.Write(fix.ToolEasting);
            writer.Write(fix.ToolNorthing);
            writer.Write(fix.ToolHeadingRadians);
            writer.Write(fix.IsAutoSteerEngaged);
            writer.Write(fix.SectionStates?.Length ?? 0);
            if (fix.SectionStates != null)
                foreach (bool state in fix.SectionStates) writer.Write(state);
            var g = fix.Guidance;
            writer.Write(g != null);
            if (g == null) return;
            writer.Write(g.HasGuidance);
            writer.Write(g.HowManyPathsAway);
            writer.Write(g.SteerAngle);
            writer.Write(g.SteerAngleRaw);
            writer.Write(g.CrossTrackError);
            writer.Write(g.HasGoalPoint);
            writer.Write(g.GoalPoint.Easting);
            writer.Write(g.GoalPoint.Northing);
            if (fix.IsAutoSteerEngaged && g.HasGuidance && g.DisplayTrack != null) guided++;
            writer.Write(g.DisplayTrack?.Points.Count ?? 0);
            if (g.DisplayTrack != null)
                foreach (var p in g.DisplayTrack.Points)
                {
                    writer.Write(p.Easting);
                    writer.Write(p.Northing);
                }
        };
        rig.Drive(-70, 70);
        Assert.That(guided, Is.GreaterThan(450));
        TestContext.Progress.WriteLine($"{track} {offset} m: {guided} guided fixes");
        return data.ToArray();
    }

    [Test]
    public void DisabledFeatureIgnoresRetainedSettings([Values] PassTrack track, [Values(-.1524,0,.1524)] double offset)
    {
        var switches = FeatureSwitches.Enabled;
        var previous = ConfigurationStore.Instance;
        try
        {
            FeatureSwitches.Enabled = switches & ~SwitchedFeature.PassiveGuidance;
            var clean = Drive(track, offset, _ => { });
            var retained = Drive(track, offset, config =>
            {
                config.Tool.ContinuousDraftEnabled = true;
                config.Tool.CurveCompensation = true;
                config.Tool.ImplementGpsAntennaRight = .3048;
                config.Simulator.Drill = new(25, 10, 80, 2);
                config.Simulator.DrillReceiver = SimulatorConfig.ReceiverTest.Lost;
            });
            Assert.That(retained.AsSpan().SequenceEqual(clean), Is.True, "Disabled settings changed GPS cycle output");
        }
        finally
        {
            FeatureSwitches.Enabled = switches;
            ConfigurationStore.SetInstance(previous);
        }
    }
}
