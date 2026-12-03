// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.JSInterop;

namespace StudyLife.Client.Services;

/// <summary>
/// The in-app text size choice (Setup > Appearance). <see cref="System"/> is the default and means "no
/// override": the page follows the system text size (the browser's default font size, or on a native
/// shell the size the shell reports through <c>setSystemTextScale</c>). The other values override it.
/// </summary>
public enum TextSize
{
    System,
    Small,
    Medium,
    Large,
    ExtraLarge,
    ExtraExtraLarge,
}

/// <summary>
/// The text size option model: the mapping between the enum, the <c>data-text-size</c> attribute value
/// on <c>&lt;html&gt;</c> (and the localStorage value) and the scale factor of that attribute's CSS rule.
/// Pure, so the contract lives in one tested place. The CSS side is
/// <c>:root[data-text-size="..."] { --text-scale: ... }</c> in base.css (a test keeps the two in step);
/// the JS side is wwwroot/js/text-size.js (<c>applyTextSize</c>, <c>setSystemTextScale</c>).
/// </summary>
public static class TextSizes
{
    /// <summary>The localStorage key the choice is kept under (per device, not per account).</summary>
    public const string StorageKey = "studylife-text-size";

    /// <summary>The attribute set on <c>&lt;html&gt;</c> while an override is active.</summary>
    public const string Attribute = "data-text-size";

    /// <summary>The value meaning "no override". It is never written as an attribute value.</summary>
    public const string SystemKey = "system";

    /// <summary>All options in the order the control lists them.</summary>
    public static IReadOnlyList<TextSize> All { get; } = Enum.GetValues<TextSize>();

    /// <summary>True for every option that overrides the system size.</summary>
    public static bool IsOverride(TextSize size) => size != TextSize.System;

    /// <summary>The attribute / storage value of <paramref name="size"/> ("system" for the default).</summary>
    public static string ToKey(TextSize size) => size switch
    {
        TextSize.Small => "s",
        TextSize.Medium => "m",
        TextSize.Large => "l",
        TextSize.ExtraLarge => "xl",
        TextSize.ExtraExtraLarge => "xxl",
        _ => SystemKey,
    };

    /// <summary>
    /// Reads an attribute / storage value. Anything unknown, empty or null falls back to
    /// <see cref="TextSize.System"/>, so a stale or hand-edited value can never break the page.
    /// </summary>
    public static TextSize FromKey(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "s" => TextSize.Small,
        "m" => TextSize.Medium,
        "l" => TextSize.Large,
        "xl" => TextSize.ExtraLarge,
        "xxl" => TextSize.ExtraExtraLarge,
        _ => TextSize.System,
    };

    /// <summary>
    /// The factor an override multiplies the base font size with (Medium is today's size, 1).
    /// <see cref="TextSize.System"/> has no factor of its own and returns 1; the real system factor is
    /// <c>--text-scale-system</c> (1 in a browser, where the browser's own font size already applies).
    /// </summary>
    public static double ScaleFactor(TextSize size) => size switch
    {
        TextSize.Small => 0.9,
        TextSize.Medium => 1.0,
        TextSize.Large => 1.2,
        TextSize.ExtraLarge => 1.5,
        TextSize.ExtraExtraLarge => 2.0,
        _ => 1.0,
    };
}

/// <summary>
/// The Blazor side of the text size interop. Uses plain <see cref="IJSRuntime"/> calls to the functions of
/// js/text-size.js, with no service to register, so the native app shell can share the Setup control and only
/// has to provide that script (see docs/ARCHITECTURE.md, "Text size"). Every call tolerates a missing script
/// (an old cached copy, a host that does not load it): the choice then simply has no effect.
/// </summary>
public static class TextSizeInterop
{
    /// <summary>The stored choice of this device (System when nothing is stored or storage is blocked).</summary>
    public static async Task<TextSize> GetAsync(IJSRuntime js)
    {
        try { return TextSizes.FromKey(await js.InvokeAsync<string?>("getTextSize")); }
        catch (Exception e) when (e is JSException or InvalidOperationException) { return TextSize.System; }
    }

    /// <summary>Applies <paramref name="size"/> to the page at once and stores it ("system" removes both).</summary>
    public static async Task SetAsync(IJSRuntime js, TextSize size)
    {
        try { await js.InvokeVoidAsync("applyTextSize", TextSizes.ToKey(size)); }
        catch (Exception e) when (e is JSException or InvalidOperationException) { /* script missing: no effect */ }
    }
}
