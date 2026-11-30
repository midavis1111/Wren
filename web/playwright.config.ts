import { defineConfig } from '@playwright/test';

// Browser tests run against the real backend serving the built front end (npm run test:e2e builds first).
const port = Number(process.env.WREN_E2E_PORT ?? 5199);
const baseURL = `http://localhost:${port}`;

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
    command: `dotnet run --project ../src/Wren.Server -- --Wren:Port=${port}`,
    url: `${baseURL}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
  },
});
