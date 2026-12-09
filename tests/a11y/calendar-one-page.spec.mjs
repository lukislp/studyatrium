// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// The calendar is one page at the normal text size: when the toolbar and the grid fit the window, the page
// does not scroll as a whole (the header would slide under the status bar); only the time grid (#cal-outer)
// scrolls. With larger text the toolbar may need more room, and then the page scrolls (calendar.css, base.css).
// Runs when SERVER_PUBLISH_DIR points at the published server (demo mode); skipped otherwise.

import { test, expect } from '@playwright/test';
import { demoUrl, openDemo } from './demo-session.mjs';

test.skip(!demoUrl, 'needs the demo server (SERVER_PUBLISH_DIR)');

async function show(page, scale) {
  await page.goto('/calendar');
  await page.waitForFunction(() => typeof window.setSystemTextScale === 'function' && document.querySelector('main h1'));
  await page.evaluate((s) => window.setSystemTextScale(s), scale);
  await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]') && document.fonts.status === 'loaded', null, { timeout: 30_000 });
  await expect.poll(() => page.evaluate(() => getComputedStyle(document.documentElement).fontSize)).toBe(`${15 * scale}px`);
  await page.waitForTimeout(300);
}

const measure = (page) => page.evaluate(() => {
  const main = document.getElementById('main-scroll');
  const grid = document.getElementById('cal-outer');
  const head = document.querySelector('.cal-header').getBoundingClientRect();
  return {
    pageScroll: main.scrollHeight - main.clientHeight,
    gridScrolls: grid.scrollHeight > grid.clientHeight + 1,
    gridHeight: grid.getBoundingClientRect().height,
    headTop: head.top, headBottom: head.bottom, win: window.innerHeight,
  };
});

const PHONES = { 'iPhone 390x844': { width: 390, height: 844 }, 'small iPhone 375x667': { width: 375, height: 667 } };
const DESKTOPS = { 'laptop 1024x768': { width: 1024, height: 768 }, 'desktop 1440x900': { width: 1440, height: 900 } };

for (const [name, viewport] of Object.entries(PHONES)) {
  test.describe(name, () => {
    let session;
    test.beforeAll(async ({ browser }) => { session = await openDemo(browser, { viewport }); });
    test.afterAll(async () => { await session?.context.close(); });

    test('text scale 1: the page does not scroll, only the grid does', async () => {
      await show(session.page, 1);
      const m = await measure(session.page);
      expect(m.pageScroll, 'outer page scroll').toBeLessThanOrEqual(1);
      expect(m.headTop).toBeGreaterThanOrEqual(0);
      expect(m.headBottom).toBeLessThanOrEqual(m.win);
      expect(m.gridScrolls, '#cal-outer scrolls').toBe(true);
    });

    for (const scale of [1.5, 2]) {
      test(`text scale ${scale}: the page may scroll, the grid stays reachable`, async () => {
        const { page } = session;
        await show(page, scale);
        const m = await measure(page);
        expect(m.gridHeight).toBeGreaterThan(0.3 * viewport.height);
        await page.locator('#cal-outer').scrollIntoViewIfNeeded();
        await expect(page.locator('#cal-outer')).toBeInViewport({ ratio: 0.5 });
        expect(m.gridScrolls, '#cal-outer scrolls').toBe(true);
      });
    }
  });
}

for (const [name, viewport] of Object.entries(DESKTOPS)) {
  test(`${name}: the page does not scroll, the grid does`, async ({ browser }) => {
    const { context, page } = await openDemo(browser, { viewport });
    await show(page, 1);
    const m = await measure(page);
    expect(m.pageScroll).toBeLessThanOrEqual(1);
    expect(m.gridScrolls).toBe(true);
    await context.close();
  });
}
