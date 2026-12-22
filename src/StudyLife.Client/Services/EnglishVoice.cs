// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.JSInterop;

namespace StudyLife.Client.Services;

/// <summary>Which English voice the "read aloud" feature uses when the UI language is English.</summary>
public enum EnglishVoice
{
    /// <summary>American English (the default).</summary>
    Us,
    /// <summary>British English.</summary>
    British,
}

/// <summary>
/// The English voice option model: the mapping between the choice, its stored key and the language tag
/// sent to <c>GET /api/notes/{id}/tts</c> (and used as the browser-voice locale). Pure, so the contract
/// lives in one tested place. The server maps <c>en-GB</c> to its British voice and any other English
/// request to the American one (see docs/TTS-VOICES.md); no other language has a variant.
/// </summary>
public static class EnglishVoices
{
    /// <summary>The localStorage key the choice is kept under (per device, like the text size).</summary>
    public const string StorageKey = "studylife-english-voice";

    /// <summary>The language tag of the British variant.</summary>
    public const string BritishTag = "en-GB";

    /// <summary>Both options in the order the control lists them.</summary>
    public static IReadOnlyList<EnglishVoice> All { get; } = Enum.GetValues<EnglishVoice>();

    /// <summary>True when the choice applies at all: only an English UI language has voice variants.</summary>
    public static bool Applies(string? uiLanguage) => uiLanguage == "en";

    public static string ToKey(EnglishVoice voice) => voice == EnglishVoice.British ? "gb" : "us";

    /// <summary>Anything unknown, empty or null is the default (US), so a stale value never breaks reading.</summary>
    public static EnglishVoice FromKey(string? key) =>
        key?.Trim().ToLowerInvariant() == "gb" ? EnglishVoice.British : EnglishVoice.Us;

    /// <summary>
    /// The language tag to request a voice for: <c>en-GB</c> when the UI language is English and the
    /// British voice is chosen, otherwise the UI language code unchanged.
    /// </summary>
    public static string RequestLanguage(string uiLanguage, EnglishVoice voice) =>
        Applies(uiLanguage) && voice == EnglishVoice.British ? BritishTag : uiLanguage;
}

/// <summary>Reads and writes the choice in localStorage. Every call tolerates blocked storage.</summary>
public static class EnglishVoiceInterop
{
    public static async Task<EnglishVoice> GetAsync(IJSRuntime js)
    {
        try { return EnglishVoices.FromKey(await js.InvokeAsync<string?>("localStorage.getItem", EnglishVoices.StorageKey)); }
        catch (Exception e) when (e is JSException or InvalidOperationException) { return EnglishVoice.Us; }
    }

    public static async Task SetAsync(IJSRuntime js, EnglishVoice voice)
    {
        try
        {
            if (voice == EnglishVoice.Us) await js.InvokeVoidAsync("localStorage.removeItem", EnglishVoices.StorageKey);
            else await js.InvokeVoidAsync("localStorage.setItem", EnglishVoices.StorageKey, EnglishVoices.ToKey(voice));
        }
        catch (Exception e) when (e is JSException or InvalidOperationException) { /* storage blocked: not saved */ }
    }
}
