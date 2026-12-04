// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Text size (Larger Text / WCAG 1.4.4). A classic script loaded in <head>, BEFORE the stylesheets, so the
// stored choice is on <html> before the first paint (no flash of the default size). Kept out of interop.js
// for that reason; it has no dependency on Blazor. The option model is Services/TextSize.cs.
//
// CONTRACT (what a host such as the native app shell relies on; see docs/ARCHITECTURE.md, "Text size"):
//
//   Attribute   <html data-text-size="s|m|l|xl|xxl">   an in-app override. Absent = "System".
//   Variables   --text-scale-system   number, default 1. The text size of the system. A browser leaves it at 1
//                                     (its own default font size already scales the root, because the root
//                                     size in base.css is a percentage). A native shell sets it with
//                                     setSystemTextScale (iOS: Dynamic Type, relative to the "Large" category).
//               --text-scale          number, derived in base.css: the attribute's factor, else the system one.
//                                     The root font size is  93.75% * --text-scale  (15px at a 16px default).
//   Functions   applyTextSize(key)        key = "s"|"m"|"l"|"xl"|"xxl"|"system". Sets or removes the attribute and
//                                         stores the key under "studylife-text-size" in localStorage.
//               getTextSize()             the stored key, "system" when nothing valid is stored.
//               setSystemTextScale(f)     f = a positive number (1 = default), clamped to MIN_SYSTEM_SCALE .. MAX_SYSTEM_SCALE
//                                         (0.75 .. 2, i.e. 200 %, the widest the layouts are built for); anything else
//                                         resets it. NOT stored: the shell reports it at every start.
//
// Everything is guarded: blocked storage or an unknown value never throws and never breaks the page.
(function () {
    'use strict';

    var KEY = 'studylife-text-size';
    var ATTRIBUTE = 'data-text-size';
    var SYSTEM_VARIABLE = '--text-scale-system';
    // The system text scale is clamped to this range: 2 = 200 %, the largest size every page is built to reflow at
    // (the in-app "xxl" is the same factor). A host asking for more gets exactly this.
    var MIN_SYSTEM_SCALE = 0.75;
    var MAX_SYSTEM_SCALE = 2;
    var OVERRIDES = ['s', 'm', 'l', 'xl', 'xxl'];
    var root = document.documentElement;

    function normalise(key) {
        var value = typeof key === 'string' ? key.trim().toLowerCase() : '';
        return OVERRIDES.indexOf(value) >= 0 ? value : 'system';
    }

    function read() {
        try { return normalise(window.localStorage.getItem(KEY)); } catch (e) { return 'system'; }
    }

    function show(key) {
        if (key === 'system') {
            root.removeAttribute(ATTRIBUTE);
        } else {
            root.setAttribute(ATTRIBUTE, key);
        }
    }

    window.applyTextSize = function (key) {
        var value = normalise(key);
        show(value);
        try {
            if (value === 'system') window.localStorage.removeItem(KEY);
            else window.localStorage.setItem(KEY, value);
        } catch (e) { /* storage blocked: the choice still applies until reload */ }
    };

    window.getTextSize = read;

    window.setSystemTextScale = function (factor) {
        var scale = Number(factor);
        if (isFinite(scale) && scale > 0) {
            root.style.setProperty(SYSTEM_VARIABLE, String(Math.min(MAX_SYSTEM_SCALE, Math.max(MIN_SYSTEM_SCALE, scale))));
        } else {
            root.style.removeProperty(SYSTEM_VARIABLE);
        }
    };

    show(read());
})();
