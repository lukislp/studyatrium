// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

// A signed-in browser session on the published server in demo mode (playwright.config.mjs starts it when
// SERVER_PUBLISH_DIR is set: SQLite, wiped and seeded with the demo account and its sample data at every start).
// The demo instance signs the visitor in on /login by itself, so no credential is involved anywhere in the tests.

export const demoUrl = process.env.DEMO_BASE_URL;

export async function openDemo(browser, options = {}) {
  const context = await browser.newContext({
    baseURL: demoUrl,
    locale: 'de-DE',
    serviceWorkers: 'block',
    // The server runs behind a TLS proxy in every deployment and redirects plain HTTP; the proxy's header says
    // the request came in over HTTPS (loopback is a trusted proxy, ForwardedHeadersConfig).
    extraHTTPHeaders: { 'X-Forwarded-Proto': 'https' },
    ...options,
  });
  const page = await context.newPage();
  await page.goto('/login');
  await page.waitForURL((url) => !url.pathname.startsWith('/login'), { timeout: 60_000 });
  return { context, page };
}
