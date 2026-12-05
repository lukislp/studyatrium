// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Two small drawing guards, rendered from the REAL stylesheets with the markup the components emit:
//  1. The dashboard "today" ring: the value text ("7h 30m" + trophy, "von 3,9h") must lie inside the ring's inner
//     circle, at normal and at 200 % text (it ran under the ring stroke and read "/h 30m").
//  2. The round check mark of a "met" dot (.mark-dot.is-on: weekly-goal streak, streak strip): its ink must be centred
//     in the circle (it was drawn bottom-left, half outside, because a later rule broke the dot's grid centring).

import { test, expect } from '@playwright/test';

const SCALES = [1, 2];
const VIEWPORT = { width: 390, height: 844 };

const sheets = ['base', 'shared', 'dashboard', 'stats', 'responsive'].map((n) => `<link rel="stylesheet" href="/css/${n}.css">`).join('');
const fixture = `<style>*, *::before, *::after { transition: none !important; animation: none !important; }</style>${sheets}
<div class="app-shell"><main class="main-content"><div class="dashboard">
  <div class="dash-card card-today-focus"><div class="today-focus-row"><div class="today-ring-block">
    <div class="today-ring" id="ring" style="background: conic-gradient(var(--accent) 0% 38%, var(--bg3) 38% 100%)">
      <div class="today-ring-hole" id="hole"><div class="today-ring-val" id="val">7h 30m <span class="today-ring-badge">🏆</span></div><div class="today-ring-target" id="target">von 3,9h</div></div>
    </div></div></div></div>
  <div class="setup-section"><div class="goal-history-row">
    <span class="goal-dot mark-dot met is-on" id="goal-met"></span><span class="goal-dot mark-dot missed" id="goal-missed"></span>
  </div></div>
  <div class="streak-day studied"><div class="streak-dot mark-dot is-on" id="streak-on"></div></div>
</div></main></div>`;

async function open(browser, scale) {
  const context = await browser.newContext({ viewport: VIEWPORT, serviceWorkers: 'block' });
  const page = await context.newPage();
  await page.goto('/css/base.css'); // same origin, no app boot
  await page.setContent(fixture, { waitUntil: 'networkidle' });
  await page.addScriptTag({ url: '/js/text-size.js' });
  await page.evaluate((s) => window.setSystemTextScale(s), scale);
  await page.waitForFunction((px) => getComputedStyle(document.documentElement).fontSize === px && document.fonts.status === 'loaded', `${15 * scale}px`);
  return { context, page };
}

for (const scale of SCALES) {
  test(`the today ring's text lies inside its inner circle at text scale ${scale}`, async ({ browser }) => {
    const { context, page } = await open(browser, scale);
    const geo = await page.evaluate(() => {
      const hole = document.getElementById('hole').getBoundingClientRect();
      const cx = hole.left + hole.width / 2, cy = hole.top + hole.height / 2, r = hole.width / 2;
      // Every line box of the value and the target text: all four corners must be inside the circle.
      const rects = [];
      for (const id of ['val', 'target']) {
        const range = document.createRange();
        range.selectNodeContents(document.getElementById(id));
        for (const rc of range.getClientRects()) if (rc.width > 0) rects.push(rc);
      }
      const worst = Math.max(...rects.flatMap((rc) => [[rc.left, rc.top], [rc.right, rc.top], [rc.left, rc.bottom], [rc.right, rc.bottom]]
        .map(([x, y]) => Math.hypot(x - cx, y - cy))));
      return { worst, r, n: rects.length };
    });
    expect(geo.n).toBeGreaterThan(0);
    expect(geo.worst, `farthest corner of the ring text (${geo.worst.toFixed(1)}px) within the inner radius ${geo.r.toFixed(1)}px`).toBeLessThanOrEqual(geo.r);
    await context.close();
  });
}

test('the check mark of a met dot is centred in its circle', async ({ browser }) => {
  const { context, page } = await open(browser, 1);
  for (const id of ['goal-met', 'streak-on']) {
    const dot = page.locator(`#${id}`);
    const box = await dot.boundingBox();
    const png = await dot.screenshot();
    // Centre of mass of the check's ink: the pixels that are NOT the accent fill (and lie inside the circle).
    const c = await page.evaluate(async ({ b64, w, h }) => {
      const img = new Image();
      img.src = `data:image/png;base64,${b64}`;
      await img.decode();
      const cv = document.createElement('canvas');
      cv.width = img.width; cv.height = img.height;
      const g = cv.getContext('2d');
      g.drawImage(img, 0, 0);
      const d = g.getImageData(0, 0, cv.width, cv.height).data;
      const fill = [d[((cv.height >> 1) * cv.width + 1) * 4], d[((cv.height >> 1) * cv.width + 1) * 4 + 1], d[((cv.height >> 1) * cv.width + 1) * 4 + 2]]; // left edge, on the border/fill
      const sx = cv.width / w, sy = cv.height / h;
      let sumX = 0, sumY = 0, wt = 0;
      for (let y = 0; y < cv.height; y++) for (let x = 0; x < cv.width; x++) {
        // only inside the inner disc (skip antialiased rim and the page behind the corners)
        const dx = x / sx + 0.5 / sx - w / 2, dy = y / sy + 0.5 / sy - h / 2;
        if (Math.hypot(dx, dy) > w / 2 - 2.5) continue;
        const i = (y * cv.width + x) * 4;
        const diff = Math.abs(d[i] - fill[0]) + Math.abs(d[i + 1] - fill[1]) + Math.abs(d[i + 2] - fill[2]);
        if (diff > 60) { sumX += x / sx; sumY += y / sy; wt++; }
      }
      return { x: sumX / wt - w / 2, y: sumY / wt - h / 2, wt };
    }, { b64: png.toString('base64'), w: box.width, h: box.height });
    expect(c.wt, `${id}: the check mark is drawn`).toBeGreaterThan(3);
    expect(Math.abs(c.x), `${id}: horizontal offset of the check from the circle centre`).toBeLessThanOrEqual(1.5);
    expect(Math.abs(c.y), `${id}: vertical offset of the check from the circle centre`).toBeLessThanOrEqual(1.5);
    // The circle stays a circle: the dot did not collapse to an inline box.
    expect(Math.abs(box.width - box.height)).toBeLessThan(0.5);
  }
  await context.close();
});
