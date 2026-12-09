import { expect, test, type Page } from '@playwright/test';
import { LAYOUTS, postEvent } from './opsEvents';
import { reaches } from './readOnlyTeardown';

// Ops's polled sources against the real host (#29). Local git reads a real repo the config made in the test's own
// folder (e2e-org/wren: one uncommitted file, one unpushed commit, a worktree on issue-7). These tests watch a repo
// on the one real host, so they run on their own, after the rest, and undo what they set up.

const TOKEN = 'github_pat_11E2ETEST0123456789_abcdefghijklmnopqrstuvwxyz0Zq4M';
const REPO = 'e2e-org/wren';

async function paste(page: Page, text: string) {
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.evaluate((value) => navigator.clipboard.writeText(value), text);
  await page.keyboard.press('Control+V');
}

async function connectGitHub(page: Page) {
  await page.goto('/settings');
  const main = page.getByRole('main');
  await main.getByRole('button', { name: 'Connect GitHub' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add an account' });
  await dialog.getByLabel('Read-only token').focus();
  await paste(page, TOKEN);
  await dialog.getByRole('button', { name: 'Check and save' }).click();
  await expect(dialog.getByText('Connected as e2e-user')).toBeVisible();
  await dialog.getByRole('button', { name: 'Done' }).click();
}

async function tick(page: Page, repo: RegExp | string) {
  await page.goto('/settings?pick');
  await page.locator('label.pick-row', { hasText: repo }).click();
  await page.getByRole('main').getByRole('button', { name: 'Save' }).click();
}

async function watchWren(page: Page) {
  await connectGitHub(page);
  await tick(page, /^wren/);
  await expect(page).toHaveURL(/\/settings\?repo=/);
}

async function removeAccount(page: Page, name: string) {
  const main = page.getByRole('main');
  await page.goto('/settings');
  await main.getByRole('link', { name: new RegExp(name) }).first().click();
  await main.getByRole('button', { name: 'Remove' }).click();
  await page.getByRole('dialog', { name: `Remove ${name}?` }).getByRole('button', { name: 'Remove' }).click();
  await expect(page).toHaveURL(/\/settings$/);
}

async function unwatch(page: Page) {
  await tick(page, /^wren/);
  await expect(page).toHaveURL(/\/settings$/);
  // With one account and nothing watched, Settings shows the account on its own, not in an Accounts list.
  await removeAccount(page, 'GitHub · e2e-user');
}

test('Local git and GitHub: a real repo on this PC shows its folders and counts, and its run on the session branch shows its job and step, in both layouts', async ({ page, request }) => {
  // Signing in, watching and undoing it all take a while on top of the reads.
  test.setTimeout(90_000);
  // Eval 13: this run must see Wren read the fake GitHub.
  await reaches('github');
  await watchWren(page);
  // A session in the worktree, so it shows as busy.
  await postEvent(request, 'UserPromptSubmit', 'e2e-local-git', REPO, 'issue-7', { prompt: 'Build issue 7' });

  for (const [layout, size] of LAYOUTS) {
    await page.setViewportSize(size);
    await page.goto(`/ops?repo=${encodeURIComponent(REPO)}`);
    const section = page.getByRole('region', { name: 'On this PC' });
    const rows = section.getByRole('listitem');
    // Read within about 10 seconds of the repo being watched.
    await expect(rows).toHaveCount(2, { timeout: 15_000 });
    await expect(rows.nth(0)).toContainText('main');
    await expect(rows.nth(0)).toContainText('1 uncommitted · 1 unpushed · 1 ahead, 0 behind main');
    await expect(rows.nth(1)).toContainText('issue-7 worktree');
    await expect(rows.nth(1)).toContainText('session here');
    await expect(section).toContainText('Ahead and behind as of your last fetch');
    if (layout === 'normal') await expect(page.getByRole('list', { name: 'Sources' }).getByRole('listitem').nth(1)).toHaveText('Local git · live');
    // The fake GitHub has one run going on issue-7, the session's branch: read every 2 seconds here.
    const actions = page.getByRole('region', { name: 'GitHub Actions' });
    await expect(actions).toContainText('build · Unit tests, step 3 of 4', { timeout: 15_000 });
    await expect(actions).toContainText('ci.yml · issue-7');
  }

  // The dashboard's source pill says the same, on a normal window (the Edge has no pills, #48).
  await page.setViewportSize(LAYOUTS[0][1]);
  await page.goto('/ops');
  await expect(page.getByRole('list', { name: 'Sources' }).getByRole('listitem').nth(1)).toHaveText('Local git · live');

  await postEvent(request, 'SessionEnd', 'e2e-local-git', REPO, 'issue-7');
  await unwatch(page);
});

test('AWS: a running and a failed pipeline show their stages, and the failed build’s last 20 log lines open in the drill-down, in both layouts', async ({ page }) => {
  test.setTimeout(90_000);
  // Eval 13: this run must see Wren read the fake GitHub and AWS.
  await reaches('github');
  await reaches('aws');
  const main = page.getByRole('main');
  // Settings at the normal size, where Accounts has its Add an account button.
  await page.setViewportSize(LAYOUTS[0][1]);
  await connectGitHub(page);
  await main.getByRole('region', { name: 'Accounts' }).getByRole('button', { name: 'Add an account' }).click();
  const aws = page.getByRole('dialog', { name: 'Add an account' });
  await aws.getByRole('button', { name: /AWS/ }).click();
  await aws.getByLabel('Name').fill('AWS · e2e');
  await aws.getByRole('button', { name: 'Check and save' }).click();
  await expect(aws.getByText('Connected to account 4821 0937 1156')).toBeVisible();
  await aws.getByRole('button', { name: 'Done' }).click();
  // order-export is built by both fake pipelines: staging from main, production from production.
  await tick(page, 'order-export');
  await expect(page).toHaveURL(/\/settings\?repo=order-export/);

  for (const [layout, size] of LAYOUTS) {
    await page.setViewportSize(size);
    await page.goto(`/ops?repo=${encodeURIComponent('e2e-org/order-export')}`);
    const section = page.getByRole('region', { name: 'Pipeline' });
    // Read every 2 seconds here, once the pipeline check has bound them.
    await expect(section).toContainText('e2e-deploy-staging · Stage 2 of 2', { timeout: 20_000 });
    await expect(section).toContainText('main · Order export retries · e2e7c0f');
    await expect(section).toContainText('e2e-deploy-production · Failed at Deploy');
    await expect(section).toContainText('Build terminated with state: FAILED');
    await section.getByText('Last 20 lines of the build log').click();
    const log = section.getByLabel('e2e-deploy-production build log');
    await expect(log).toBeVisible();
    await expect(log).toContainText('[Container] e2e build log line 25');
    expect((await log.textContent())?.split('\n')[0]).toBe('[Container] e2e build log line 6');
    // It opens at its end, where the lines that say why the build failed are.
    expect(await log.evaluate((pre) => pre.scrollHeight > pre.clientHeight && pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 1)).toBe(true);
    if (layout === 'normal') await expect(page.getByRole('list', { name: 'Sources' }).getByRole('listitem').nth(3)).toHaveText('AWS · live');
  }

  await page.setViewportSize(LAYOUTS[0][1]);
  await tick(page, 'order-export');
  await expect(page).toHaveURL(/\/settings$/);
  await removeAccount(page, 'AWS · e2e');
  await removeAccount(page, 'GitHub · e2e-user');
});
