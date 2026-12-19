// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// The pages the axe guard scans - one place. Public pages need no server; signed-in pages need the demo server.

export const PUBLIC_PAGES = ['/login', '/register'];

// `name` labels the test; `before` (optional) puts the page into the state to scan once it has rendered.
export const SIGNED_IN_PAGES = [
  { path: '/', name: 'Dashboard' },
  {
    path: '/calendar',
    name: 'Calendar (week)',
    before: (page) => chooseCalendarView(page, 'week'),
  },
  {
    path: '/calendar',
    name: 'Calendar (day)',
    before: (page) => chooseCalendarView(page, 'day'),
  },
  { path: '/focus', name: 'Focus' },
  { path: '/notes', name: 'Notes' },
  { path: '/planner', name: 'Planner' },
  { path: '/auswertung', name: 'Stats' },
  { path: '/setup', name: 'Setup' },
  {
    path: '/setup',
    name: 'Setup (course assessments dialog, read-only on the demo)',
    before: openAssessments,
  },
];

// The view switch is a group of toggle buttons (week, day); on a narrow window the page starts in day view by itself.
async function chooseCalendarView(page, view) {
  const button = page.locator('.cal-view-switch .cal-view-opt').nth(view === 'week' ? 0 : 1);
  await button.click();
  await page.locator('.cal-view-switch .cal-view-opt[aria-pressed="true"]').waitFor();
  await page.locator(view === 'day' ? '.cal-inner.cal-day-mode' : '.cal-inner:not(.cal-day-mode)').waitFor();
}

// The assessments dialog of the first course card (the demo is read-only, so it shows the list, the grade and the
// projection without buttons); the scan runs with the dialog open.
async function openAssessments(page) {
  await page.locator('.cc-assessments-btn').first().click();
  await page.locator('dialog .as-modal .as-result').waitFor();
}
