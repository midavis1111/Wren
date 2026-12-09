import { expect, test, type Page } from '@playwright/test';
import { reaches } from './readOnlyTeardown';

// Settings against the real host: nothing here is faked in the browser. The host is started with GitHub and AWS
// pointed at e2e/fakeCloud.mjs on loopback, and AWS signs in through a profile file of made-up keys (playwright.config.ts).
// These tests add accounts to the one real host, so they run on their own, after the rest, and remove what they add.

const NORMAL = { width: 1600, height: 1000 };
// The one token the fake GitHub accepts (fakeCloud.mjs).
const TOKEN = 'github_pat_11E2ETEST0123456789_abcdefghijklmnopqrstuvwxyz0Zq4M';

async function paste(page: Page, text: string) {
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.evaluate((value) => navigator.clipboard.writeText(value), text);
  await page.keyboard.press('Control+V');
}

test('on the real host: add a GitHub account and an AWS account, then remove them; nothing loads from outside', async ({ page }) => {
  // Eval 13: this run must see Wren read the fake GitHub and AWS.
  await reaches('github');
  await reaches('aws');
  const outside: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.hostname !== 'localhost') outside.push(request.url());
  });
  await page.setViewportSize(NORMAL);
  await page.goto('/settings');
  const main = page.getByRole('main');
  await expect(main.getByText('Ops is empty because nothing is connected yet.')).toBeVisible();

  // GitHub: paste the token, watch the check, then only its last four characters show.
  await main.getByRole('button', { name: 'Connect GitHub' }).click();
  const github = page.getByRole('dialog', { name: 'Add an account' });
  await github.getByLabel('Read-only token').focus();
  await paste(page, TOKEN);
  await github.getByRole('button', { name: 'Check and save' }).click();
  await expect(github.getByText('Connected as e2e-user')).toBeVisible();
  await expect(github.getByText('Saved on this PC, ending …Zq4M. Wren won’t show it again.')).toBeVisible();
  await expect(github.getByLabel('Name')).toHaveValue('GitHub · e2e-user');
  expect(await page.content()).not.toContain(TOKEN);
  await github.getByRole('button', { name: 'Done' }).click();

  const accounts = main.getByRole('region', { name: 'Accounts' });
  await expect(accounts.getByRole('link', { name: /GitHub · e2e-user/ })).toBeVisible();

  // AWS: pick the profile the host found on this PC, then the check's result.
  await accounts.getByRole('button', { name: 'Add an account' }).click();
  const aws = page.getByRole('dialog', { name: 'Add an account' });
  await aws.getByRole('button', { name: /AWS/ }).click();
  await expect(aws.getByLabel('Profile')).toHaveValue('e2e-ops');
  await expect(aws.getByLabel('Region')).toHaveValue('us-east-1');
  await aws.getByLabel('Name').fill('AWS · e2e');
  await aws.getByRole('button', { name: 'Check and save' }).click();
  await expect(aws.getByText('Connected to account 4821 0937 1156')).toBeVisible();
  await expect(aws.getByText('2 in us-east-1', { exact: false })).toBeVisible();
  await aws.getByRole('button', { name: 'Done' }).click();
  await expect(accounts.getByRole('link', { name: /AWS · e2e/ })).toBeVisible();

  // The host keeps them, and its answer never carries the token.
  // (Read from the page: the host only answers its own front end.)
  const text = await page.evaluate(async () => (await fetch('/api/settings')).text());
  expect(text).not.toContain(TOKEN);
  expect(text).not.toContain('AKIAE2ETESTKEY00000');
  expect(JSON.parse(text).accounts).toHaveLength(2);

  // Remove both from their own pages, each after being asked.
  for (const name of ['GitHub · e2e-user', 'AWS · e2e']) {
    await page.goto('/settings');
    await main.getByRole('region', { name: 'Accounts' }).getByRole('link', { name: new RegExp(name) }).click();
    await expect(main.getByRole('heading', { name })).toBeVisible();
    await main.getByRole('button', { name: 'Remove' }).click();
    const confirm = page.getByRole('dialog', { name: `Remove ${name}?` });
    await expect(confirm).toBeVisible();
    await confirm.getByRole('button', { name: 'Remove' }).click();
    await expect(page).toHaveURL(/\/settings$/);
  }
  await expect(main.getByText('Ops is empty because nothing is connected yet.')).toBeVisible();
  expect(outside).toEqual([]);
});

test('on the real host: tick a repo, reorder its deploy branches, and both survive a reload', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  await page.goto('/settings');
  const main = page.getByRole('main');

  // Connect GitHub (the fake lists three repos, each with main and production on its remote).
  await main.getByRole('button', { name: 'Connect GitHub' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add an account' });
  await dialog.getByLabel('Read-only token').focus();
  await paste(page, TOKEN);
  await dialog.getByRole('button', { name: 'Check and save' }).click();
  await expect(dialog.getByText('Connected as e2e-user')).toBeVisible();
  await dialog.getByRole('button', { name: 'Done' }).click();

  // Tick a repo and save: its page opens with the deploy branches the host found.
  await page.goto('/settings?pick');
  await page.locator('label.pick-row', { hasText: 'order-export' }).click();
  await main.getByRole('button', { name: 'Save' }).click();
  await expect(page).toHaveURL(/\/settings\?repo=order-export/);
  const names = page.locator('ol.repo-rows .repo-branch-name');
  await expect(names).toHaveText(['main', 'production']);

  // Reorder: production moves up.
  await page.locator('ol.repo-rows li', { hasText: 'production' }).getByRole('button', { name: 'Move up' }).click();
  await expect(names).toHaveText(['production', 'main']);

  // A reload reads both back from the host: still watched, in the new order.
  await page.reload();
  await expect(names).toHaveText(['production', 'main']);
  await page.goto('/settings?pick');
  await expect(page.getByRole('checkbox', { name: 'order-export' })).toBeChecked();

  // Untick it: the list updates and survives a reload too.
  await page.locator('label.pick-row', { hasText: 'order-export' }).click();
  await main.getByRole('button', { name: 'Save' }).click();
  await expect(page).toHaveURL(/\/settings$/);
  await page.goto('/settings?pick');
  await expect(page.getByRole('checkbox', { name: 'order-export' })).not.toBeChecked();

  // Remove the account the test added.
  await page.goto('/settings');
  await main.getByRole('region', { name: 'Accounts' }).getByRole('link', { name: /GitHub · e2e-user/ }).click();
  await main.getByRole('button', { name: 'Remove' }).click();
  await page.getByRole('dialog', { name: 'Remove GitHub · e2e-user?' }).getByRole('button', { name: 'Remove' }).click();
  await expect(page).toHaveURL(/\/settings$/);
});

test('on the real host: leave out a pipeline the check found, and it stays left out after a reload', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  await page.goto('/settings');
  const main = page.getByRole('main');

  // Connect GitHub, then AWS (the fake's two pipelines both build order-export).
  await main.getByRole('button', { name: 'Connect GitHub' }).click();
  const github = page.getByRole('dialog', { name: 'Add an account' });
  await github.getByLabel('Read-only token').focus();
  await paste(page, TOKEN);
  await github.getByRole('button', { name: 'Check and save' }).click();
  await expect(github.getByText('Connected as e2e-user')).toBeVisible();
  await github.getByRole('button', { name: 'Done' }).click();

  const accounts = main.getByRole('region', { name: 'Accounts' });
  await accounts.getByRole('button', { name: 'Add an account' }).click();
  const aws = page.getByRole('dialog', { name: 'Add an account' });
  await aws.getByRole('button', { name: /AWS/ }).click();
  await aws.getByLabel('Name').fill('AWS · e2e');
  await aws.getByRole('button', { name: 'Check and save' }).click();
  await expect(aws.getByText('Connected to account 4821 0937 1156')).toBeVisible();
  await aws.getByRole('button', { name: 'Done' }).click();

  // Tick order-export, then check it now, so the pipelines are read before the page looks for them.
  await page.goto('/settings?pick');
  await page.locator('label.pick-row', { hasText: 'order-export' }).click();
  await main.getByRole('button', { name: 'Save' }).click();
  await expect(page).toHaveURL(/\/settings\?repo=order-export/);
  await main.getByRole('button', { name: 'Check now' }).first().click();

  const pipelines = main.getByRole('region', { name: 'Pipelines' });
  const production = pipelines.getByRole('listitem').filter({ hasText: 'e2e-deploy-production' });
  const staging = pipelines.getByRole('listitem').filter({ hasText: 'e2e-deploy-staging' });
  await expect(production).toContainText('Builds production · 3 stages, one waits for your approval');
  await expect(staging).toContainText('Builds main · 2 stages');

  // Leave out production: it shows as left out, staging doesn't, and a reload reads that back from the host.
  await pipelines.getByRole('button', { name: 'Leave out e2e-deploy-production' }).click();
  await expect(production.getByText('Left out')).toBeVisible();
  await expect(staging.getByText('Left out')).toHaveCount(0);
  await page.reload();
  await expect(production.getByText('Left out')).toBeVisible();
  await expect(pipelines.getByRole('button', { name: 'Include e2e-deploy-production' })).toBeVisible();

  // A fresh check doesn't bring it back.
  await main.getByRole('button', { name: 'Check now' }).first().click();
  await expect(main.getByRole('button', { name: 'Check now' }).first()).toBeEnabled();
  await page.reload();
  await expect(production.getByText('Left out')).toBeVisible();

  // Stop watching the repo and remove both accounts the test added.
  await page.goto('/settings?pick');
  await page.locator('label.pick-row', { hasText: 'order-export' }).click();
  await main.getByRole('button', { name: 'Save' }).click();
  await expect(page).toHaveURL(/\/settings$/);
  for (const name of ['GitHub · e2e-user', 'AWS · e2e']) {
    await page.goto('/settings');
    await main.getByRole('region', { name: 'Accounts' }).getByRole('link', { name: new RegExp(name) }).click();
    await main.getByRole('button', { name: 'Remove' }).click();
    await page.getByRole('dialog', { name: `Remove ${name}?` }).getByRole('button', { name: 'Remove' }).click();
    await expect(page).toHaveURL(/\/settings$/);
  }
});
