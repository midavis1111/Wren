import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig } from '@playwright/test';

// Browser tests run against the real backend serving the built front end (npm run test:e2e builds first).
const port = Number(process.env.WREN_E2E_PORT ?? 5199);
const baseURL = `http://localhost:${port}`;

// The test server posts made-up sessions: it saves its board in a fresh folder, never Mike's real one, and has
// no process check (which would drop sessions that have no Claude Code process).
const dataFolder = mkdtempSync(join(tmpdir(), 'wren-e2e-'));

// Pop-ups, the Waiting count and the source's health are shared by every window, so those tests run on their
// own, one at a time, after the rest.
const sharedBoard = /shared-board\.spec\.ts/;

export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  reporter: 'list',
  use: {
    baseURL,
    // Mike's own browser, so no Playwright browser download is needed.
    channel: 'msedge',
  },
  projects: [
    { name: 'pages', testIgnore: sharedBoard },
    { name: 'shared board', testMatch: sharedBoard, fullyParallel: false, workers: 1, dependencies: ['pages'] },
  ],
  webServer: {
    command: `dotnet run --project ../src/Wren.Server -- --Wren:Port=${port} --Wren:Ops:CheckProcesses=false --Wren:Ops:DataFolder="${dataFolder}"`,
    url: `${baseURL}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
  },
});
