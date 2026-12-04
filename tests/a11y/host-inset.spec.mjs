// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// A host's bar over the bottom of the window (--host-inset-bottom, docs/ARCHITECTURE.md "Contract for a
// host"): the native app shell shows its server bar ("Server: <host>  [Change server]") over the sign-in
// page. The legal footer (privacy policy, imprint, accessibility statement) must scroll to above that bar,
// never under it (WCAG 2.4.11, and the policy must be reachable before sign-in). The bar here stands in for
// the shell's: fixed at the bottom with a gap like the real one, its height measured the way the shell
// measures it (window height minus the bar's top), on an iPhone, at 200 % text, and on an iPad.

import { test, expect } from '@playwright/test';

const CASES = [
  { name: 'iPhone', viewport: { width: 390, height: 844 }, scale: 1, barRem: 5 },
  { name: 'iPhone at 200 % text (the bar wraps)', viewport: { width: 390, height: 844 }, scale: 2, barRem: 9 },
  { name: 'small phone at 200 % text', viewport: { width: 320, height: 568 }, scale: 2, barRem: 9 },
  { name: 'iPad', viewport: { width: 820, height: 1180 }, scale: 1, barRem: 5 },
];

for (const c of CASES) {
  test(`the legal footer is not covered by a host bar: ${c.name}`, async ({ browser }) => {
    const context = await browser.newContext({ viewport: c.viewport, serviceWorkers: 'block' });
    const page = await context.newPage();
    await page.goto('/login');
    const links = page.locator('footer.public-legal a');
    await expect(links.first()).toBeVisible();
    // No transitions: the bar is measured once (the shell measures again on every resize), so the text must be at
    // its final size by then.
    await page.addStyleTag({ content: '*, *::before, *::after { transition: none !important; animation: none !important; }' });
    await page.evaluate((s) => window.setSystemTextScale(s), c.scale);
    await page.waitForFunction((px) => getComputedStyle(document.documentElement).fontSize === px, `${15 * c.scale}px`);

    // The host's part: draw the bar, measure what it covers, publish it on <html>.
    const covered = await page.evaluate((rem) => {
      const bar = document.createElement('div');
      bar.id = 'host-bar';
      bar.style.cssText = `position:fixed;left:0;right:0;bottom:0.5rem;height:${rem}rem;z-index:50;background:#888`;
      document.body.appendChild(bar);
      const inset = Math.ceil(window.innerHeight - bar.getBoundingClientRect().top);
      document.documentElement.style.setProperty('--host-inset-bottom', `${inset}px`);
      return inset;
    }, c.barRem);
    expect(covered).toBeGreaterThan(0);

    const count = await links.count();
    expect(count).toBeGreaterThanOrEqual(3);
    for (let i = 0; i < count; i++) {
      const link = links.nth(i);
      // As far as the page scrolls (Voice Control, VoiceOver and the keyboard bring a link into view the same way).
      // 'instant': the page may scroll smoothly, and the check must see where the scroll ends.
      await link.evaluate((el) => el.scrollIntoView({ block: 'end', behavior: 'instant' }));
      const result = await link.evaluate((el) => {
        const r = el.getBoundingClientRect();
        const barTop = document.getElementById('host-bar').getBoundingClientRect().top;
        // Every line of the link (it wraps at 200 %) is the topmost element at its own centre: tappable, not covered.
        const onTop = [...el.getClientRects()].every((line) => {
          const hit = document.elementFromPoint(line.left + line.width / 2, line.top + line.height / 2);
          return hit === el || el.contains(hit);
        });
        return { bottom: r.bottom, barTop, onTop, text: el.textContent.trim() };
      });
      // Within a pixel: the shell rounds what it covers up to whole pixels, the text box may end at a fraction.
      expect(result.bottom, `"${result.text}" ends above the host bar`).toBeLessThanOrEqual(result.barTop + 1);
      expect(result.onTop, `"${result.text}" is the topmost element on each of its lines`).toBe(true);
    }

    // Without a host nothing changes: the shell fills the window as before.
    await page.evaluate(() => {
      document.getElementById('host-bar').remove();
      document.documentElement.style.removeProperty('--host-inset-bottom');
    });
    const fill = await page.evaluate(() => ({
      shell: document.querySelector('.public-shell').getBoundingClientRect().height,
      inner: window.innerHeight,
    }));
    expect(Math.round(fill.shell)).toBe(fill.inner);
    await context.close();
  });
}
