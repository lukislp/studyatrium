// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.JSInterop;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The English voice option of "read aloud": which language tag the client asks the server for.</summary>
public class EnglishVoiceModelTests
{
    [Theory]
    [InlineData("en", EnglishVoice.British, "en-GB")]
    [InlineData("en", EnglishVoice.Us, "en")]
    public void English_ui_asks_for_the_chosen_voice(string ui, EnglishVoice voice, string expected) =>
        Assert.Equal(expected, EnglishVoices.RequestLanguage(ui, voice));

    [Fact]
    public void Every_other_language_ignores_the_choice()
    {
        foreach (var code in SupportedLanguages.Codes.Where(c => c != "en"))
        {
            Assert.False(EnglishVoices.Applies(code));
            Assert.Equal(code, EnglishVoices.RequestLanguage(code, EnglishVoice.British));
            Assert.Equal(code, EnglishVoices.RequestLanguage(code, EnglishVoice.Us));
        }
        Assert.True(EnglishVoices.Applies("en"));
    }

    [Fact]
    public void The_default_is_us_and_unknown_stored_values_fall_back_to_it()
    {
        Assert.Equal(EnglishVoice.Us, default(EnglishVoice));
        Assert.Equal(EnglishVoice.Us, EnglishVoices.FromKey(null));
        Assert.Equal(EnglishVoice.Us, EnglishVoices.FromKey(""));
        Assert.Equal(EnglishVoice.Us, EnglishVoices.FromKey("french"));
    }

    [Fact]
    public void Keys_round_trip()
    {
        foreach (var voice in EnglishVoices.All)
            Assert.Equal(voice, EnglishVoices.FromKey(EnglishVoices.ToKey(voice)));
        Assert.Equal(EnglishVoice.British, EnglishVoices.FromKey(" GB "));
    }

    [Fact]
    public void The_british_tag_is_the_one_the_server_maps_to_its_british_voice() =>
        Assert.Equal("en-gb", EnglishVoices.BritishTag.ToLowerInvariant());
}

public class EnglishVoiceInteropTests : BunitContext
{
    [Fact]
    public async Task British_is_stored_and_read_back_and_us_clears_the_entry()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.SetupVoid("localStorage.setItem", EnglishVoices.StorageKey, "gb").SetVoidResult();
        JSInterop.SetupVoid("localStorage.removeItem", EnglishVoices.StorageKey).SetVoidResult();
        JSInterop.Setup<string?>("localStorage.getItem", EnglishVoices.StorageKey).SetResult("gb");
        var js = JSInterop.JSRuntime;

        await EnglishVoiceInterop.SetAsync(js, EnglishVoice.British);
        await EnglishVoiceInterop.SetAsync(js, EnglishVoice.Us);

        Assert.Equal(EnglishVoice.British, await EnglishVoiceInterop.GetAsync(js));
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "localStorage.setItem");
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "localStorage.removeItem");
    }

    [Fact]
    public async Task Blocked_storage_means_the_default_and_never_throws()
    {
        JSInterop.Setup<string?>("localStorage.getItem", EnglishVoices.StorageKey).SetException(new JSException("denied"));
        JSInterop.SetupVoid("localStorage.setItem", _ => true).SetException(new JSException("denied"));
        var js = JSInterop.JSRuntime;

        Assert.Equal(EnglishVoice.Us, await EnglishVoiceInterop.GetAsync(js));
        await EnglishVoiceInterop.SetAsync(js, EnglishVoice.British);
    }
}
