// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

import { defineConfig } from '@playwright/test';

const port = Number(process.env.PORT ?? 5099);

// The signed-in pages (text-scale-pages.spec.mjs) need the real server: `dotnet publish src/StudyLife.Server`
// into SERVER_PUBLISH_DIR, started here in demo mode on SQLite (a throwaway database inside that directory,
// wiped and seeded with the demo account at every start). Without SERVER_PUBLISH_DIR those tests are skipped.
const serverPublishDir = process.env.SERVER_PUBLISH_DIR;
const demoPort = Number(process.env.DEMO_PORT ?? 5199);
if (serverPublishDir) process.env.DEMO_BASE_URL = `http://127.0.0.1:${demoPort}`;

const staticHost = {
  command: 'node serve.mjs',
  url: `http://127.0.0.1:${port}/login`,
  reuseExistingServer: !process.env.CI,
  env: { PORT: String(port), CLIENT_PUBLISH_DIR: process.env.CLIENT_PUBLISH_DIR ?? '../../publish-client' },
};

const demoServer = serverPublishDir && {
  command: 'dotnet StudyLife.Server.dll',
  cwd: serverPublishDir,
  // The port, not a URL: plain HTTP is redirected to HTTPS (the proxy's port), which a URL check would follow.
  port: demoPort,
  timeout: 180_000,
  reuseExistingServer: !process.env.CI,
  env: {
    ASPNETCORE_URLS: `http://127.0.0.1:${demoPort}`,
    ASPNETCORE_ENVIRONMENT: 'Production',
    DEMO_MODE: 'true',
    DEMO_MODE_CONFIRM_DATA_LOSS: 'yes-delete-all-data',
  },
};

export default defineConfig({
  testDir: '.',
  testMatch: '*.spec.mjs',
  // The WebAssembly runtime boots in every fresh page; allow it a generous start.
  timeout: 90_000,
  expect: { timeout: 30_000 },
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['github']] : 'list',
  use: {
    baseURL: `http://127.0.0.1:${port}`,
    // The system Chrome (preinstalled on GitHub's ubuntu runners and on developer machines): no browser
    // download, so CI needs no extra network access. Set A11Y_BROWSER_CHANNEL= (empty) to use
    // Playwright's own Chromium after `npx playwright install chromium`.
    channel: process.env.A11Y_BROWSER_CHANNEL ?? 'chrome',
    serviceWorkers: 'block',
  },
  webServer: demoServer ? [staticHost, demoServer] : [staticHost],
});