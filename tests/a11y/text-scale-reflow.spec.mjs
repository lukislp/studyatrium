// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Larger Text reflow (iOS Dynamic Type maps to --text-scale-system, capped at 2 = 200 %): the page must never
// scroll sideways at 390 x 844 (an iPhone) at 1.35 (the largest standard iOS size), 1.5 and 2.0.
// The signed-in pages need an API this static host does not have, so the shared layout patterns they are made of
// (dashboard grid, stat rows, tab bar, passkey rows, language popup, calendar action row, bar charts, the
// heatmap date field) are rendered here from the REAL stylesheets with the same markup classes, and the
// public pages are checked as they are. The signed-in pages themselves, with real data, are checked by
// text-scale-pages.spec.mjs against the server in demo mode.

import { test, expect } from '@playwright/test';

const SCALES = [1.35, 1.5, 2];
const VIEWPORT = { width: 390, height: 844 };

// The page itself: nothing may make the document wider than the window (inner scroll containers such as the
// tab bar or a .chart-scroll are fine, they scroll on their own).
const pageOverflow = (page) =>
  page.evaluate(() => ({ scroll: document.documentElement.scrollWidth, inner: window.innerWidth }));

const long = 'Wahrscheinlichkeitsrechnungsklausur-Vorbereitung';

const fixture = `<style>*, *::before, *::after { transition: none !important; animation: none !important; }</style>
<!-- Same cascade as the app: the page sheets come before responsive.css (js/boot-loading.js inserts them there). -->
<link rel="stylesheet" href="/css/base.css"><link rel="stylesheet" href="/css/shared.css">
<link rel="stylesheet" href="/css/dashboard.css"><link rel="stylesheet" href="/css/stats.css"><link rel="stylesheet" href="/css/calendar.css">
<link rel="stylesheet" href="/css/setup.css"><link rel="stylesheet" href="/css/responsive.css">
<div class="app-shell"><main class="main-content">
  <div class="dashboard"><div class="dash-grid">
    <div class="dash-card card-stats"><div class="stats-grid">
      <div class="stat-item"><div class="stat-val">843h 1m</div><div class="stat-key">Lernstunden</div></div>
      <div class="stat-item"><div class="stat-val">485</div><div class="stat-key">Einheiten</div></div>
      <div class="stat-item"><div class="stat-val">5</div><div class="stat-key">Kurse</div></div>
      <div class="stat-item"><div class="stat-val">1,40</div><div class="stat-key">Durchschnittsnote</div></div>
    </div></div>
    <div class="dash-card card-quota-week"><div class="card-label">Diese Woche — Lernpensum</div><div class="quota-row"><div class="quota-hours"><span class="stat-val">22h 30m</span><span class="quota-target">/ 100 – 130 h</span></div><div class="quota-badge badge-ok">Im Plan</div></div>
      <div class="quota-bar-track"><div class="quota-bar-fill fill-ok" style="width:77%"></div><div class="quota-bar-min" style="left:60%"></div></div><div class="quota-legend"><span>0 h</span><span>130 h</span></div></div>
    <div class="dash-card card-quota"><div class="card-label">Dieser Monat</div><div class="quota-row"><div class="quota-hours"><span class="stat-val">22h 30m</span><span class="quota-target">/ 100 – 130 h</span></div><div class="quota-badge badge-warn">Unter Ziel</div></div>
      <div class="quota-bar-track"><div class="quota-bar-fill fill-warn" style="width:17%"></div></div><div class="quota-legend"><span>0 h</span><span>130 h</span></div></div>
    <div class="dash-card card-exams"><div class="exam-row"><div class="exam-name">${long}</div><div class="exam-date">06.10.2026<span class="exam-days">in 12 Tagen</span></div></div></div>
    <div class="dash-card card-courses"><div class="course-list"><div class="course-pill"><span class="cp-name">${long}</span><span class="pill-tag">Pflicht</span><span class="pill-deadline">in 12 Tagen</span></div></div></div>
  </div></div>
  <div class="calendar-page"><div class="cal-import-row"><button class="btn-secondary">Kalender importieren</button><button class="btn-secondary">Vorlagen</button><a class="btn-secondary" href="#">Wochenplan drucken</a></div></div>
  <div class="setup-page"><div class="pdm-list"><div class="pdm-row"><div class="pdm-row-main"><div class="pdm-row-label"><span>Nr. 1</span></div><div class="pdm-row-meta">Hinzugefügt: 02.11.2026 · Zuletzt verwendet: vor 2 Stunden</div></div>
      <div class="pdm-row-actions"><button class="btn-secondary">Umbenennen</button><button class="btn-danger">Entfernen</button></div></div></div>
    <div class="setup-section"><div class="chart-scroll"><div class="mini-bar-chart chart-plot inactivity-chart">${Array.from({ length: 12 }, (_, i) =>
      `<div class="mini-bar-col"><div class="mini-bar-track"><div class="mini-bar-fill" style="height:${20 + i * 6}%"></div></div><div class="mini-bar-label chart-axis-label">${String(i + 1).padStart(2, '0')}.11.</div></div>`).join('')}</div></div></div>
    <label class="heatmap-picker"><span class="heatmap-picker-label">Details zu einem Tag anzeigen</span><input type="date" class="input heatmap-picker-input"></label>
  </div>
</main>
<nav class="sidebar"><div class="nav-links">${['Dashboard', 'Kalender', 'Fokus', 'Notizen', 'Planer', 'Auswertung', 'Setup'].map((l) =>
  `<a class="nav-item" href="#"><span class="nav-icon">•</span><span class="nav-label">${l}</span></a>`).join('')}</div></nav>
<div class="fab-dial"><div class="lang-popup fab-lang-popup"><div class="language-from-system" style="display:flex;flex-direction:column;gap:.6rem;padding:.5rem;min-width:0">
  <p class="ss-desc" style="margin:0;overflow-wrap:break-word">StudyAtrium verwendet die Sprache, die du dafür in den Systemeinstellungen festgelegt hast.</p><button class="btn-secondary">Spracheinstellungen öffnen</button></div></div></div>
</div>`;

for (const scale of SCALES) {
  test(`shared layout patterns do not widen the page at text scale ${scale}`, async ({ browser }) => {
    const context = await browser.newContext({ viewport: VIEWPORT, serviceWorkers: 'block' });
    const page = await context.newPage();
    await page.goto('/css/base.css'); // same origin, no app boot: the fixture only needs the stylesheets
    await page.setContent(fixture, { waitUntil: 'networkidle' }); // the stylesheets are loaded when it resolves
    await page.addScriptTag({ url: '/js/text-size.js' });
    await page.evaluate((s) => window.setSystemTextScale(s), scale);
    // Stylesheets and fonts are in, and the root size follows the scale: measure only then.\n    await page.waitForFunction((px) => getComputedStyle(document.documentElement).fontSize === px && document.fonts.status === 'loaded', `px`);

    const { scroll, inner } = await pageOverflow(page);
    expect(scroll, 'document scrollWidth vs window.innerWidth').toBeLessThanOrEqual(inner);

    // The signed-in pages scroll inside <main>, so the document alone would hide a card that is too wide:
    // nothing in main may stick out of the window either (own scroll containers excepted).
    const wide = await page.evaluate(() => [...document.querySelectorAll('main *')]
      .filter((el) => !el.closest('.chart-scroll') && el.getBoundingClientRect().width > 0 && el.getBoundingClientRect().right > window.innerWidth + 1)
      .map((el) => `${el.tagName.toLowerCase()}.${el.className}`));
    expect(wide, 'elements wider than the window').toEqual([]);
    // The language popup stays inside the viewport and breaks no word in the middle.
    const popup = await page.locator('.fab-lang-popup').boundingBox();
    expect(popup.x).toBeGreaterThanOrEqual(0);
    expect(popup.x + popup.width).toBeLessThanOrEqual(VIEWPORT.width);
    // The date field is a field, not a sliver.
    const input = await page.locator('.heatmap-picker-input').boundingBox();
    expect(input.width).toBeGreaterThanOrEqual(8 * 15 * scale);
    // The passkey meta text is several words wide (it was squeezed to one letter per line).
    const meta = await page.locator('.pdm-row-meta').boundingBox();
    expect(meta.width).toBeGreaterThanOrEqual(4 * 15 * scale); // several words wide, not a letter
    // Every tab stays reachable: the bar scrolls on its own, the last tab can be scrolled into view.
    const last = page.locator('.nav-item').last();
    await last.scrollIntoViewIfNeeded();
    await expect(last).toBeInViewport();
    expect((await last.boundingBox()).height).toBeGreaterThanOrEqual(24);
    expect((await pageOverflow(page)).scroll).toBeLessThanOrEqual(inner);
    await context.close();
  });

  for (const path of ['/login', '/register']) {
    test(`${path} does not scroll sideways at text scale ${scale}`, async ({ browser }) => {
      const context = await browser.newContext({ viewport: VIEWPORT, serviceWorkers: 'block' });
      const page = await context.newPage();
      await page.goto(path, { waitUntil: 'domcontentloaded' });
      await page.evaluate((s) => window.setSystemTextScale(s), scale);
      await expect(page.locator('main h1')).toBeVisible();
      const { scroll, inner } = await pageOverflow(page);
      expect(scroll).toBeLessThanOrEqual(inner);
      await context.close();
    });
  }
}

test('a system text scale above the cap is held at 2 (200 %)', async ({ browser }) => {
  const context = await browser.newContext({ viewport: VIEWPORT, serviceWorkers: 'block' });
  const page = await context.newPage();
  await page.goto('/login', { waitUntil: 'domcontentloaded' });
  await page.evaluate(() => window.setSystemTextScale(3));
  expect(await page.evaluate(() => document.documentElement.style.getPropertyValue('--text-scale-system'))).toBe('2');
  expect(await page.evaluate(() => getComputedStyle(document.documentElement).fontSize)).toBe('30px');
  await context.close();
});
