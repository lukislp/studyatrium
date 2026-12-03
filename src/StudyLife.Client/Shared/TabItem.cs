// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Shared;

/// <summary>One tab of <see cref="Tabs"/>: a stable id (used for the generated element ids and as the
/// selected value), the visible label and an optional decorative glyph (hidden from screen readers).</summary>
public sealed record TabItem(string Id, string Label, string? Icon = null);
