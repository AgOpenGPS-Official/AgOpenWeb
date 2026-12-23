// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>UI size (Screen &amp; Alerts): only the offered steps are taken.</summary>
[TestFixture]
public class DisplayConfigTests
{
    [Test]
    public void UiScale_DefaultsTo100()
    {
        Assert.That(new DisplayConfig().UiScale, Is.EqualTo(100));
    }

    [TestCase(100)]
    [TestCase(115)]
    [TestCase(150)]
    public void UiScale_takes_a_step(int set)
    {
        var d = new DisplayConfig { UiScale = set };
        Assert.That(d.UiScale, Is.EqualTo(set));
    }

    [TestCase(0)]     // a missing or broken saved value
    [TestCase(120)]
    [TestCase(125)]
    [TestCase(400)]
    public void UiScale_other_than_a_step_is_refused(int set)
    {
        var store = new ConfigurationStore();
        store.Display.UiScale = 130;
        using (var sent = SettingSource.Command(store, "test"))
        {
            store.Display.UiScale = set;
            Assert.That(sent.Refused, Has.Count.EqualTo(1));
        }
        Assert.That(store.Display.UiScale, Is.EqualTo(130));
    }
}
