// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

public class SupportedLanguagesTests
{
    [Fact]
    public void Codes_are_unique_lower_case_two_letter_codes_with_the_fallback_first()
    {
        var codes = SupportedLanguages.Codes;
        Assert.Equal(27, codes.Count);
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[a-z]{2}$", c));
        Assert.Equal(SupportedLanguages.Fallback, codes[0]);
        Assert.Contains(SupportedLanguages.LegacyDefault, codes);
    }

    [Fact]
    public void Chinese_is_appended_after_the_existing_languages()
    {
        var codes = SupportedLanguages.Codes;
        Assert.Equal("zh", codes[^1]);
        Assert.Equal("ru", codes[^2]);
    }

    [Theory]
    [InlineData("de", true)]
    [InlineData("pt", true)]
    [InlineData("DE", false)]
    [InlineData("pt-BR", false)]
    [InlineData("xx", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupported_accepts_only_registry_codes(string? code, bool expected)
        => Assert.Equal(expected, SupportedLanguages.IsSupported(code));

    [Theory]
    [InlineData("de-AT", "de")]
    [InlineData("pt_PT", "pt")]
    [InlineData(" EN ", "en")]
    [InlineData("zh-Hans", "zh")]
    [InlineData("zh-CN", "zh")]
    [InlineData("-de", null)]
    [InlineData(null, null)]
    public void Match_finds_the_language_of_a_tag(string? tag, string? expected)
        => Assert.Equal(expected, SupportedLanguages.Match(tag));

    [Theory]
    [InlineData("zh", "zh")]
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-SG", "zh")]
    [InlineData("zh-Hans", "zh")]
    [InlineData("zh-Hans-CN", "zh")]
    [InlineData("zh_Hans_SG", "zh")]
    [InlineData("ZH-HANS", "zh")]
    [InlineData("zh-CHS", "zh")]
    [InlineData("zh-Hans-HK", "zh")]
    [InlineData("zh-TW", null)]
    [InlineData("zh-HK", null)]
    [InlineData("zh-MO", null)]
    [InlineData("zh-Hant", null)]
    [InlineData("zh-Hant-TW", null)]
    [InlineData("zh-Hant-CN", null)]
    [InlineData("ZH_TW", null)]
    [InlineData("zh-CHT", null)]
    public void Chinese_tags_match_simplified_only(string? tag, string? expected)
        => Assert.Equal(expected, SupportedLanguages.Match(tag));
}
