// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.JSInterop;

namespace StudyLife.Client.Services;

/// <summary>
/// Tells TelemetryService which of the contract's fixed platform enumeration (web/ios/android/
/// windows/maccatalyst) this running client is - same additive-hook pattern as INativeHealthData/
/// INativePush: the browser registers <see cref="BrowserClientPlatform"/> ("web"), the native
/// app shell (separate studylife-app repo) registers its own implementation returning the real
/// OS, exactly like it already overrides INativeAppAuth/INativeHealthData/INativePush.
/// </summary>
public interface IClientPlatform
{
    string Name { get; }

    /// <summary>
    /// Display version of the native app shell (e.g. "1.9.5"), null in the browser and in app
    /// builds that do not report it. The compiled-in client carries no release stamp of its own
    /// there, so this is the version that identifies the build (About section in Setup).
    /// Default so the browser registration and older shells keep working.
    /// </summary>
    string? AppVersion => null;

    /// <summary>
    /// The THIRD-PARTY-NOTICES.md that ships inside the native app bundle, or null when this
    /// platform has none (the browser, older shells): the About section then falls back to the
    /// notices the server publishes. Default for the same reason as <see cref="AppVersion"/>.
    /// </summary>
    Task<string?> ReadBundledNoticesAsync() => Task.FromResult<string?>(null);

    /// <summary>
    /// True when the UI language comes from the operating system's language setting for this app
    /// (iOS/iPadOS/macOS: Settings, StudyAtrium, Language; Android 13+: per-app language; Windows: the
    /// system language). The shared UI then shows no language picker but a hint with
    /// <see cref="OpenLanguageSettingsAsync"/> instead - this flag is the one place that decides it.
    /// False in the browser, where the picker stays. Default so older shells keep the picker.
    /// </summary>
    bool LanguageFromSystem => false;

    /// <summary>Opens the operating system's language setting for this app (or its settings page
    /// where the system has no per-app language page). Only used when <see cref="LanguageFromSystem"/>.</summary>
    Task OpenLanguageSettingsAsync() => Task.CompletedTask;

    /// <summary>
    /// Whether Setup offers the developer-oriented integration cards: the add-on registration slot
    /// (studylife-developers) and the marketplace browser, which reads a remote add-on catalogue.
    /// True in the browser. The Apple store shells return false: they must not present a plug-in
    /// store or load remote catalogue content that can change after review. Default so the
    /// browser registration and older shells keep the cards.
    /// </summary>
    bool ShowsDeveloperIntegrations => true;

    /// <summary>
    /// True when the text size is the operating system's alone (the iOS and Android app shells: Dynamic
    /// Type and the system font size). Setup then shows no text size picker, and the shell ignores and
    /// clears a stored in-app choice itself (<c>applyTextSize('system')</c>), so only one mechanism sets
    /// the size. False in the browser, where the picker stays. Default so older shells keep the picker.
    /// </summary>
    bool TextSizeFromSystem => false;

    /// <summary>
    /// True where a chart's summary sentence must be part of its data table's caption instead of a
    /// separate hidden figcaption (ChartFigure decides the markup from this one flag). TalkBack
    /// (Android) does not reach the table cells as soon as a second hidden text element sits next to
    /// the hidden table, but reads them when the summary lives in the table's caption. VoiceOver (Apple)
    /// reads the separate figcaption today and must keep doing so, so this is true everywhere but on
    /// Apple platforms: the browser on any user agent that is not iPhone, iPad, iPod or Mac
    /// (<see cref="BrowserClientPlatform"/>; Chrome's "Desktop site" on an Android tablet sends a Linux
    /// desktop user agent without "Android", which is why Android is not detected by name), and the
    /// native shells, which decide for themselves. VoiceOver output is unchanged.
    /// Default false so older shells keep the markup they have.
    /// </summary>
    bool ChartSummaryInTableCaption => false;
}

/// <summary>Default registration in the browser client (Program.cs).</summary>
public sealed class BrowserClientPlatform : IClientPlatform
{
    private readonly IJSRuntime? _js;
    private bool? _summaryInCaption;

    /// <summary>For tests and prerendering: no browser to ask, so the Apple-safe markup (false).</summary>
    public BrowserClientPlatform() { }

    /// <summary>In the browser the runtime is the in-process one, which reads the user agent synchronously.</summary>
    public BrowserClientPlatform(IJSRuntime js) => _js = js;

    public string Name => "web";

    /// <summary>True on every user agent except Apple's (see <see cref="IsApple"/>), so TalkBack reaches the
    /// table cells also when Chrome on an Android tablet runs with "Desktop site" and sends a Linux desktop
    /// user agent without "Android". Apple platforms keep the separate figcaption: VoiceOver is unchanged.
    /// Read once through <c>getUserAgent</c> (interop.js); a user agent that cannot be read (null, an
    /// exception, no in-process JS runtime) means unknown, i.e. false, the markup Apple has.</summary>
    public bool ChartSummaryInTableCaption => _summaryInCaption ??= UsesSummaryInCaption(ReadUserAgent());

    /// <summary>The rule for a known user agent: everything but Apple. An unreadable (null or empty) user agent
    /// is unknown and keeps the old markup.</summary>
    public static bool UsesSummaryInCaption(string? userAgent) =>
        !string.IsNullOrEmpty(userAgent) && !IsApple(userAgent);

    /// <summary>iPhone, iPad, iPod and Mac. iPadOS Safari reports a Macintosh user agent, so that counts as Apple.</summary>
    public static bool IsApple(string? userAgent) =>
        userAgent is not null
        && (userAgent.Contains("iPhone", StringComparison.Ordinal)
            || userAgent.Contains("iPad", StringComparison.Ordinal)
            || userAgent.Contains("iPod", StringComparison.Ordinal)
            || userAgent.Contains("Macintosh", StringComparison.Ordinal)
            || userAgent.Contains("Mac OS X", StringComparison.Ordinal));

    private string? ReadUserAgent()
    {
        try { return (_js as IJSInProcessRuntime)?.Invoke<string>("getUserAgent"); }
        catch { return null; }
    }
}
