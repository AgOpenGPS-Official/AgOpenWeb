// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.State;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Tests that persistent-state (PersistentAppState) validation catches and clamps corrupt values.
/// The settings of AppSettings that go to the ConfigurationStore are refused there
/// (SettingRefusalTests).
/// </summary>
[TestFixture]
public class SettingsValidationTests
{
    // ── Persistent state: simulator position is clamped in the setters ──

    [Test]
    public void PersistentState_ClampSimulatorLatitude()
    {
        var state = new PersistentAppState();
        state.SimulatorLatitude = 100;
        Assert.That(state.SimulatorLatitude, Is.EqualTo(90));

        state.SimulatorLatitude = -100;
        Assert.That(state.SimulatorLatitude, Is.EqualTo(-90));
    }

    [Test]
    public void PersistentState_ClampSimulatorLongitude()
    {
        var state = new PersistentAppState();
        state.SimulatorLongitude = 71280000;
        Assert.That(state.SimulatorLongitude, Is.EqualTo(180));

        state.SimulatorLongitude = -200;
        Assert.That(state.SimulatorLongitude, Is.EqualTo(-180));
    }

    [Test]
    public void PersistentState_ClampCameraPitch()
    {
        var state = new PersistentAppState();
        state.CameraPitch = 0;     // above max tilt
        Assert.That(state.CameraPitch, Is.EqualTo(-20));

        state.CameraPitch = -200;  // below straight-down
        Assert.That(state.CameraPitch, Is.EqualTo(-90));
    }
}
