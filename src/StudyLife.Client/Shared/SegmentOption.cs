// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Shared;

/// <summary>One segment of a <see cref="SegmentedControl{TValue}"/>: the value it stands for, its
/// visible text, an optional decorative glyph (hidden from screen readers) and optional extra CSS.</summary>
public sealed record SegmentOption<TValue>(
    TValue Value, string Label, string? Icon = null, string? IconClass = null, string? Class = null);
