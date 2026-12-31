// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.Coverage;

/// <summary>
/// One direction marker on the worked area (#1304): where a painted strip's middle was (a run of sections
/// painting side by side), how wide it was and the way it was moving. Plane metres from the field origin; the heading in radians, clockwise
/// from north. <see cref="Rgb"/> is the colour its first section painted with (0xRRGGBB).
/// </summary>
public readonly record struct DirectionMark(float Easting, float Northing, float Heading, float Width, uint Rgb);
