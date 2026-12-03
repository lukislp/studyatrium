// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Services;

/// <summary>
/// The pure index math of a "roving tabindex" widget (the ARIA tabs pattern): which item gets the
/// focus when a navigation key is pressed. It knows nothing about the DOM; Shared/Tabs.razor
/// reports the key and the current index and moves the focus to the answer. Horizontal widgets
/// use Left/Right, Up/Down is accepted as well (a screen reader user in browse mode expects it),
/// and the movement wraps around at both ends, as the ARIA Authoring Practices describe.
/// </summary>
public static class RovingFocus
{
    /// <summary>Whether <paramref name="key"/> (KeyboardEvent.key) is a key the widget handles.
    /// The collocated JS uses the same list to stop the browser from also scrolling the page.</summary>
    public static bool IsNavigationKey(string? key) =>
        key is "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End";

    /// <summary>The index that gets the focus, or null when the key is not a navigation key or there
    /// is nothing to move to. <paramref name="current"/> may be -1 (nothing focused yet).</summary>
    public static int? Target(string? key, int current, int count)
    {
        if (count <= 0) return null;
        return key switch
        {
            "ArrowRight" or "ArrowDown" => current < 0 ? 0 : (current + 1) % count,
            "ArrowLeft" or "ArrowUp" => current <= 0 ? count - 1 : current - 1,
            "Home" => 0,
            "End" => count - 1,
            _ => null,
        };
    }
}
