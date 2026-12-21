// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.Interfaces;

/// <summary>Optional external motion of the working point. Each session has a distinct instance.</summary>
public interface IToolMotionSource
{
    IToolMotion? Current { get; }
}

public interface IToolMotion
{
    /// <summary>Called only by the serialized tool writer. Returns a world translation in metres.</summary>
    Vec2 Sample(Vec3 hitch, double heading, bool reset);
}
