// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.JSInterop;

namespace StudyLife.Client.Services;

/// <summary>
/// Start-up wiring of <see cref="UiLanguage"/>: reads the explicit choice and the device languages
/// from the web view, asks the rule and tells the library the answer. Only a pick in the language
/// popup is persisted (<see cref="RememberChoiceAsync"/>); a language the rule detected is not, so the
/// next start decides from the device again. Shared by the browser client (Program.cs) and the
/// native app shell, so both decide identically. Uses only JS identifiers that exist in every web
/// view, hence no function in interop.js that the native app would have to mirror.
/// </summary>
public static class UiLanguageStartup
{
    /// <summary>The key the I18nText library persists the current language under. Only the library's
    /// own cache: it is written for every language shown, picked or not, so the rule never reads it.</summary>
    public const string StorageKey = "Toolbelt.Blazor.I18nText.CurrentLanguage";

    /// <summary>The language the user explicitly picked in the language popup. Absent means "follow the
    /// device". Values written by older versions live under <see cref="StorageKey"/> only and cannot be
    /// told from a detected language, so they count as no choice.</summary>
    public const string ChoiceKey = "studylife-language-choice";

    /// <summary>
    /// Decides the language of this start, tells the library and returns it. <paramref name="setLanguage"/>
    /// is <c>I18nText.SetCurrentLanguageAsync</c>; <paramref name="prescribed"/> is the language the host
    /// prescribes (see <see cref="UiLanguage.Resolve"/>). Stores nothing.
    /// </summary>
    public static async Task<string> ApplyAsync(IJSRuntime js, Func<string, Task> setLanguage, string? prescribed = null)
    {
        var chosen = await TryAsync<string?>(js, "localStorage.getItem", ChoiceKey);
        var language = UiLanguage.Resolve(chosen, await GetDeviceLanguagesAsync(js), prescribed);
        // Always told to the library: its own current language is not necessarily initialised (in the
        // native app shell it stayed empty, so GetCurrentLanguageAsync returned "" and read aloud sent
        // ?lang=). The library returns early when it already shows this language, so the call is free then.
        await setLanguage(language);
        return language;
    }

    /// <summary>Stores a language the user picked in the language popup: the only thing that pins the
    /// language against the device from then on.</summary>
    public static async Task RememberChoiceAsync(IJSRuntime js, string language)
    {
        try { await js.InvokeVoidAsync("localStorage.setItem", ChoiceKey, language); }
        catch { /* storage not available: this session still shows the language */ }
    }

    /// <summary>
    /// The current UI language as a <see cref="StudyLife.Shared.SupportedLanguages"/> code, never empty:
    /// what the library reports, else the explicit choice, else the device languages, else English.
    /// For every consumer that sends the language to the server or to a speech engine; the library
    /// alone can report an empty string in a host that never set it.
    /// <paramref name="getLibraryLanguage"/> is <c>I18nText.GetCurrentLanguageAsync</c>.
    /// </summary>
    public static async Task<string> GetCurrentCodeAsync(IJSRuntime js, Func<Task<string>> getLibraryLanguage)
    {
        string? reported = null;
        try { reported = await getLibraryLanguage(); }
        catch { /* fall through to the explicit choice */ }
        if (UiLanguage.Match(reported) is { } known) return known;
        var chosen = await TryAsync<string?>(js, "localStorage.getItem", ChoiceKey);
        return UiLanguage.Resolve(chosen, await GetDeviceLanguagesAsync(js));
    }

    /// <summary>The device or browser languages in preference order: <c>navigator.languages</c>,
    /// which in the native app is the list of system languages the web view reports. The JS
    /// interop binds <c>join</c> to its parent array, like <c>localStorage.getItem</c> above.
    /// A web view without the property yields an empty list and so the English fallback.</summary>
    internal static async Task<string[]> GetDeviceLanguagesAsync(IJSRuntime js)
    {
        var list = await TryAsync<string?>(js, "navigator.languages.join", ",");
        return (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static async Task<T?> TryAsync<T>(IJSRuntime js, string identifier, params object?[] args)
    {
        try { return await js.InvokeAsync<T>(identifier, args); }
        catch { return default; }
    }
}
