// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

public class UiLanguageTests
{
    private static readonly string[] German = { "de-DE", "en-US" };

    [Theory]
    [InlineData("en", "en")]
    [InlineData("de", "de")]
    [InlineData("DE", "de")]
    [InlineData(" fr ", "fr")]
    public void Exact_tag_matches(string tag, string expected)
        => Assert.Equal(expected, UiLanguage.Match(tag));

    [Theory]
    [InlineData("pt-BR", "pt")]
    [InlineData("pt_PT", "pt")]
    [InlineData("de-AT", "de")]
    [InlineData("en-GB", "en")]
    [InlineData("ga-IE", "ga")]
    [InlineData("el-GR", "el")]
    [InlineData("uk-UA", "uk")]
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-SG", "zh")]
    [InlineData("zh-Hans", "zh")]
    public void Region_tag_matches_its_language(string tag, string expected)
        => Assert.Equal(expected, UiLanguage.Match(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("no")]
    [InlineData("nb-NO")]
    [InlineData("ja")]
    [InlineData("-de")]
    [InlineData("klingon")]
    [InlineData("zh-TW")]
    [InlineData("zh-HK")]
    [InlineData("zh-MO")]
    [InlineData("zh-Hant")]
    [InlineData("zh-Hant-TW")]
    public void Unsupported_or_malformed_tag_does_not_match(string? tag)
        => Assert.Null(UiLanguage.Match(tag));

    [Fact]
    public void Traditional_Chinese_skips_to_the_next_preference_instead_of_simplified()
        => Assert.Equal("zh", UiLanguage.Resolve(null, new[] { "zh-TW", "zh-CN", "en" }));

    [Fact]
    public void Traditional_Chinese_alone_does_not_pick_simplified_chinese()
        => Assert.Equal("en", UiLanguage.Resolve(null, new[] { "zh-TW", "en-US" }));

    [Fact]
    public void First_start_follows_the_device_language()
        => Assert.Equal("de", UiLanguage.Resolve(null, German));

    [Fact]
    public void First_start_in_english_is_english()
        => Assert.Equal("en", UiLanguage.Resolve(null, new[] { "en-US" }));

    [Fact]
    public void Device_preference_order_wins_over_later_entries()
        => Assert.Equal("fr", UiLanguage.Resolve(null, new[] { "fr-CA", "de", "en" }));

    [Fact]
    public void Unsupported_languages_are_skipped_in_preference_order()
        => Assert.Equal("pl", UiLanguage.Resolve(null, new[] { "ja-JP", "nb", "pl-PL", "en" }));

    [Fact]
    public void Language_only_match_is_used_when_the_region_is_unknown()
        => Assert.Equal("pt", UiLanguage.Resolve(null, new[] { "pt-BR" }));

    [Theory]
    [InlineData("ja-JP", "ko-KR")]
    [InlineData]
    public void No_supported_device_language_gives_english_not_german(params string[] device)
        => Assert.Equal("en", UiLanguage.Resolve(null, device));

    [Fact]
    public void Missing_device_languages_give_english()
        => Assert.Equal(UiLanguage.Fallback, UiLanguage.Resolve(null, null));

    [Theory]
    [InlineData("de", "de")]
    [InlineData("en", "en")]
    [InlineData("fr", "fr")]
    [InlineData("en-GB", "en")]
    public void Stored_choice_wins_over_device_and_prior_use(string stored, string expected)
    {
        Assert.Equal(expected, UiLanguage.Resolve(stored, new[] { "ru-RU", "pl" }));
        Assert.Equal(expected, UiLanguage.Resolve(stored, new[] { "ru-RU" }, hasPriorUse: true));
    }

    [Fact]
    public void Stored_german_stays_german_on_an_english_device()
        => Assert.Equal("de", UiLanguage.Resolve("de", new[] { "en-US" }, hasPriorUse: true));

    [Fact]
    public void Existing_user_without_a_stored_choice_keeps_german()
        => Assert.Equal("de", UiLanguage.Resolve(null, new[] { "en-US" }, hasPriorUse: true));

    [Fact]
    public void Unusable_stored_value_counts_as_no_choice()
    {
        Assert.Equal("en", UiLanguage.Resolve("xx", new[] { "en-US" }));
        Assert.Equal("de", UiLanguage.Resolve("xx", new[] { "en-US" }, hasPriorUse: true));
    }

    // A language the start-up detected (device, or the language an app prescribed to an auth page in the
    // system browser) is no choice of the user: the next start follows the device again. Only a pick in
    // the language popup pins the language. iPhone 2026-12-04: Safari stayed English after the phone was
    // switched to Chinese, because the first visit had stored its detected English like a manual choice.
    [Theory]
    [InlineData("zh-Hans-CN")]
    [InlineData("zh-Hans")]
    [InlineData("zh-CN")]
    public void A_detected_language_follows_a_later_device_change(string device)
    {
        var decision = UiLanguage.Decide("en", new[] { device, "en-US" }, hasPriorUse: true, storedFollowsDevice: true);
        Assert.Equal(new UiLanguageDecision("zh", UiLanguageSource.Device), decision);
    }

    [Fact]
    public void A_detected_language_is_kept_when_the_device_has_no_supported_language()
        => Assert.Equal(new UiLanguageDecision("fr", UiLanguageSource.Device),
            UiLanguage.Decide("fr", new[] { "ja-JP" }, storedFollowsDevice: true));

    [Fact]
    public void A_detected_language_does_not_fall_back_to_the_legacy_german()
        => Assert.Equal("en", UiLanguage.Resolve("en", new[] { "en-US" }, hasPriorUse: true, storedFollowsDevice: true));

    [Fact]
    public void A_chosen_language_still_wins_over_the_device()
        => Assert.Equal(new UiLanguageDecision("de", UiLanguageSource.Chosen),
            UiLanguage.Decide("de", new[] { "zh-Hans-CN" }, hasPriorUse: true));

    [Theory]
    [InlineData(null, null, false, UiLanguageSource.Fallback)]
    [InlineData(null, "de-DE", false, UiLanguageSource.Device)]
    [InlineData(null, "en-US", true, UiLanguageSource.LegacyDefault)]
    [InlineData("fr", "de-DE", false, UiLanguageSource.Chosen)]
    public void Every_decision_names_where_it_came_from(string? stored, string? device, bool hasPriorUse, UiLanguageSource source)
        => Assert.Equal(source, UiLanguage.Decide(stored, device is null ? null : new[] { device }, hasPriorUse).Source);

    [Fact]
    public void A_prescribed_language_is_no_choice_of_the_user()
    {
        var decision = UiLanguage.Decide("de", new[] { "de-DE" }, prescribed: "zh-Hans");
        Assert.Equal(new UiLanguageDecision("zh", UiLanguageSource.Prescribed), decision);
        Assert.True(decision.FollowsDevice);
    }

    [Theory]
    [InlineData(UiLanguageSource.Prescribed, true)]
    [InlineData(UiLanguageSource.Device, true)]
    [InlineData(UiLanguageSource.Fallback, true)]
    [InlineData(UiLanguageSource.Chosen, false)]
    [InlineData(UiLanguageSource.LegacyDefault, false)]
    public void Only_detected_languages_follow_the_device(UiLanguageSource source, bool follows)
        => Assert.Equal(follows, new UiLanguageDecision("en", source).FollowsDevice);

    [Fact]
    public void Registry_has_unique_codes_and_english_first()
    {
        var codes = UiLanguage.All.Select(l => l.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.Equal(UiLanguage.Fallback, codes[0]);
        Assert.Contains(UiLanguage.LegacyDefault, codes);
        Assert.All(UiLanguage.All, l => Assert.False(string.IsNullOrWhiteSpace(l.Name) || string.IsNullOrWhiteSpace(l.Flag)));
    }

    [Fact]
    public void Chinese_is_the_last_picker_entry()
    {
        Assert.Equal("zh", UiLanguage.All[^1].Code);
        Assert.Equal("ru", UiLanguage.All[^2].Code);
    }

    [Fact]
    public void Registry_is_the_shared_language_list_with_display_data_added()
    {
        // One list of language codes (StudyLife.Shared.SupportedLanguages, also what the server
        // validates against); UiLanguage only adds flag and native name, same codes, same order.
        Assert.Equal(SupportedLanguages.Codes, UiLanguage.All.Select(l => l.Code).ToList());
        Assert.Equal(SupportedLanguages.Fallback, UiLanguage.Fallback);
        Assert.Equal(SupportedLanguages.LegacyDefault, UiLanguage.LegacyDefault);
    }

    [Fact]
    public void A_prescribed_language_wins_over_everything()
        => Assert.Equal("en", UiLanguage.Resolve("de", German, hasPriorUse: true, prescribed: "en-US"));

    [Fact]
    public void The_native_shell_follows_the_system_language_for_the_app()
        => Assert.Equal("de", UiLanguage.FromSystem(new[] { "de-AT", "en" }));

    [Fact]
    public void An_unsupported_system_language_gives_english()
        => Assert.Equal("en", UiLanguage.FromSystem(new[] { "ja-JP" }));

    [Fact]
    public void No_change_while_the_system_language_still_matches()
        => Assert.Null(UiLanguage.SystemLanguageChange("en", new[] { "en-GB" }));

    [Fact]
    public void A_new_system_language_for_the_app_is_reported_as_a_change()
        => Assert.Equal("de", UiLanguage.SystemLanguageChange("en", new[] { "de-DE" }));

    [Fact]
    public void Registry_matches_the_language_files_of_every_i18n_table()
    {
        var dir = FindI18nDirectory();
        var registry = UiLanguage.All.Select(l => l.Code).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var byTable = Directory.GetFiles(dir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Select(name => (Table: name[..name.LastIndexOf('.')], Lang: name[(name.LastIndexOf('.') + 1)..]))
            .GroupBy(x => x.Table)
            .ToList();

        Assert.NotEmpty(byTable);
        foreach (var table in byTable)
        {
            var languages = table.Select(x => x.Lang).OrderBy(c => c, StringComparer.Ordinal).ToList();
            Assert.True(registry.SequenceEqual(languages),
                $"{table.Key}: files {string.Join(",", languages)} differ from the registry {string.Join(",", registry)}");
        }
    }

    private static string FindI18nDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "StudyLife.Client", "i18ntext");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("src/StudyLife.Client/i18ntext not found above " + AppContext.BaseDirectory);
    }
}
