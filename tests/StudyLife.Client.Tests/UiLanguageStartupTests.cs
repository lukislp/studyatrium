// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.JSInterop;
using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

public class UiLanguageStartupTests
{
    /// <summary>A web view with a fixed explicit choice and navigator.languages. Any other write to
    /// localStorage fails the test: the start-up itself must store nothing but a pick.</summary>
    private sealed class FakeWebView(string? choice, string? languages, bool languagesThrow = false, string? libraryCache = null) : IJSRuntime
    {
        /// <summary>The explicit choice as stored (starts as given, changed by RememberChoiceAsync).</summary>
        public string? Choice { get; private set; } = choice;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "localStorage.setItem" && args is [UiLanguageStartup.ChoiceKey, string value])
            {
                Choice = value;
                return ValueTask.FromResult(default(TValue)!);
            }
            object? answer = identifier switch
            {
                "localStorage.getItem" when args is [UiLanguageStartup.ChoiceKey] => Choice,
                // What the I18nText library cached: the rule must never read it.
                "localStorage.getItem" when args is [UiLanguageStartup.StorageKey] => libraryCache,
                "navigator.languages.join" when languagesThrow => throw new JSException("not available"),
                "navigator.languages.join" when args is [","] => languages,
                _ => throw new InvalidOperationException("unexpected JS call " + identifier),
            };
            return ValueTask.FromResult((TValue)answer!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);
    }

    private static async Task<(string Language, List<string> Told)> RunAsync(FakeWebView js, string? prescribed = null)
    {
        var told = new List<string>();
        var language = await UiLanguageStartup.ApplyAsync(js, l => { told.Add(l); return Task.CompletedTask; }, prescribed);
        return (language, told);
    }

    [Fact]
    public async Task No_pick_follows_an_english_device_and_stores_nothing()
    {
        var js = new FakeWebView(null, "en-US,en");
        var (language, told) = await RunAsync(js);
        Assert.Equal("en", language);
        Assert.Equal(new[] { "en" }, told);
        Assert.Null(js.Choice);
    }

    [Fact]
    public async Task No_pick_follows_a_german_device()
    {
        var (language, _) = await RunAsync(new(null, "de-DE,de,en"));
        Assert.Equal("de", language);
    }

    [Theory]
    [InlineData("zh-Hans-CN")]
    [InlineData("zh-Hans")]
    [InlineData("zh-CN")]
    public async Task No_pick_follows_a_chinese_device(string device)
    {
        var (language, _) = await RunAsync(new(null, device + ",en-US"));
        Assert.Equal("zh", language);
    }

    [Fact]
    public async Task Unsupported_device_languages_fall_back_to_english()
    {
        var (language, told) = await RunAsync(new(null, "ja-JP,ko-KR"));
        Assert.Equal("en", language);
        Assert.Equal(new[] { "en" }, told);
    }

    [Fact]
    public async Task An_explicit_pick_wins_over_the_device_and_is_not_rewritten()
    {
        var js = new FakeWebView("de", "en-US");
        var (language, told) = await RunAsync(js);
        Assert.Equal("de", language);
        Assert.Equal(new[] { "de" }, told);
        Assert.Equal("de", js.Choice);
    }

    [Fact]
    public async Task A_language_the_library_cached_without_a_pick_follows_the_device()
    {
        // Older versions stored the detected language like a pick, and the library still caches every
        // language it shows: neither counts as a choice. iPhone Safari with a cached "de" on an English phone.
        var (language, _) = await RunAsync(new(null, "en-US", libraryCache: "de"));
        Assert.Equal("en", language);
    }

    [Fact]
    public async Task A_device_language_change_is_followed_on_the_next_start()
    {
        var first = await RunAsync(new(null, "en-US", libraryCache: "en"));
        var second = await RunAsync(new(null, "zh-Hans-CN", libraryCache: first.Language));
        Assert.Equal("en", first.Language);
        Assert.Equal("zh", second.Language);
    }

    [Fact]
    public async Task A_pick_in_the_popup_is_stored_and_pins_the_language_against_a_device_change()
    {
        var js = new FakeWebView(null, "en-US");
        await UiLanguageStartup.RememberChoiceAsync(js, "de");
        Assert.Equal("de", js.Choice);

        var switched = new FakeWebView(js.Choice, "zh-CN");
        var (language, _) = await RunAsync(switched);
        Assert.Equal("de", language);
    }

    [Fact]
    public async Task Region_tag_in_the_choice_counts_as_its_language()
    {
        var (language, _) = await RunAsync(new("en-GB", "de"));
        Assert.Equal("en", language);
    }

    [Fact]
    public async Task Web_view_without_navigator_languages_gives_english()
    {
        var (language, _) = await RunAsync(new(null, null, languagesThrow: true));
        Assert.Equal("en", language);
    }

    [Fact]
    public async Task A_prescribed_language_wins_over_the_pick_and_the_device_and_is_not_stored()
    {
        var js = new FakeWebView("de", "de-DE");
        var (language, told) = await RunAsync(js, prescribed: "en");
        Assert.Equal("en", language);
        Assert.Equal(new[] { "en" }, told);
        Assert.Equal("de", js.Choice);
    }

    [Fact]
    public async Task An_unsupported_prescribed_language_falls_through_to_the_normal_rule()
    {
        var (language, _) = await RunAsync(new("fr", "en"), prescribed: "ja");
        Assert.Equal("fr", language);
    }

    [Theory]
    [InlineData("fr", "fr", null)]
    [InlineData("pt-BR", "pt", null)]
    [InlineData("", "de", "de-DE,en")]
    [InlineData(null, "en", "xx")]
    public async Task The_current_code_is_never_empty(string? library, string expected, string? device)
    {
        var js = new FakeWebView(null, device);
        var code = await UiLanguageStartup.GetCurrentCodeAsync(js, () => Task.FromResult(library!));
        Assert.Equal(expected, code);
    }

    [Fact]
    public async Task The_current_code_falls_back_to_the_explicit_choice_when_the_library_is_empty()
    {
        var code = await UiLanguageStartup.GetCurrentCodeAsync(new FakeWebView("sv", "en"), () => Task.FromResult(""));
        Assert.Equal("sv", code);
    }

    [Fact]
    public async Task The_current_code_follows_the_device_when_nothing_was_picked_and_the_library_is_empty()
    {
        var code = await UiLanguageStartup.GetCurrentCodeAsync(new FakeWebView(null, "zh-CN", libraryCache: "en"), () => Task.FromResult(""));
        Assert.Equal("zh", code);
    }
}
