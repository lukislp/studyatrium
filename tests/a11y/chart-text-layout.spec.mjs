// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// The hidden text alternative of a chart (.chart-figure-text, see chart-text.spec.mjs) must change NOTHING you can see:
// on the real signed-in pages (the figure's own scroll extent is not looked at: it is no scroll container), the size of every chart figure and the scroll size of the page and of every scrolling
// ancestor are identical with the text in place and with it taken out of the layout, at normal and at 200 % text.
// Runs when SERVER_PUBLISH_DIR points at `dotnet publish src/StudyLife.Server`; skipped otherwise.

import { test, expect } from '@playwright/test';
import { demoUrl, openDemo } from './demo-session.mjs';

test.skip(!demoUrl, 'needs the demo server (SERVER_PUBLISH_DIR)');

const VIEWPORTS = { phone: { width: 390, height: 844 }, tablet: { width: 1024, height: 1366 } };
const PAGES = ['/', '/auswertung'];

const geometry = (page) => page.evaluate(() => {
  const r = (e) => { const b = e.getBoundingClientRect(); return [b.x, b.y, b.width, b.height].map((n) => Math.round(n * 10) / 10); };
  const scroll = [];
  for (let e = document.querySelector('.chart-figure').parentElement; e; e = e.parentElement) {
    scroll.push([e.tagName + '.' + e.className, e.scrollWidth, e.scrollHeight]);
  }
  return { figures: [...document.querySelectorAll('.chart-figure')].map(r), scroll, count: document.querySelectorAll('.chart-figure-text').length };
});

for (const [name, viewport] of Object.entries(VIEWPORTS)) {
  for (const scale of [1, 2]) {
    test.describe(`${name} at text scale ${scale}`, () => {
      let session;
      test.beforeAll(async ({ browser }) => { session = await openDemo(browser, { viewport }); });
      test.afterAll(async () => { await session?.context.close(); });

      for (const path of PAGES) {
        test(`${path}: the hidden chart text changes no size and no scroll extent`, async () => {
          const { page } = session;
          await page.goto(path);
          await page.waitForFunction(() => typeof window.setSystemTextScale === 'function' && document.querySelector('main h1'));
          await page.evaluate((s) => window.setSystemTextScale(s), scale);
          await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]') && document.fonts.status === 'loaded', null, { timeout: 30_000 });
          await page.waitForTimeout(500);
          const withText = await geometry(page);
          expect(withText.count, 'the page has charts with the hidden text').toBeGreaterThan(0);
          // A constructed stylesheet (the page's CSP forbids inline <style>).
          await page.evaluate(() => {
            const sheet = new CSSStyleSheet();
            sheet.replaceSync('.chart-figure-text { display: none !important; } .chart-figure { contain: none !important; position: static !important; }');
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
          });
          const without = await geometry(page);
          await page.evaluate(() => { document.adoptedStyleSheets = document.adoptedStyleSheets.slice(0, -1); });
          expect(withText.figures).toEqual(without.figures);
          expect(withText.scroll).toEqual(without.scroll);
        });
      }
    });
  }
}