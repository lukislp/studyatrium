// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Accessibility guard for the pages behind sign-in: axe-core on the real pages of the published server in demo
// mode (the seeded demo account with its sample courses, sessions, notes and grades), in both themes and at
// phone and desktop width. Same rules and threshold as the public pages (axe-scan.mjs). Runs when
// SERVER_PUBLISH_DIR points at `dotnet publish src/StudyLife.Server`; skipped otherwise.

import { test, expect } from '@playwright/test';
import { SIGNED_IN_PAGES } from './pages.mjs';
import { THEMES, VIEWPORTS, expectNoBlockingViolations, expectTheme } from './axe-scan.mjs';
import { demoUrl, openDemo } from './demo-session.mjs';

test.skip(!demoUrl, 'needs the demo server (SERVER_PUBLISH_DIR)');

// Violations that are known and owned by a later fix: { rule, selector, path?, reason }. See axe-scan.mjs.
const KNOWN = [];

// Opens a page and waits until its data has arrived (no skeleton left) and the layout is final.
async function show(page, { path, before }, theme) {
  await page.goto(path);
  await expect(page.locator('main h1')).toBeVisible();
  await expect(page.locator('.boot-screen')).toHaveCount(0);
  await page.waitForFunction(() => !document.querySelector('[aria-busy="true"]') && document.fonts.status === 'loaded',
    null, { timeout: 30_000 });
  // The demo account stores its own theme, which the app applies after every load and which beats the emulated
  // colour scheme; set the theme under test the way the Setup page does.
  await page.evaluate((t) => window.applyTheme(t), theme);
  await before?.(page);
  await page.waitForTimeout(300); // late cards (Health tiles, charts) settle
}

for (const theme of THEMES) {
  for (const vp of VIEWPORTS) {
    test.describe(`signed in (${theme}, ${vp.name})`, () => {
      // One signed-in session per theme and size (a failed test restarts the worker, which signs in again).
      let session;
      test.beforeAll(async ({ browser }) => {
        session = await openDemo(browser, { colorScheme: theme, viewport: { width: vp.width, height: vp.height } });
      });
      test.afterAll(async () => { await session?.context.close(); });

      for (const entry of SIGNED_IN_PAGES) {
        test(`${entry.name} has no serious or critical axe violations`, async () => {
          await show(session.page, entry, theme);
          await expectTheme(session.page, theme);
          await expectNoBlockingViolations(session.page, KNOWN);
        });
      }
    });
  }
}
