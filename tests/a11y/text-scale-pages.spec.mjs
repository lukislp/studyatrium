// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Larger Text on the REAL signed-in pages (iOS Dynamic Type at the app's 200 % cap, js/text-size.js): every page
// of the app, rendered by the published server in demo mode (DEMO_MODE, SQLite, the seeded demo account with its
// long German course names, sessions, grades and charts), on an iPhone and an iPad. text-scale-reflow.spec.mjs
// checks the shared patterns in a fixture; this one checks what the pages are actually made of, because the
// pages combine those patterns with their own rows and charts, and the fixture never saw them.
//
// Runs when SERVER_PUBLISH_DIR points at `dotnet publish src/StudyLife.Server` (playwright.config.mjs starts it);
// skipped otherwise.

import { test, expect } from '@playwright/test';
import { elementsOutsideWindow } from './reflow-check.mjs';

const demoUrl = process.env.DEMO_BASE_URL;
test.skip(!demoUrl, 'needs the demo server (SERVER_PUBLISH_DIR)');

const SCALE = 2;
const DEVICES = {
  iPhone: { width: 390, height: 844 },
  'iPhone Pro Max': { width: 430, height: 932 },
  iPad: { width: 1024, height: 1366 },
};
const PAGES = ['/', '/calendar', '/focus', '/notes', '/planner', '/auswertung', '/setup', '/weekplan', '/report'];

// One signed-in page per device: the demo instance signs the visitor in on /login by itself.
async function openDemo(browser, viewport) {
  const context = await browser.newContext({
    baseURL: demoUrl,
    viewport,
    locale: 'de-DE',
    serviceWorkers: 'block',
    // The server runs behind a TLS proxy in every deployment and redirects plain HTTP; the proxy's header says
    // the request came in over HTTPS (loopback is a trusted proxy, ForwardedHeadersConfig).
    extraHTTPHeaders: { 'X-Forwarded-Proto': 'https' },
  });
  const page = await context.newPage();
  await page.goto('/login');
  await page.waitForURL((url) => !url.pathname.startsWith('/login'), { timeout: 60_000 });
  return { context, page };
}

// Opens a page at text scale 2 and waits until its data has arrived (no skeleton left) and the layout is final.
async function show(page, path) {
  await page.goto(path);
  await page.waitForFunction(() => typeof window.setSystemTextScale === 'function' && document.querySelector('main h1'));
  await page.evaluate((s) => window.setSystemTextScale(s), SCALE);
  await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]') && document.fonts.status === 'loaded',
    null, { timeout: 30_000 });
  await expect.poll(() => page.evaluate(() => getComputedStyle(document.documentElement).fontSize)).toBe('30px');
  await page.waitForTimeout(300); // late cards (Health tiles, charts) settle
}

for (const [device, viewport] of Object.entries(DEVICES)) {
  test.describe(`${device} ${viewport.width}x${viewport.height} at text scale ${SCALE}`, () => {
    // One signed-in page for the device (a failed test restarts the worker, which signs in again).
    let session;
    test.beforeAll(async ({ browser }) => { session = await openDemo(browser, viewport); });
    test.afterAll(async () => { await session?.context.close(); });

    for (const path of PAGES) {
      test(`${path}: nothing sticks out of the window`, async () => {
        await show(session.page, path);
        const outside = await session.page.evaluate(elementsOutsideWindow);
        expect(outside, `elements cut off at the window edge on ${path}`).toEqual([]);
      });
    }

    test('/calendar: the whole grid is reachable and the hour labels are whole', async () => {
      const { page } = session;
      await show(page, '/calendar');
      // Nothing between the grid and the window may cut it off: an ancestor that does not scroll must show
      // all of its content, so the grid is never pushed below a clipped edge out of reach.
      const clipped = await page.evaluate(() => {
        const out = [];
        for (let el = document.querySelector('.cal-outer')?.parentElement; el; el = el.parentElement) {
          const s = getComputedStyle(el);
          if ((s.overflowY === 'hidden' || s.overflowY === 'clip') && el.scrollHeight > el.clientHeight + 1)
            out.push(`${el.tagName.toLowerCase()}.${[...el.classList].join('.')} ${el.clientHeight}/${el.scrollHeight}`);
        }
        return out;
      });
      expect(clipped, 'ancestors of the calendar grid that clip it').toEqual([]);
      // The grid keeps a usable height of its own however tall the toolbar above it grows.
      const grid = await page.locator('.cal-outer').boundingBox();
      expect(grid.height).toBeGreaterThanOrEqual(viewport.height * 0.4);
      // The first and the last hour can be scrolled into view.
      for (const label of [page.locator('.cal-hours .hour-label').first(), page.locator('.cal-hours .hour-label').last()]) {
        await label.scrollIntoViewIfNeeded();
        await expect(label).toBeInViewport();
      }
      // Every hour label fits its column: "14:00", not ":00".
      const cut = await page.evaluate(() => {
        const column = document.querySelector('.cal-hours').getBoundingClientRect();
        return [...document.querySelectorAll('.cal-hours .hour-label')]
          .filter((l) => l.getBoundingClientRect().left < column.left - 1 || l.getBoundingClientRect().right > column.right + 1)
          .map((l) => l.textContent.trim());
      });
      expect(cut, 'hour labels wider than the hour column').toEqual([]);
    });
  });
}
