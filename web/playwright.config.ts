import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig } from '@playwright/test';

// Browser tests run against the real backend serving the built front end (npm run test:e2e builds first).
const port = Number(process.env.WREN_E2E_PORT ?? 5199);
const baseURL = `http://localhost:${port}`;
// Glance links made by the tests go to a throwaway file, never Mike's own store in local app data.
const glanceLinksPath = join(tmpdir(), 'wren-e2e', `glance-links-${process.pid}.json`);

export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  reporter: 'list',
  use: {
    baseURL,
    // Mike's own browser, so no Playwright browser download is needed.
    channel: 'msedge',
  },
  webServer: {
    command: `dotnet run --project ../src/Wren.Server -- --Wren:Port=${port} "--Wren:GlanceLinksPath=${glanceLinksPath}"`,
    url: `${baseURL}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
  },
});
