// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Collocated JS isolation module for Tabs.razor (index.html stays untouched). The keys themselves are
// handled in C# (Services/RovingFocus.cs). A Blazor handler cannot cancel the browser's default action
// for only some keys, so this one listener does that: Home/End (and the arrows, when the page can scroll
// sideways) must move the focus between the tabs and not also scroll the page. Unmodified keys only:
// Ctrl/Alt/Meta/Shift combinations stay with the browser.

const KEYS = new Set(['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End']);

export function keepPageStill(tablist) {
    if (!tablist) return;
    tablist.addEventListener('keydown', e => {
        if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
        if (KEYS.has(e.key) && e.target && e.target.closest('[role="tab"]')) e.preventDefault();
    });
}
