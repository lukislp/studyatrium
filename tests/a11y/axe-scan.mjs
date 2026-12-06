// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// The one axe-core scan every accessibility spec uses (public pages and signed-in pages): the same rule
// tags, the same threshold (serious and critical fail), the same way of listing a known violation.

import { expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

export const THEMES = ['light', 'dark']; // the client follows prefers-color-scheme until the user picks one
export const VIEWPORTS = [
  { name: 'phone-320', width: 320, height: 640 },
  { name: 'desktop-1280', width: 1280, height: 800 },
];

const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];
const blocking = (violation) => violation.impact === 'serious' || violation.impact === 'critical';

// Is this violating node covered by a known entry? Axe reports a CSS selector path per node; resolve it in
// the page and test the element and its ancestors against the entry's selector.
async function isKnown(page, known, violation, node) {
  for (const k of known) {
    if (k.rule !== violation.id) continue;
    if (k.path && k.path !== new URL(page.url()).pathname) continue;
    const covered = await page.evaluate(
      ([target, selector]) => !!document.querySelector(target)?.closest(selector),
      [node.target[node.target.length - 1], k.selector],
    );
    if (covered) return true;
  }
  return false;
}

// Make sure the emulated colour scheme really reached the page: a light page is bright, a dark one is not.
export async function expectTheme(page, theme) {
  const luminance = await page.evaluate(() => {
    const [r, g, b] = getComputedStyle(document.body).backgroundColor.match(/\d+(\.\d+)?/g).map(Number);
    return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
  });
  if (theme === 'light') expect(luminance).toBeGreaterThan(0.6);
  else expect(luminance).toBeLessThan(0.4);
}

// Scans the page as it is now. `known` lists violations owned by a later fix: each entry silences ONE rule
// for the elements matching ONE selector (the violating element or an ancestor of it), optionally for one
// path - never a rule globally and never a whole page. Remove the entry together with its fix.
export async function expectNoBlockingViolations(page, known = []) {
  const results = await new AxeBuilder({ page }).withTags(TAGS).analyze();
  const failures = [];
  for (const v of results.violations.filter(blocking)) {
    const nodes = [];
    for (const n of v.nodes) if (!(await isKnown(page, known, v, n))) nodes.push(n);
    if (nodes.length > 0) failures.push({ ...v, nodes });
  }
  expect(
    failures.map((v) => `${v.id} (${v.impact}): ${v.help}\n  ` + v.nodes.map((n) => n.target.join(' ')).join('\n  ')),
    'serious/critical axe violations',
  ).toEqual([]);
}
