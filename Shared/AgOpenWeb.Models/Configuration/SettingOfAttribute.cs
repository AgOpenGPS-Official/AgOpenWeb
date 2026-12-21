// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// A field edited somewhere else before it goes to the store (a steer wizard step's), that holds
/// the value of <paramref name="property"/> on <paramref name="owner"/>: an edit of it is held to
/// that setting's rule (<see cref="SettingRules"/>) when it is made, not only when it is saved.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SettingOfAttribute(Type owner, string property) : Attribute
{
    public Type Owner { get; } = owner;
    public string Property { get; } = property;

    /// <summary>The rule of the setting this field holds.</summary>
    public SettingRule? Rule => SettingRules.For(Owner, Property);
}
