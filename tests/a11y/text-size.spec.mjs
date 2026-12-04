// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Text size (Larger Text, WCAG 1.4.4) against the published client: the stored choice is on <html> before
// Blazor starts, the three script functions of the host contract do what docs/ARCHITECTURE.md says, the root
// font size follows the scale, and the public pages still fit a 320 px phone at the largest size.
// Only the public pages are reachable here (no API); the signed-in pages are covered by the CSS contract
// tests in tests/StudyLife.Client.Tests/TextSizeTests.cs.

import { test, expect } from '@playwright/test';

const KEY = 'studylife-text-size';
// The browser's default font size is 16 px; the app's root is 93.75 % of it times the scale.
const px = (scale) => `${15 * scale}px`;

const rootSize = (page) => page.evaluate(() => getComputedStyle(document.documentElement).fontSize);
const attribute = (page) => page.evaluate(() => document.documentElement.getAttribute('data-text-size'));
const stored = (page) => page.evaluate((k) => window.localStorage.getItem(k), KEY);

async function open(browser, { stored: value, width = 320, height = 640 } = {}) {
  const context = await browser.newContext({ viewport: { width, height }, serviceWorkers: 'block' });
  if (value) await context.addInitScript(([k, v]) => window.localStorage.setItem(k, v), [KEY, value]);
  const page = await context.newPage();
  return { context, page };
}

test('without a stored choice the page keeps the default size and no override', async ({ browser }) => {
  const { context, page } = await open(browser);
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  expect(await attribute(page)).toBeNull();
  expect(await rootSize(page)).toBe(px(1));
  await context.close();
});

test('a stored choice is applied when the document is parsed, before the app has started', async ({ browser }) => {
  const { context, page } = await open(browser, { stored: 'xxl' });
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  // domcontentloaded comes long before the WebAssembly runtime renders the first page: this is the early script.
  await expect(page.locator('.boot-screen')).toHaveCount(1);
  expect(await attribute(page)).toBe('xxl');
  expect(await rootSize(page)).toBe(px(2));
  await context.close();
});

test('an unknown stored value is ignored', async ({ browser }) => {
  const { context, page } = await open(browser, { stored: 'enormous' });
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  expect(await attribute(page)).toBeNull();
  expect(await rootSize(page)).toBe(px(1));
  await context.close();
});

test('applyTextSize sets and stores an override, and "system" removes both', async ({ browser }) => {
  const { context, page } = await open(browser);
  await page.goto('/login', { waitUntil: 'domcontentloaded' });

  for (const [key, scale] of [['s', 0.9], ['m', 1], ['l', 1.2], ['xl', 1.5], ['xxl', 2]]) {
    await page.evaluate((k) => window.applyTextSize(k), key);
    expect(await attribute(page)).toBe(key);
    expect(await stored(page)).toBe(key);
    expect(await page.evaluate(() => window.getTextSize())).toBe(key);
    expect(await rootSize(page)).toBe(px(scale));
  }

  await page.evaluate(() => window.applyTextSize('system'));
  expect(await attribute(page)).toBeNull();
  expect(await stored(page)).toBeNull();
  expect(await page.evaluate(() => window.getTextSize())).toBe('system');
  expect(await rootSize(page)).toBe(px(1));

  await page.evaluate(() => window.applyTextSize('nonsense'));
  expect(await attribute(page)).toBeNull();
  await context.close();
});

test('the choice survives a reload', async ({ browser }) => {
  const { context, page } = await open(browser);
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  await page.evaluate(() => window.applyTextSize('l'));
  await page.reload({ waitUntil: 'domcontentloaded' });
  expect(await attribute(page)).toBe('l');
  expect(await rootSize(page)).toBe(px(1.2));
  await context.close();
});

test('the system scale applies without an override and an override beats it', async ({ browser }) => {
  const { context, page } = await open(browser);
  await page.goto('/login', { waitUntil: 'domcontentloaded' });

  await page.evaluate(() => window.setSystemTextScale(1.5));
  expect(await rootSize(page)).toBe(px(1.5));
  expect(await stored(page)).toBeNull(); // the host reports it at every start, it is not stored

  await page.evaluate(() => window.applyTextSize('m'));
  expect(await rootSize(page)).toBe(px(1));

  await page.evaluate(() => window.applyTextSize('system'));
  expect(await rootSize(page)).toBe(px(1.5));

  await page.evaluate(() => window.setSystemTextScale(99)); // clamped to 2
  expect(await rootSize(page)).toBe(px(2));
  await page.evaluate(() => window.setSystemTextScale(3)); // 300 % is above the cap: the effective scale is 2
  expect(await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--text-scale-system'))).toBe('2');
  expect(await rootSize(page)).toBe(px(2));
  await page.evaluate(() => window.setSystemTextScale('x')); // reset
  expect(await rootSize(page)).toBe(px(1));
  await context.close();
});

test('the root size follows the browser default font size', async ({ browser }) => {
  const { context, page } = await open(browser);
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  // The browser's own "font size" setting, set the way the DevTools do it.
  const session = await context.newCDPSession(page);
  await session.send('Page.setFontSizes', { fontSizes: { standard: 32, fixed: 26 } });
  await page.reload({ waitUntil: 'domcontentloaded' });
  expect(await rootSize(page)).toBe('30px'); // 93.75 % of 32 px
  await context.close();
});

// What sticks out of the viewport: any element of the page content that is wider than the screen.
const outsideViewport = (page) =>
  page.evaluate(() => {
    const width = document.documentElement.clientWidth;
    return [...document.querySelectorAll('main *, nav *')]
      .filter((el) => {
        const r = el.getBoundingClientRect();
        return r.width > 0 && (r.right > width + 1 || r.left < -1);
      })
      .map((el) => `${el.tagName.toLowerCase()}.${el.className}`);
  });

const fits = (page) => page.evaluate(() => document.querySelector('main').scrollWidth <= document.documentElement.clientWidth);

for (const path of ['/login', '/register']) {
  for (const size of ['xl', 'xxl']) {
    test(`${path} at ${size} has no horizontal overflow on a 320 px phone`, async ({ browser }) => {
      const { context, page } = await open(browser, { stored: size });
      await page.goto(path);
      await expect(page.locator('main h1')).toBeVisible();
      await expect(page.locator('.boot-screen')).toHaveCount(0);
      expect(await outsideViewport(page), 'elements outside the 320 px viewport').toEqual([]);
      expect(await fits(page)).toBe(true);
      await context.close();
    });
  }

  test(`${path} at a browser default font of 200 % has no horizontal overflow on a 320 px phone`, async ({ browser }) => {
    const { context, page } = await open(browser);
    const session = await context.newCDPSession(page);
    await session.send('Page.setFontSizes', { fontSizes: { standard: 32, fixed: 26 } });
    await page.goto(path);
    await expect(page.locator('main h1')).toBeVisible();
    await expect(page.locator('.boot-screen')).toHaveCount(0);
    expect(await rootSize(page)).toBe('30px');
    expect(await outsideViewport(page), 'elements outside the 320 px viewport').toEqual([]);
    expect(await fits(page)).toBe(true);
    await context.close();
  });
}