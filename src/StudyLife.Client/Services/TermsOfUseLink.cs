// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Services;

/// <summary>The app publisher's terms of use on legal.lktec.org: the one place for its addresses, next
/// to <see cref="PrivacyPolicyLink"/>. They cover the two services the publisher runs, the push relay
/// and the Alexa voice bridge.</summary>
public static class TermsOfUseLink
{
    public const string German = "https://legal.lktec.org/studyatrium/terms/";

    public const string English = "https://legal.lktec.org/en/studyatrium/terms/";

    /// <summary>The German page for a German UI, the English page for every other language.</summary>
    public static string For(string? language) =>
        language is not null && language.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? German : English;
}
