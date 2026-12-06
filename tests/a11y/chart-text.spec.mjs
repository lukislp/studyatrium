// SPDX-FileCopyrightText: 2026 Lukas KÃ¶rber
// SPDX-License-Identifier: AGPL-3.0-only

// The text alternative of a chart (ChartFigure: summary + data table) must be reachable with TalkBack, not only with
// VoiceOver. Rendered from the REAL stylesheets with the markup ChartFigure emits. Two checks in Chromium (the engine of
// Android System WebView): (1) the table, its rows and cells are in the accessibility tree, not ignored, with names;
// (2) none of them has an empty visible area or is transparent: the .visually-hidden pattern (clip, clip-path, 1px box),
// opacity: 0 (the first fix, which TalkBack still skipped) and the off-screen pattern (clipped to nothing by
// .main-content, html and body, which are overflow: hidden) all leave real cells that Chrome on Android reports as not
// visible, and TalkBack skips them. The text lies on the chart with transparent ink instead. CDP's accessibility tree
// cannot tell these cases apart (it reports the nodes as not ignored in all of them), so (2) checks what Chromium
// derives visibility from: opacity, clipping, box size, checkVisibility(), and the painted pixels.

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

test('the check does catch the off-screen pattern (.main-content and body clip it to nothing)', async ({ browser }) => {
  const { context, page } = await open(browser, figure('x'));
  await page.addStyleTag({ content: '.x { position: absolute; top: 0; left: -10000px; width: 100%; }' });
  const areas = await visibleAreas(page);
  expect(areas.filter((a) => a.tag === 'TD').every((a) => a.area <= 1)).toBe(true);
  await context.close();
});

test('the chart text is opaque, on the chart, unclipped, with real boxes, and its ink is transparent', async ({ browser }) => {
  const { context, page } = await open(browser, figure('chart-figure-text'));
  const facts = await page.evaluate(() => {
    const fig = document.querySelector('.chart-figure').getBoundingClientRect();
    return [...document.querySelectorAll('figcaption, table, caption, tr, th, td')].map((e) => {
      const cs = getComputedStyle(e), b = e.getBoundingClientRect();
      return {
        tag: e.tagName, text: e.textContent.trim().slice(0, 12), opacity: cs.opacity, visibility: cs.visibility, display: cs.display,
        clipPath: cs.clipPath, clip: cs.clip, width: b.width, height: b.height, fill: cs.webkitTextFillColor,
        insideFigureX: b.left >= fig.left - 0.5 && b.right <= fig.right + 0.5,
        // Chromium's own notion of "rendered and visible", opacity included.
        visible: e.checkVisibility({ opacityProperty: true, visibilityProperty: true, contentVisibilityAuto: true }),
      };
    });
  });
  expect(facts.length).toBe(12);
  for (const f of facts) {
    const who = `${f.tag} "${f.text}"`;
    expect(f.opacity, `${who} is opaque`).toBe('1');
    expect(f.visibility, who).toBe('visible');
    expect(f.display, who).not.toBe('none');
    expect(f.clipPath, `${who} has no clip-path`).toBe('none');
    expect(f.clip, `${who} has no clip`).toBe('auto');
    expect(f.width, `${who} has a real width`).toBeGreaterThan(8);
    expect(f.height, `${who} has a real height`).toBeGreaterThan(8);
    expect(f.visible, `${who}: checkVisibility`).toBe(true);
    expect(f.insideFigureX, `${who} lies inside the figure's width`).toBe(true);
    expect(f.fill, `${who} paints nothing`).toBe('rgba(0, 0, 0, 0)');
  }
  // Neither the text nor an ancestor carries a transparency or clip-path of its own up to the document.
  const ancestors = await page.evaluate(() => {
    const out = [];
    for (let e = document.querySelector('table').parentElement; e && e !== document.documentElement; e = e.parentElement) {
      const cs = getComputedStyle(e);
      if (cs.opacity !== '1' || cs.clipPath !== 'none') out.push(e.tagName + '.' + e.className);
    }
    return out;
  });
  expect(ancestors).toEqual([]);
  await context.close();
});

test('the chart text changes no pixel of the page and adds no width or height', async ({ browser }) => {
  const { context, page } = await open(browser, figure('chart-figure-text'));
  const size = () => page.evaluate(() => [document.documentElement.scrollWidth, document.documentElement.scrollHeight, document.querySelector('.chart-figure').getBoundingClientRect().height]);
  // The same page with the text taken out of the layout: the painted result must be identical (compared in memory).
  const withText = await page.screenshot();
  const sizeWith = await size();
  await page.addStyleTag({ content: '.chart-figure-text { display: none !important; }' });
  const without = await page.screenshot();
  expect(withText.equals(without), 'pixels identical with and without the chart text').toBe(true);
  expect(await size()).toEqual(sizeWith);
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
  // A wide table (many columns, long words) wraps inside the figure instead of running past the window edge,
  // and its extra height neither grows the figure nor the page (contain: layout on the figure).
  const heights = () => page.evaluate(() => [document.documentElement.scrollHeight, document.querySelector('.chart-figure').getBoundingClientRect().height]);
  const before = await heights();
  await page.evaluate(() => {
    const tr = document.querySelector('tbody tr');
    for (let i = 0; i < 12; i++) tr.insertAdjacentHTML('beforeend', '<td>Wahrscheinlichkeitsverteilung</td>');
  });
  expect(await page.evaluate(() => document.querySelector('table').getBoundingClientRect().right <= innerWidth)).toBe(true);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  expect(await heights()).toEqual(before);
  await context.close();
});

// Android (TalkBack): a second hidden text element next to the hidden table makes it skip the cells (device-tested), so
// there ChartFigure puts the summary into the table's caption and renders no figcaption (IClientPlatform.ChartSummaryInTableCaption).
// This is the markup it emits then.
const androidFigure = `${sheets}<main class="main-content"><div class="card"><h3>Studienzeit</h3>
<figure class="chart-figure">
<div class="chart-figure-visual" aria-hidden="true"><div style="height:120px">bars</div></div>
<table class="chart-figure-text chart-figure-table"><caption>Studienzeit. Höchster Wert: Montag, 2 h</caption>
<thead><tr><th scope="col">Tag</th><th scope="col">Stunden</th></tr></thead>
<tbody><tr><th scope="row">Montag</th><td>2 h</td></tr><tr><th scope="row">Dienstag</th><td>3 h</td></tr></tbody></table></figure></div></main>`;

test('Android markup: the figure holds exactly one hidden text element, the table, and its name contains the summary', async ({ browser }) => {
  const { context, page } = await open(browser, androidFigure);
  expect(await page.locator('.chart-figure .chart-figure-text').count(), 'one hidden text element in the figure').toBe(1);
  expect(await page.locator('.chart-figure figcaption').count(), 'no figcaption next to the table').toBe(0);
  const cdp = await context.newCDPSession(page);
  const { nodes } = await cdp.send('Accessibility.getFullAXTree');
  const live = nodes.filter((n) => !n.ignored);
  const table = live.find((n) => n.role?.value === 'table');
  expect(table?.name?.value, 'table name').toBe('Studienzeit. Höchster Wert: Montag, 2 h');
  expect(table.name.value).toContain('Höchster Wert');
  expect(live.filter((n) => n.role?.value === 'row').length).toBe(3);
  for (const [role, name] of [['columnheader', 'Tag'], ['rowheader', 'Montag'], ['cell', '2 h'], ['cell', '3 h']]) {
    expect(live.some((n) => n.role?.value === role && n.name?.value === name), `${role} "${name}"`).toBe(true);
  }
  await context.close();
});

test('Android markup: the caption changes no pixel and adds no height to the figure or page', async ({ browser }) => {
  const { context, page } = await open(browser, androidFigure);
  const size = () => page.evaluate(() => [document.documentElement.scrollWidth, document.documentElement.scrollHeight, document.querySelector('.chart-figure').getBoundingClientRect().height]);
  const withText = await page.screenshot();
  const sizeWith = await size();
  await page.addStyleTag({ content: '.chart-figure-text { display: none !important; }' });
  expect((await page.screenshot()).equals(withText), 'pixels identical with and without the chart text').toBe(true);
  expect(await size()).toEqual(sizeWith);
  await context.close();
});
