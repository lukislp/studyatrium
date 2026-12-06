// SPDX-FileCopyrightText: 2026 Lukas KÃ¶rber
// SPDX-License-Identifier: AGPL-3.0-only

// The text alternative of a chart (ChartFigure: summary + data table) must be reachable with TalkBack, not only with
// VoiceOver. Rendered from the REAL stylesheets with the markup ChartFigure emits. Two checks in Chromium (the engine of
// Android System WebView): (1) the table, its rows and cells are in the accessibility tree, not ignored, with names;
// (2) none of them is clipped away to nothing - the .visually-hidden pattern (clip, clip-path, 1px box) leaves a table
// with real cells whose visible area is empty, which Chrome on Android reports as not visible and TalkBack skips.

import { test, expect } from '@playwright/test';

const sheets = ['base', 'shared', 'stats'].map((n) => `<link rel="stylesheet" href="/css/${n}.css">`).join('');
const figure = (cls) => `${sheets}<main class="main-content"><div class="card"><h3>Studienzeit</h3>
<figure class="chart-figure"><figcaption class="${cls}">HÃ¶chster Wert: Montag, 2 h</figcaption>
<div class="chart-figure-visual" aria-hidden="true"><div style="height:120px">bars</div></div>
<table class="${cls} chart-figure-table"><caption>Studienzeit</caption>
<thead><tr><th scope="col">Tag</th><th scope="col">Stunden</th></tr></thead>
<tbody><tr><th scope="row">Montag</th><td>2 h</td></tr><tr><th scope="row">Dienstag</th><td>3 h</td></tr></tbody></table></figure></div></main>`;

async function open(browser, markup) {
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, serviceWorkers: 'block' });
  const page = await context.newPage();
  await page.goto('/css/base.css'); // same origin, no app boot
  await page.setContent(markup, { waitUntil: 'networkidle' });
  return { context, page };
}

// The visible area of every element of the chart's text: its box cut by every clipping ancestor, by `clip` and by `clip-path`.
const visibleAreas = (page) => page.evaluate(() => {
  const area = (el) => {
    let { left, top, right, bottom } = el.getBoundingClientRect();
    for (let a = el; a; a = a.parentElement) {
      const cs = getComputedStyle(a);
      if (a !== el && (cs.overflowX !== 'visible' || cs.overflowY !== 'visible')) {
        const q = a.getBoundingClientRect();
        [left, top, right, bottom] = [Math.max(left, q.left), Math.max(top, q.top), Math.min(right, q.right), Math.min(bottom, q.bottom)];
      }
      const m = cs.clipPath.match(/inset\(([\d.]+)%\)/);
      if (m) { // inset(50%) of the element's own box: nothing left
        const q = a.getBoundingClientRect(), k = Number(m[1]) / 100;
        [left, top, right, bottom] = [Math.max(left, q.left + q.width * k), Math.max(top, q.top + q.height * k), Math.min(right, q.right - q.width * k), Math.min(bottom, q.bottom - q.height * k)];
      }
      if (/rect\(0(px)?,? 0(px)?,? 0(px)?,? 0(px)?\)/.test(cs.clip)) return 0;
    }
    return Math.max(0, right - left) * Math.max(0, bottom - top);
  };
  return [...document.querySelectorAll('figcaption, table, caption, tr, th, td')].map((e) => ({ tag: e.tagName, text: e.textContent.trim().slice(0, 20), area: area(e) }));
});

test('the chart table, its rows and cells are in the accessibility tree, named and not ignored', async ({ browser }) => {
  const { context, page } = await open(browser, figure('chart-figure-text'));
  const cdp = await context.newCDPSession(page);
  const { nodes } = await cdp.send('Accessibility.getFullAXTree');
  const live = nodes.filter((n) => !n.ignored);
  const named = (role, name) => live.some((n) => n.role?.value === role && n.name?.value === name);
  expect(live.some((n) => n.role?.value === 'table' && n.name?.value === 'Studienzeit'), 'table named by its caption').toBe(true);
  expect(live.filter((n) => n.role?.value === 'row').length).toBe(3);
  for (const [role, name] of [['columnheader', 'Tag'], ['columnheader', 'Stunden'], ['rowheader', 'Montag'], ['cell', '2 h'], ['rowheader', 'Dienstag'], ['cell', '3 h']]) {
    expect(named(role, name), `${role} "${name}"`).toBe(true);
  }
  expect(live.some((n) => n.role?.value === 'figure' || n.role?.value === 'Figcaption' || n.role?.value === 'figcaption')).toBe(true);
  await context.close();
});

test('no part of the chart text is clipped to nothing (TalkBack skips what has no visible area)', async ({ browser }) => {
  const { context, page } = await open(browser, figure('chart-figure-text'));
  const areas = await visibleAreas(page);
  expect(areas.length).toBe(12);
  for (const a of areas) expect(a.area, `${a.tag} "${a.text}" keeps a visible area`).toBeGreaterThan(1);
  await context.close();
});

test('the check does catch the visually-hidden pattern (the reason TalkBack could not reach the table)', async ({ browser }) => {
  const { context, page } = await open(browser, figure('visually-hidden'));
  const areas = await visibleAreas(page);
  expect(areas.filter((a) => a.tag === 'TD').every((a) => a.area <= 1)).toBe(true);
  await context.close();
});

test('the hidden chart text does not take clicks away from the chart or add to the page width', async ({ browser }) => {
  const { context, page } = await open(browser, figure('chart-figure-text'));
  const hit = await page.evaluate(() => {
    const box = document.querySelector('table').getBoundingClientRect();
    return document.elementFromPoint(box.left + 5, box.top + 5)?.closest('table, figcaption') === null;
  });
  expect(hit).toBe(true);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  // A wide table (many columns, long words) wraps inside the figure instead of running past the window edge.
  await page.evaluate(() => {
    const tr = document.querySelector('tbody tr');
    for (let i = 0; i < 12; i++) tr.insertAdjacentHTML('beforeend', '<td>Wahrscheinlichkeitsverteilung</td>');
  });
  expect(await page.evaluate(() => document.querySelector('table').getBoundingClientRect().right <= innerWidth)).toBe(true);
  await context.close();
});