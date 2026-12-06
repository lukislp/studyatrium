// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Accessibility guard: axe-core against the public pages (sign-in, registration) of the published client,
// in both themes and at phone and desktop width. Serious and critical violations fail the build, so a
// regression on these pages cannot merge. The signed-in pages are covered by a11y-signed-in-pages.spec.mjs.

import { test, expect } from '@playwright/test';
import { PUBLIC_PAGES } from './pages.mjs';
import { THEMES, VIEWPORTS, expectNoBlockingViolations, expectTheme } from './axe-scan.mjs';

// Violations that are known and owned by a later accessibility PR: { rule, selector, reason }. See axe-scan.mjs.
const KNOWN = [];

for (const path of PUBLIC_PAGES) {
  for (const theme of THEMES) {
    for (const vp of VIEWPORTS) {
      test(`${path} (${theme}, ${vp.name}) has no serious or critical axe violations`, async ({ browser }) => {
        const context = await browser.newContext({
          colorScheme: theme,
          viewport: { width: vp.width, height: vp.height },
          serviceWorkers: 'block',
        });
        const page = await context.newPage();
        await page.goto(path);
        // The page is rendered once Blazor has replaced the boot screen: its h1 is there.
        await expect(page.locator('main h1')).toBeVisible();
        await expect(page.locator('.boot-screen')).toHaveCount(0);
        await expectTheme(page, theme);
        await expectNoBlockingViolations(page, KNOWN);
        await context.close();
      });
    }
  }
}