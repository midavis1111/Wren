import { mkdirSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig } from '@playwright/test';

// Browser tests run against the real backend serving the built front end (npm run test:e2e builds first).
const port = Number(process.env.WREN_E2E_PORT ?? 5199);
const baseURL = `http://localhost:${port}`;

// The test server posts made-up sessions: it saves its board in a fresh folder, never Mike's real one, and has
// no process check (which would drop sessions that have no Claude Code process).
const dataFolder = mkdtempSync(join(tmpdir(), 'wren-e2e-'));

// GitHub and AWS are faked on one loopback port (e2e/fakeCloud.mjs); Wren is pointed at it. AWS is signed in
// through a profile file of made-up keys in the test's own folder, never ~/.aws.
const fakePort = Number(process.env.WREN_E2E_FAKE_PORT ?? 5198);
const awsFolder = join(dataFolder, 'aws');
mkdirSync(awsFolder, { recursive: true });
writeFileSync(join(awsFolder, 'credentials'), '[e2e-ops]\naws_access_key_id = AKIAE2ETESTKEY00000\naws_secret_access_key = e2eTestSecretNotReal0000000000000000000000\n');
writeFileSync(join(awsFolder, 'config'), '[profile e2e-ops]\nregion = us-east-1\n');

// Pop-ups, the Waiting count and the source's health are shared by every window, so those tests run on their
// own, one at a time, after the rest. So do the tests that add accounts to the real host.
const sharedBoard = /(shared-board|settings-real)\.spec\.ts/;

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
  webServer: [
    {
      command: `node e2e/fakeCloud.mjs ${fakePort}`,
      url: `http://127.0.0.1:${fakePort}/api/health`,
      reuseExistingServer: false,
    },
    {
      command:
        `dotnet run --project ../src/Wren.Server -- --Wren:Port=${port} --Wren:Ops:CheckProcesses=false --Wren:Ops:DataFolder="${dataFolder}"` +
        ` --Wren:GitHub:ApiUrl=http://127.0.0.1:${fakePort} --Wren:Aws:ServiceUrl=http://127.0.0.1:${fakePort}` +
        ` --Wren:Aws:CredentialsFile="${join(awsFolder, 'credentials')}"`,
      url: `${baseURL}/api/health`,
      reuseExistingServer: false,
      timeout: 120_000,
    },
  ],
});
