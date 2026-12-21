// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Services;

/// <summary>The app publisher's support page on legal.lktec.org (how to set up a server): the one place
/// for its addresses, next to <see cref="PrivacyPolicyLink"/> and <see cref="AccessibilityStatementLink"/>.</summary>
public static class SupportPageLink
{
    public const string German = "https://legal.lktec.org/studyatrium/support/";

    public const string English = "https://legal.lktec.org/en/studyatrium/support/";

    /// <summary>The German page for a German UI, the English page for every other language.</summary>
    public static string For(string? language) =>
        language is not null && language.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? German : English;
}
