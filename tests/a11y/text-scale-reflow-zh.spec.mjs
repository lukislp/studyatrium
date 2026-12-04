// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// Dashboard in Chinese: real zh strings (i18ntext/IndexText.zh.json) and the long German course title from the
// owner's report, rendered with the Dashboard's own classes and the real stylesheets, at 430 px (an iPhone browser)
// at text scale 1 and 2. No card may be wider than the window, and the session titles must wrap.

import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

const zh = JSON.parse(readFileSync(new URL('../../src/StudyLife.Client/i18ntext/IndexText.zh.json', import.meta.url), 'utf8'));
// The plural strings are "other=<text>" in zh (one form).
const plain = (text) => text.replace(/^other=/, '').replace('{0}', '12').replace('{1}', '3');

const title = 'Projekt: Objektorientierte und funktionale Programmierung mit Python';
const weekdays = ['周一', '周二', '周三', '周四', '周五', '周六', '周日'];
const achievements = ['AchievementHoursName', 'AchievementStreakName', 'AchievementSessionsName', 'AchievementCoursesName',
  'AchievementAllCoursesName', 'AchievementProgramsName', 'AchievementEarlyBirdName', 'AchievementNightOwlName',
  'AchievementWeekendWarriorName', 'AchievementMarathonName', 'AchievementPerfectWeekName', 'AchievementNotesName',
  'AchievementCourseDiversityName'];

const fixture = `<style>*, *::before, *::after { transition: none !important; animation: none !important; }</style>
<link rel="stylesheet" href="/css/base.css"><link rel="stylesheet" href="/css/shared.css">
<link rel="stylesheet" href="/css/dashboard.css"><link rel="stylesheet" href="/css/responsive.css">
<div class="app-shell"><main class="main-content"><div class="dashboard">
  <div class="dash-header"><div class="dash-greeting"><h1>你好</h1><p class="dash-sub">${zh.BackupNeverDownloadedText}</p></div></div>
  <div class="dash-grid">
    <div class="dash-card card-today"><div class="card-label">${zh.TodaySessionsLabel}</div>
      <div class="session-row upcoming" style="--c:#6aa"><div class="sr-dot"></div><div class="sr-info"><div class="sr-time">09:00 – 11:00</div><div class="sr-name">${title}</div><div class="sr-topic">${title}</div></div><div class="sr-status">▶</div></div></div>
    <div class="dash-card card-next"><div class="card-label">${zh.NowLabel}</div>
      <div class="next-course" style="--c:#6aa"><div class="nc-icon">◉</div><div class="nc-info"><div class="nc-name">${title}</div><div class="nc-time">09:00 – 11:00</div><div class="nc-topic">${title}</div></div></div>
      <a href="#" class="btn-focus">${zh.EnterFocus}</a></div>
    <div class="dash-card card-stats"><div class="stats-grid">
      <div class="stat-item"><div class="stat-val">7</div><div class="stat-key">${zh.SessionsUnit}</div></div>
      <div class="stat-item"><div class="stat-val">12.5</div><div class="stat-key">${zh.HoursUnit}</div><div class="stat-delta delta-up">▲ 18%</div></div>
      <div class="stat-item stat-item-streak"><div class="stat-val">5</div><div class="stat-key">${zh.DayStreakUnit}</div><div class="stat-sub">${zh.StreakRecordFormat.replace('{0}', '14')}</div></div></div></div>
    <div class="dash-card card-today-focus"><div class="card-label">${zh.TodayRingLabel}</div><div class="today-focus-row">
      <div class="today-ring-block"><div class="today-ring"><div class="today-ring-hole"><div class="today-ring-val">1.5 h</div><div class="today-ring-target">/ 2 h</div></div></div></div>
      <div class="streak-strip">${weekdays.map((d) => `<div class="streak-day"><div class="streak-dot"></div><div class="streak-label">${d}</div></div>`).join('')}</div></div></div>
    <div class="dash-card card-trend"><div class="card-label">${zh.Last8Weeks}</div><div class="chart-scroll"><div class="trend-chart chart-plot">${Array.from({ length: 8 }, (_, i) => `<div class="trend-bar-col"><div class="trend-bar-track"><div class="trend-bar-fill" style="height:${20 + i * 9}%"></div></div><div class="trend-bar-label chart-axis-label">${12 - (i % 3)}月${30 - i}日</div></div>`).join('')}</div></div></div>
    <div class="dash-card card-achievements"><div class="card-label">${plain(zh.AchievementsUnlockedCount)}</div><div class="achievements-grid">
      ${achievements.map((k) => `<div class="achievement-badge unlocked"><span class="achievement-icon">★</span><span class="achievement-name">${plain(zh[k])}</span></div>`).join('')}</div></div>
  </div></div></main></div>`;

for (const scale of [1, 2]) {
  test(`the zh dashboard fits a 430 px phone at text scale ${scale}`, async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 430, height: 900 }, serviceWorkers: 'block' });
    const page = await context.newPage();
    await page.goto('/css/base.css');
    await page.setContent(fixture, { waitUntil: 'networkidle' });
    await page.addScriptTag({ url: '/js/text-size.js' });
    await page.evaluate((s) => window.setSystemTextScale(s), scale);
    await page.waitForFunction((px) => getComputedStyle(document.documentElement).fontSize === px && document.fonts.status === 'loaded', `${15 * scale}px`);

    const wide = await page.evaluate(() => [...document.querySelectorAll('main *')]
      .filter((el) => !el.closest('.chart-scroll') && el.getBoundingClientRect().width > 0 && el.getBoundingClientRect().right > window.innerWidth + 1)
      .map((el) => `${el.tagName.toLowerCase()}.${el.className}`));
    expect(wide, 'elements wider than the window').toEqual([]);
    // The long course titles wrap inside their card instead of being cut.
    for (const sel of ['.sr-name', '.nc-name']) {
      const box = await page.locator(sel).boundingBox();
      expect(box.height, `${sel} wraps`).toBeGreaterThan(1.5 * parseFloat(await page.locator(sel).evaluate((e) => getComputedStyle(e).lineHeight === 'normal' ? getComputedStyle(e).fontSize : getComputedStyle(e).lineHeight)));
    }
    await context.close();
  });
}