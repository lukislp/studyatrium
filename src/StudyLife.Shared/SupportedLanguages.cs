// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

/// <summary>
/// The one list of UI languages and the one tag-matching rule, shared by the client (language
/// picker, start-up rule: <c>UiLanguage</c> keeps the display data - flag and native name - on
/// top of this list) and the server (validation of the per-user language setting, lookup in the
/// server text catalogue). A client test keeps this list in step with the i18ntext tables, a
/// server test keeps it in step with the server text catalogue, and tools/check-i18n.py checks
/// the files of both, so a language cannot be added in one place only.
/// </summary>
public static class SupportedLanguages
{
    /// <summary>The language of a start that has no stored choice and no usable device language:
    /// the neutral one, not the maintainer's own. Also the second step of every text lookup
    /// (language, then this, then the key itself).</summary>
    public const string Fallback = "en";

    /// <summary>What the product has always shown and sent when it does not know better: the
    /// first start used to force German, and the server only ever sent German. An existing user
    /// whose language the server has not heard yet therefore keeps getting German until their
    /// client reports its language.</summary>
    public const string LegacyDefault = "de";

    /// <summary>The supported language codes in picker order (English first, Chinese last).</summary>
    public static IReadOnlyList<string> Codes { get; } = new[]
    {
        "en", "de", "fr", "es", "it", "pt", "nl", "da", "sv", "fi", "el", "pl", "cs", "sk", "hu",
        "ro", "bg", "hr", "sl", "et", "lv", "lt", "mt", "ga", "uk", "ru", "zh",
    };

    /// <summary>True for exactly one of <see cref="Codes"/> (lower case, no region); the check
    /// behind the 400 of the language endpoint.</summary>
    public static bool IsSupported(string? code) => code is not null && Find(code) is not null;

    /// <summary>
    /// Matches one BCP 47 language tag against the supported languages: the whole tag first, then
    /// its primary language subtag (<c>pt-BR</c> and <c>pt_PT</c> give <c>pt</c>, <c>de-AT</c> gives
    /// <c>de</c>). Chinese is the one language whose written form the primary subtag does not tell
    /// (<c>zh-TW</c> and <c>zh-CN</c> share <c>zh</c>): because the tables hold Simplified Chinese
    /// only, the subtags decide, see <see cref="ChineseIsSimplified"/>. Returns null when the
    /// language is not supported (Norwegian, Japanese, Traditional Chinese, ...), so a caller can
    /// go on with the next preference. Apart from Chinese none of the tables distinguishes regions
    /// or scripts, so there is nothing finer to match on.
    /// </summary>
    public static string? Match(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var normalized = tag.Trim().Replace('_', '-').ToLowerInvariant();
        if (Find(normalized) is { } exact) return exact;
        var dash = normalized.IndexOf('-');
        if (dash <= 0) return null;
        var primary = normalized[..dash];
        if (primary == "zh") return ChineseIsSimplified(normalized[(dash + 1)..]) ? Find("zh") : null;
        return Find(primary);
    }

    /// <summary>Whether the subtags of a <c>zh</c> tag name Simplified Chinese. A script subtag
    /// wins over a region, because it states the written form explicitly: <c>zh-Hans-HK</c> is
    /// Simplified and matches, <c>zh-Hant-CN</c> is Traditional and does not (the legacy Windows
    /// <c>CHS</c>/<c>CHT</c> subtags count like Hans/Hant). Without a script, <c>TW</c>, <c>HK</c>
    /// and <c>MO</c> are Traditional; every other tag (plain <c>zh</c> past the whole-tag check,
    /// <c>CN</c>, <c>SG</c>, an unknown region) falls back to the language's default, which for
    /// the supported table is Simplified.</summary>
    private static bool ChineseIsSimplified(string subtags)
    {
        var parts = subtags.Split('-');
        if (parts.Any(p => p is "hant" or "cht")) return false;
        if (parts.Any(p => p is "hans" or "chs")) return true;
        return !parts.Any(p => p is "tw" or "hk" or "mo");
    }

    private static string? Find(string code)
    {
        foreach (var known in Codes)
        {
            if (known == code) return known;
        }
        return null;
    }
}
