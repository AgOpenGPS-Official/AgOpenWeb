// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using AgOpenWeb.ViewModels.Wizards.SteerWizard;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A web command is held to the settings' rules by the backend, whatever page sends it (#1098): a
/// remixed or third-party page can send anything. <c>config.set</c> and the steer wizard's fields
/// refuse a value no setting takes, the setting keeps its value, and the sender is told why.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class SettingRefusalCommandTests
{
    private ConfigurationStore _store = null!;
    private IConfigurationService _cfg = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        _cfg = Substitute.For<IConfigurationService>();
        _cfg.Store.Returns(_store);
    }

    private string? ConfigSet(string key, string value) => RemoteServerWiring.ApplyCheckedConfigSet(_store, _cfg, key, value);

    [Test]
    public void Passive_settings_refuse_malformed_commands_without_changing_the_tool()
    {
        _store.Tool.ContinuousDraftEnabled = true;
        _store.Tool.PassiveAggressiveness = 110;
        Assert.That(ConfigSet("tool.continuousDraftEnabled", "bad"), Is.Not.Null.And.Not.Empty);
        Assert.That(ConfigSet("tool.passiveAggressiveness", "bad"), Is.Not.Null.And.Not.Empty);
        Assert.That(ConfigSet("tool.passiveAggressiveness", "110.8"), Is.Not.Null.And.Not.Empty);
        Assert.That(_store.Tool.ContinuousDraftEnabled, Is.True);
        Assert.That(_store.Tool.PassiveAggressiveness, Is.EqualTo(110));
    }

    public static IEnumerable<TestCaseData> EveryKeyAndBadValue()
    {
        foreach (var rule in SettingRules.Rules.Where(r => r.Key != null))
        {
            string prefix = rule.Key == "tool.sectionWidth" ? "0," : "";
            var bad = new List<string> { "NaN", "Infinity", "-Infinity" };
            if (double.IsFinite(rule.Min)) bad.Add(Sent(rule, rule.Min - Math.Max(1, Math.Abs(rule.Min) * 0.1)));
            if (double.IsFinite(rule.Max)) bad.Add(Sent(rule, rule.Max + Math.Max(1, Math.Abs(rule.Max) * 0.1)));
            if (rule.Choices != null || rule.OneOf != null) bad.Add("-77");
            foreach (var v in bad)
                yield return new TestCaseData(rule.Key, prefix + v).SetName($"config.set {rule.Key} refuses {v}");
        }
    }

    // The value as config.set sends it (U-turn compensation in percent).
    private static string Sent(SettingRule rule, double stored) =>
        (rule.Unit == SettingUnit.ChangePercent ? GuidanceConfig.UTurnCompensationToPercent(stored) : stored)
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    [TestCaseSource(nameof(EveryKeyAndBadValue))]
    public void Config_set_refuses_a_bad_value_and_keeps_the_one_before(string key, string value)
    {
        var rule = SettingRules.ByKey(key)!;
        string before = Snapshot();

        string? why = ConfigSet(key, value);

        Assert.That(why, Is.Not.Null.And.Not.Empty, "the sender is told why");
        Assert.That(Snapshot(), Is.EqualTo(before), rule.Path + " kept its value");
    }

    [Test]
    public void Config_set_takes_a_good_value()
    {
        Assert.That(ConfigSet("tool.offset", "-1.25"), Is.Null);
        Assert.That(_store.Tool.Offset, Is.EqualTo(-1.25));
        Assert.That(ConfigSet("autosteer.nudgeDistance", "20.32"), Is.Null, "an imperial 8 in, rounded (#112)");
        Assert.That(_store.AutoSteer.NudgeDistance, Is.EqualTo(20));
    }

    [Test]
    public void A_setting_with_no_range_before_is_refused_now()
    {
        // These took any number, NaN included, before #1098.
        Assert.That(ConfigSet("gps.headingFusionWeight", "NaN"), Is.EqualTo("Heading fusion must be a number (not NaN)"));
        Assert.That(ConfigSet("machine.pin", "3,999"), Does.StartWith("Pin function must be one of"));
        Assert.That(_store.Machine.GetPinAssignment(3), Is.EqualTo(PinFunction.Section4));
        Assert.That(ConfigSet("tool.sectionColor", "0,1000000"), Does.StartWith("Section colour must be"));
        Assert.That(ConfigSet("display.uiScale", "120"), Does.StartWith("Screen scale must be one of 100, 115, 130, 150"));
    }

    [TestCase("Wheelbase", "NaN")]
    [TestCase("Wheelbase", "0")]
    [TestCase("Wheelbase", "1e400")]
    [TestCase("TrackWidth", "-Infinity")]
    public void A_wizard_field_is_held_to_its_settings_rule(string field, string value)
    {
        var w = new SteerWizardViewModel(_cfg, new InlineUiDispatcher(), Substitute.For<IAutoSteerService>());
        var dims = w.Steps.OfType<VehicleDimensionsStepViewModel>().Single();
        w.GoToStep(w.Steps.IndexOf(dims));
        dims.Wheelbase = 2.88;
        dims.TrackWidth = 1.8;

        string? why = RemoteServerWiring.SetWizardProp(_store, w, field, value);

        Assert.That(why, Is.Not.Null);
        Assert.That(dims.Wheelbase, Is.EqualTo(2.88));
        Assert.That(dims.TrackWidth, Is.EqualTo(1.8));
    }

    [Test]
    public void A_wizard_field_of_no_setting_takes_only_a_number()
    {
        var w = new SteerWizardViewModel(_cfg, new InlineUiDispatcher(), Substitute.For<IAutoSteerService>());
        var cpd = w.Steps.OfType<CpdCircleTestStepViewModel>().Single();
        w.GoToStep(w.Steps.IndexOf(cpd));
        double before = cpd.Diameter;

        Assert.That(RemoteServerWiring.SetWizardProp(_store, w, "Diameter", "NaN"), Is.EqualTo("Diameter must be a number"));
        Assert.That(cpd.Diameter, Is.EqualTo(before));
        Assert.That(RemoteServerWiring.SetWizardProp(_store, w, "Diameter", "24.5"), Is.Null);
        Assert.That(cpd.Diameter, Is.EqualTo(24.5));
    }

    [Test]
    public void Every_wizard_field_of_a_setting_names_one_there_is()
    {
        foreach (var step in typeof(SteerWizardViewModel).Assembly.GetTypes())
            foreach (var p in step.GetProperties())
                if (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<SettingOfAttribute>(p) is { } of)
                    Assert.That(of.Rule, Is.Not.Null, step.Name + "." + p.Name);
    }

    // Every setting's value, to see that a refusal changed none.
    private string Snapshot()
    {
        var parts = new List<object> { _store };
        parts.AddRange(typeof(ConfigurationStore).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => typeof(SettingsObject).IsAssignableFrom(p.PropertyType)).Select(p => p.GetValue(_store)!));
        var sb = new System.Text.StringBuilder();
        foreach (var part in parts)
            foreach (var p in part.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                if (p.GetIndexParameters().Length > 0 || p.GetMethod == null) continue;
                var v = p.GetValue(part);
                sb.Append(p.Name).Append('=')
                    .Append(v is System.Collections.IEnumerable e and not string ? string.Join(",", e.Cast<object>()) : v)
                    .Append(';');
            }
        return sb.ToString();
    }
}
