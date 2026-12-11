import { execFileSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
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

// A real repo on this PC for Local git (#30): a clone of a bare origin named e2e-org/wren, both in the test's own
// folder, with one uncommitted file, one unpushed commit and a worktree. The host looks for repos only there.
const reposFolder = join(dataFolder, 'repos');
const origin = join(dataFolder, 'remotes', 'e2e-org', 'wren.git');
const git = (folder: string, ...args: string[]) =>
  execFileSync('git', ['-C', folder, '-c', 'user.name=e2e', '-c', 'user.email=e2e@example.com', ...args], { stdio: 'pipe' });
// Workers read this file too, but only the main process starts the host, so only it makes the repo.
if (process.env.TEST_WORKER_INDEX === undefined) {
  mkdirSync(origin, { recursive: true });
  git(origin, 'init', '--bare', '-b', 'main');
  const clone = join(reposFolder, 'wren');
  mkdirSync(clone, { recursive: true });
  git(clone, 'init', '-b', 'main');
  git(clone, 'remote', 'add', 'origin', pathToFileURL(origin).href);
  git(clone, 'commit', '--allow-empty', '-m', 'first');
  git(clone, 'push', '-u', 'origin', 'main', 'main:production');
  git(clone, 'fetch', 'origin');
  git(clone, 'commit', '--allow-empty', '-m', 'not pushed');
  git(clone, 'worktree', 'add', join(reposFolder, 'wren-issue-7'), '-b', 'issue-7');
  writeFileSync(join(clone, 'notes.txt'), 'uncommitted');
}

// Pop-ups, the Waiting count and the source's health are shared by every window, so those tests run on their
// own, one at a time, after the rest. So do the tests that add accounts to the real host, and test mode's, which
// swaps every window to simulated data. So do the Edge's Ask cards: a card disarms whenever it moves, so another
// test's column coming or going beside it can swallow the tap (and their columns narrow everyone else's).
const sharedBoard = /(shared-board|settings-real|ops-sources|test-mode|ops-asks|ops-edge|ops-deploy)\.spec\.ts/;

export default defineConfig({
  testDir: './e2e',
  // Eval 13 (#48): once the whole run is over, check Wren only ever read GitHub and AWS.
  globalTeardown: './e2e/readOnlyTeardown.ts',
  fullyParallel: true,
  reporter: 'list',
  use: {
    baseURL,
    // Mike's own browser, so no Playwright browser download is needed.
    channel: 'msedge',
    // A normal window: under 760px tall is the Edge's strip (#48), which a test asks for by setting 2560×720 itself.
    viewport: { width: 1600, height: 1000 },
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
        `dotnet run --project ../src/Wren.Server -- --Wren:Port=${port} --Wren:Ops:CheckProcesses=false --Wren:Ops:GitHubInterval=00:00:02 --Wren:Ops:AwsInterval=00:00:02 --Wren:Ops:DataFolder="${dataFolder}"` +
        ` --Wren:GitHub:ApiUrl=http://127.0.0.1:${fakePort} --Wren:Aws:ServiceUrl=http://127.0.0.1:${fakePort}` +
        ` --Wren:Aws:CredentialsFile="${join(awsFolder, 'credentials')}" --Wren:Folders:Roots:0="${reposFolder}"`,
      url: `${baseURL}/api/health`,
      reuseExistingServer: false,
      timeout: 120_000,
    },
  ],
});
