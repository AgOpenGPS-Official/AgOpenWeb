// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// The VT cards, web cards and AgShare are built but switched off for now (the foundation and
/// navigation first), and a feature switched off takes no commands.
/// </summary>
public class FeatureSwitchesTests
{
    [Test]
    public void Vt_web_cards_and_agshare_are_off_by_default()
        => Assert.That(FeatureSwitches.Default, Is.EqualTo(SwitchedFeature.None));

    /// <summary>The search planner makes the U-turns unless the method before it is turned on by name; <c>all</c>
    /// (the hidden features) does not turn the old method on.</summary>
    [Test]
    public void The_planner_is_the_u_turn_method_unless_the_old_one_is_turned_on()
    {
        var before = FeatureSwitches.Enabled;
        try
        {
            FeatureSwitches.Enabled = FeatureSwitches.Default;
            Assert.That(FeatureSwitches.UTurnPlanner, Is.True, "by default");
            FeatureSwitches.Enabled = FeatureSwitches.Parse("all");
            Assert.That(FeatureSwitches.UTurnPlanner, Is.True, "with the hidden features on");
            FeatureSwitches.Enabled = FeatureSwitches.Parse("oldturn");
            Assert.That(FeatureSwitches.UTurnPlanner, Is.False, "the old method turned on");
        }
        finally { FeatureSwitches.Enabled = before; }
    }

    [TestCase(null, SwitchedFeature.None)]
    [TestCase("", SwitchedFeature.None)]
    [TestCase("vt", SwitchedFeature.VirtualTerminal)]
    [TestCase(" WebCards , agshare ", SwitchedFeature.WebCards | SwitchedFeature.AgShare)]
    [TestCase(" Passive ", SwitchedFeature.PassiveGuidance)]
    [TestCase("all", SwitchedFeature.All)]
    [TestCase("oldturn", SwitchedFeature.OldUTurn)]
    [TestCase("all,oldturn", SwitchedFeature.All | SwitchedFeature.OldUTurn)]
    [TestCase("planner", SwitchedFeature.None)] // the name it was turned on by before it was the default: nothing to do
    [TestCase("vt,nonsense", SwitchedFeature.VirtualTerminal)]
    public void The_environment_list_turns_features_on(string? list, SwitchedFeature expected)
        => Assert.That(FeatureSwitches.Parse(list), Is.EqualTo(expected));

    [TestCase("config.set", "tool.continuousDraftEnabled:1")]
    [TestCase("config.set", "tool.curveCompensation:1")]
    [TestCase("config.set", "tool.passiveAggressiveness:1")]
    [TestCase("config.set", "tool.allowPandaTilt:1")]
    [TestCase("config.set", "tool.implementGpsAntennaForeAft:1")]
    [TestCase("config.set", "tool.implementGpsAntennaRight:1")]
    [TestCase("config.set", "tool.implementGpsAntennaHeight:1")]
    [TestCase("config.set", "tool.draftMaximumOffsetMeters:1")]
    [TestCase("sim.preview", "start")]
    [TestCase("sim.receiver", "1")]
    [TestCase("sim.drill", "25,0,80,2")]
    [TestCase("vt.key", "0,s,5000,p")]
    [TestCase("vt.gateway", "192.168.5.10")]
    [TestCase("webcard.save", "-1\tHAT\thttp://{host}/")]
    [TestCase("webcard.delete", "0")]
    [TestCase("agshare.upload", "0\tField 1")]
    [TestCase("agshare.test", "")]
    [TestCase("config.set", "conn.agShareEnabled:1")]
    [TestCase("config.set", "conn.agShareApiKey:abc")]
    public void A_hidden_feature_takes_no_commands(string cmd, string arg)
    {
        Assert.That(FeatureSwitches.Allows(cmd, arg, SwitchedFeature.None), Is.False, "hidden");
        Assert.That(FeatureSwitches.Allows(cmd, arg, SwitchedFeature.All), Is.True, "turned on");
    }

    [TestCase("track.activate", "0")]
    [TestCase("config.set", "conn.ntripEnabled:1")]
    [TestCase("isobus.sectionControl", "")]
    [TestCase("config.set", "tool.offset:1")]
    [TestCase("sim.toggleEnable", "")]
    [TestCase("field.close", "")]
    public void Everything_else_is_untouched(string cmd, string arg)
        => Assert.That(FeatureSwitches.Allows(cmd, arg, SwitchedFeature.None), Is.True);

    [Test]
    public void Each_feature_is_switched_on_its_own()
    {
        Assert.That(FeatureSwitches.Allows("vt.key", "", SwitchedFeature.WebCards), Is.False);
        Assert.That(FeatureSwitches.Allows("webcard.save", "", SwitchedFeature.AgShare), Is.False);
        Assert.That(FeatureSwitches.Allows("agshare.fetch", "", SwitchedFeature.VirtualTerminal), Is.False);
    }
}
