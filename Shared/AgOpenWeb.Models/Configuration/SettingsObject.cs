// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// A config class of the <see cref="ConfigurationStore"/>. Every setter of a setting calls
/// <c>Set</c>: the value is held to the setting's rule (<see cref="SettingRules"/>) before it is
/// taken, whoever writes it. A value that is not good is refused: the setting keeps the value it
/// had, and the refusal is reported (<see cref="SettingSource"/>). No setter has a check of its own.
/// </summary>
public abstract class SettingsObject : ObservableObject
{
    /// <summary>The store this belongs to: its units for the message, and its refusal events.</summary>
    internal ConfigurationStore? Store { get; set; }

    protected bool Set(ref double field, double value, [CallerMemberName] string property = "") =>
        Good(property, value) && SetProperty(ref field, value, property);

    protected bool Set(ref int field, int value, [CallerMemberName] string property = "") =>
        Good(property, value) && SetProperty(ref field, value, property);

    protected bool Set(ref uint field, uint value, [CallerMemberName] string property = "") =>
        Good(property, value) && SetProperty(ref field, value, property);

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string property = "") where T : struct, Enum =>
        Good(property, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)) && SetProperty(ref field, value, property);

    /// <summary>An array setting: every element is held to the property's rule.</summary>
    protected bool Set<T>(ref T[] field, T[] value, [CallerMemberName] string property = "") where T : IConvertible
    {
        foreach (var v in value)
            if (!Good(property, v.ToDouble(System.Globalization.CultureInfo.InvariantCulture))) return false;
        return SetProperty(ref field, value, property);
    }

    /// <summary>
    /// True when <paramref name="value"/> is good for <paramref name="property"/>'s rule; otherwise
    /// the refusal is reported and false. For a setter that writes one element of an array setting.
    /// </summary>
    protected bool Good(string property, double value)
    {
        var rule = SettingRules.For(GetType(), property);
        if (rule == null)
        {
#if DEBUG
            throw new InvalidOperationException($"{GetType().Name}.{property} has no rule in SettingRules");
#else
            return true;
#endif
        }
        if (SettingRules.Why(rule, value, Store?.IsMetric ?? true) is not { } why) return true;
        SettingSource.Refuse(Store, rule, value, why);
        return false;
    }
}
