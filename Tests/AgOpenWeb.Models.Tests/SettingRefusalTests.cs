// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// The store holds every setting to its rule, whoever writes it (#1098): a value that is not good
/// is refused, the setting keeps the value it had, and the refusal is reported. These tests write
/// to the store directly; the ways in (config.set, the files, the import, the wizard) have their own
/// tests beside them, and all of them end here.
/// </summary>
[TestFixture]
public class SettingRefusalTests
{
    private static readonly Type[] NumberTypes = { typeof(double), typeof(float), typeof(int), typeof(uint), typeof(long), typeof(short) };

    // Every config class of the store, and the store itself.
    private static IEnumerable<(SettingsObject Owner, PropertyInfo Property)> Settings(ConfigurationStore store)
    {
        var parts = new List<SettingsObject> { store };
        parts.AddRange(typeof(ConfigurationStore).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => typeof(SettingsObject).IsAssignableFrom(p.PropertyType))
            .Select(p => (SettingsObject)p.GetValue(store)!));
        foreach (var part in parts)
            foreach (var p in part.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (p.SetMethod?.IsPublic == true && IsSetting(p.PropertyType))
                    yield return (part, p);
    }

    private static bool IsSetting(Type t)
    {
        var e = t.IsArray ? t.GetElementType()! : t;
        return NumberTypes.Contains(e) || e.IsEnum;
    }

    [Test]
    public void Every_setting_declares_what_a_good_value_is()
    {
        var missing = Settings(new ConfigurationStore())
            .Where(s => SettingRules.For(s.Owner.GetType(), s.Property.Name) == null)
            .Select(s => s.Owner.GetType().Name + "." + s.Property.Name)
            .ToList();
        Assert.That(missing, Is.Empty,
            "A setting added to the store needs its rule in SettingRules: finite, its range, its choices, whole or not.");
    }

    [Test]
    public void Every_rule_is_of_a_setting_there_is()
    {
        foreach (var rule in SettingRules.Rules)
            Assert.That(rule.Owner.GetProperty(rule.Property), Is.Not.Null, rule.Path);
    }

    [Test]
    public void Every_config_class_of_the_store_is_checked()
    {
        foreach (var p in typeof(ConfigurationStore).GetProperties().Where(p => p.Name.EndsWith("Config") || p.PropertyType.Name.EndsWith("Config")))
            if (p.PropertyType != typeof(HotkeyConfig)) // key names only
                Assert.That(typeof(SettingsObject).IsAssignableFrom(p.PropertyType), p.Name);
    }

    [Test]
    public void Every_default_is_a_good_value()
    {
        var store = new ConfigurationStore();
        foreach (var (owner, p) in Settings(store))
        {
            var rule = SettingRules.For(owner.GetType(), p.Name)!;
            foreach (var v in Values(p.GetValue(owner)!))
                Assert.That(SettingRules.Why(rule, v), Is.Null, rule.Path);
        }
    }

    public static IEnumerable<TestCaseData> BadValues()
    {
        foreach (var rule in SettingRules.Rules)
        {
            var p = rule.Owner.GetProperty(rule.Property)!;
            var t = p.PropertyType.IsArray ? p.PropertyType.GetElementType()! : p.PropertyType;
            bool real = t == typeof(double) || t == typeof(float);
            var bad = new List<double>();
            if (real) bad.AddRange(new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity });
            if (double.IsFinite(rule.Min)) bad.Add(rule.Min - Math.Max(1, Math.Abs(rule.Min) * 0.1));
            if (double.IsFinite(rule.Max)) bad.Add(rule.Max + Math.Max(1, Math.Abs(rule.Max) * 0.1));
            if (rule.Choices != null || rule.OneOf != null) bad.Add(-77);
            if (rule.OneOf != null) bad.Add(rule.OneOf[0] + 1);
            foreach (var v in bad.Distinct())
                if (Representable(t, v))
                    yield return new TestCaseData(rule.Path, v).SetName($"{rule.Path} refuses {SettingRules.Text(v)}");
        }
    }

    [TestCaseSource(nameof(BadValues))]
    public void A_bad_value_is_refused_the_value_before_kept_and_the_refusal_reported(string path, double bad)
    {
        var store = new ConfigurationStore();
        var rule = SettingRules.Rules.Single(r => r.Path == path);
        var (owner, p) = Settings(store).Single(s => SettingRules.For(s.Owner.GetType(), s.Property.Name) == rule);
        var before = Values(p.GetValue(owner)!).ToArray();

        var reported = new List<(string Source, IReadOnlyList<SettingRefusal> Refused)>();
        store.FileSettingsRefused += (source, refused) => reported.Add((source, refused.ToList()));
        var logged = new List<SettingRefusal>();
        store.SettingRefused += logged.Add;

        using (var file = SettingSource.File(store, "a hand-edited file"))
            p.SetValue(owner, WithFirst(p.PropertyType, p.GetValue(owner)!, bad));

        Assert.That(Values(p.GetValue(owner)!), Is.EqualTo(before), "the value before is kept");
        Assert.That(logged, Has.Count.EqualTo(1), "the refusal is logged");
        Assert.That(logged[0].Setting, Is.EqualTo(path));
        Assert.That(logged[0].Reason, Does.StartWith(rule.Name));
        Assert.That(reported, Has.Count.EqualTo(1), "the operator is told once");
        Assert.That(reported[0].Source, Is.EqualTo("a hand-edited file"));
    }

    [Test]
    public void A_good_value_is_taken()
    {
        var store = new ConfigurationStore();
        using var file = SettingSource.File(store, "test");
        store.Tool.Offset = -1.25;
        store.Vehicle.Wheelbase = 0.5; // the end of the range is good
        store.Guidance.UTurnRadius = 100;
        Assert.That(store.Tool.Offset, Is.EqualTo(-1.25));
        Assert.That(store.Vehicle.Wheelbase, Is.EqualTo(0.5));
        Assert.That(store.Guidance.UTurnRadius, Is.EqualTo(100));
        Assert.That(file.Refused, Is.Empty);
    }

    [Test]
    public void A_file_with_several_bad_values_is_reported_once_with_each()
    {
        var store = new ConfigurationStore();
        var reported = new List<IReadOnlyList<SettingRefusal>>();
        store.FileSettingsRefused += (_, refused) => reported.Add(refused.ToList());

        using (SettingSource.File(store, "Tool profile 'Sprayer'"))
        {
            store.Tool.Offset = double.NaN; // #1095: every GPS cycle on a curve threw
            store.Tool.Overlap = double.PositiveInfinity;
            store.Guidance.UTurnRadius = 0.5;
        }

        Assert.That(reported, Has.Count.EqualTo(1));
        Assert.That(reported[0].Select(r => r.Setting), Is.EqualTo(new[] { "Tool.Offset", "Tool.Overlap", "Guidance.UTurnRadius" }));
        Assert.That(reported[0][0].Reason, Is.EqualTo("Tool offset must be a number (not NaN)"));
        Assert.That(store.Tool.Offset, Is.EqualTo(0));
    }

    [Test]
    public void A_command_hands_its_refusals_back_to_the_sender_not_to_the_file_notice()
    {
        var store = new ConfigurationStore();
        int files = 0;
        store.FileSettingsRefused += (_, _) => files++;
        IReadOnlyList<SettingRefusal>? answered = null;

        using (var sent = SettingSource.Command(store, "config.set|vehicle.wheelbase", r => answered = r.ToList()))
            store.Vehicle.Wheelbase = -2.88;

        Assert.That(answered!.Single().Reason, Is.EqualTo("Wheelbase must be 0.5 to 20 m (not -2.88 m)"));
        Assert.That(files, Is.Zero);
        Assert.That(store.Vehicle.Wheelbase, Is.EqualTo(2.5));
    }

    [Test]
    public void A_refusal_names_the_value_in_the_operators_units()
    {
        var store = new ConfigurationStore { IsMetric = false };
        using var sent = SettingSource.Command(store, "test");
        store.AutoSteer.MaxSteerSpeed = 100;
        Assert.That(sent.Refused.Single().Reason, Is.EqualTo("Max steer speed must be 0 to 31.07 mph (not 62.14 mph)"));
    }

    [Test]
    public void The_app_writing_a_bad_value_is_a_bug_a_debug_build_stops_at()
    {
        var store = new ConfigurationStore();
        var logged = new List<SettingRefusal>();
        store.SettingRefused += logged.Add;
#if DEBUG
        Assert.Throws<InvalidOperationException>(() => store.Tool.Offset = double.NaN);
#else
        store.Tool.Offset = double.NaN;
#endif
        Assert.That(store.Tool.Offset, Is.EqualTo(0));
        Assert.That(logged.Single().Source, Is.Null, "logged as the app's own");
    }

    [Test]
    public void A_scratch_stores_refusals_are_reported_as_the_live_stores()
    {
        var live = new ConfigurationStore();
        var reported = new List<string>();
        live.FileSettingsRefused += (source, _) => reported.Add(source);
        var scratch = new ConfigurationStore();
        live.ReportRefusalsOf(scratch);

        using (SettingSource.File(scratch, "AgOpenGPS file 'Tractor.xml'"))
            scratch.Vehicle.Wheelbase = double.PositiveInfinity;

        Assert.That(reported, Is.EqualTo(new[] { "AgOpenGPS file 'Tractor.xml'" }));
    }

    private static IEnumerable<double> Values(object value) =>
        value is Array a ? a.Cast<object>().Select(ToDouble) : new[] { ToDouble(value) };

    private static double ToDouble(object o) => o.GetType().IsEnum
        ? Convert.ToInt64(o, System.Globalization.CultureInfo.InvariantCulture)
        : Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture);

    private static bool Representable(Type t, double v)
    {
        if (t == typeof(double) || t == typeof(float)) return true;
        if (!double.IsFinite(v) || v != Math.Floor(v)) return false;
        if (t == typeof(uint)) return v >= 0 && v <= uint.MaxValue;
        return v >= int.MinValue && v <= int.MaxValue;
    }

    private static object From(Type t, double v) =>
        t.IsEnum ? Enum.ToObject(t, (int)v)
        : t == typeof(int) ? (object)(int)v
        : t == typeof(uint) ? (object)(uint)v
        : t == typeof(float) ? (object)(float)v
        : (object)v;

    // The bad value as the property takes it: an array setting gets a copy with its first element bad.
    private static object WithFirst(Type type, object current, double bad)
    {
        if (!type.IsArray) return From(type, bad);
        var copy = (Array)((Array)current).Clone();
        copy.SetValue(From(type.GetElementType()!, bad), 0);
        return copy;
    }
}
