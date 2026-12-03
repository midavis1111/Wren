import { expect, test, type Page } from '@playwright/test';
import { fakeSettings } from './settingsFake';

// Settings runs against an in-memory /api/settings (settingsFake.ts) so every state can be shown. The real host,
// with GitHub and AWS faked on loopback, is settings-real.spec.ts.

const NORMAL = { width: 1600, height: 1000 };

/** Pastes text into the focused field the way Mike would: through the clipboard and Ctrl V. */
async function paste(page: Page, text: string) {
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.evaluate((value) => navigator.clipboard.writeText(value), text);
  await page.keyboard.press('Control+V');
}

test('day one: connect GitHub with a pasted token, then AWS with a profile on this PC', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  const fake = await fakeSettings(page, { scenario: 'dayOne' });
  await page.goto('/settings');
  const main = page.getByRole('main');
  await expect(main.getByText('Ops is empty because nothing is connected yet.')).toBeVisible();

  await main.getByRole('button', { name: 'Connect GitHub' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add an account' });
  // Name starts empty, with a hint; left empty, the check names it.
  await expect(dialog.getByLabel('Name')).toHaveValue('');
  await expect(dialog.getByLabel('Name')).toHaveAttribute('placeholder', 'GitHub · work');
  const token = 'github_pat_11AXQ9z8y7x6w5v4u3t2s1r0qa7Q2';
  await dialog.getByLabel('Read-only token').focus();
  await paste(page, token);
  await expect(dialog.getByLabel('Read-only token')).toHaveValue('github_pat_11AXQ…••••••••…a7Q2');
  // The token itself is never in the page.
  expect(await page.content()).not.toContain(token);

  await dialog.getByRole('button', { name: 'Check and save' }).click();
  await expect(dialog.getByText('The token is read-only')).toBeVisible();
  await expect(dialog.getByText('Connected as mdavis-lh')).toBeVisible();
  expect(fake.calls.find((call) => call.call === 'POST /accounts/github')?.body).toEqual({ name: '', token });
  await expect(dialog.getByLabel('Name')).toHaveValue('GitHub · mdavis-lh');
  await dialog.getByRole('button', { name: 'Done' }).click();

  // Home is no longer day one: the new account is listed.
  const accounts = main.getByRole('region', { name: 'Accounts' });
  await expect(accounts.getByRole('link', { name: /GitHub · mdavis-lh/ })).toBeVisible();

  await accounts.getByRole('button', { name: 'Add an account' }).click();
  const aws = page.getByRole('dialog', { name: 'Add an account' });
  await aws.getByRole('button', { name: /AWS/ }).click();
  await expect(aws.getByLabel('Name')).toHaveAttribute('placeholder', 'AWS · work');
  await aws.getByLabel('Name').fill('AWS · work');
  await expect(aws.getByLabel('Profile')).toHaveValue('lh-ops');
  await expect(aws.getByLabel('Region')).toHaveValue('us-east-1');
  await aws.getByRole('button', { name: 'Check and save' }).click();
  await expect(aws.getByText('Connected to account 4821 0937 1156')).toBeVisible();
  expect(fake.calls.find((call) => call.call === 'POST /accounts/aws')?.body).toEqual({ name: 'AWS · work', profile: 'lh-ops', region: 'us-east-1' });
  await aws.getByRole('button', { name: 'Done' }).click();
  await expect(accounts.getByRole('link', { name: /AWS · work/ })).toBeVisible();
});

test('a failed check says why, one reason at a time, and Check again can pass', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  const fake = await fakeSettings(page, { scenario: 'dayOne', runningPolls: 1 });
  fake.next.github = { kind: 'badToken' };
  await page.goto('/settings');
  await page.getByRole('main').getByRole('button', { name: 'Connect GitHub' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add an account' });
  await dialog.getByLabel('Read-only token').focus();
  await paste(page, 'github_pat_11AXQ9z8y7x6w5v4u3t2s1r0qa7Q2');
  await dialog.getByRole('button', { name: 'Check and save' }).click();

  await expect(dialog.getByRole('alert')).toContainText('Not a token GitHub knows');
  await expect(dialog.getByRole('alert')).toHaveCount(1);

  fake.next.github = 'ok';
  await dialog.getByRole('button', { name: 'Check again' }).click();
  await expect(dialog.getByText('Connected as mdavis-lh')).toBeVisible();
});

test('pick repos: tick one, save, and its page opens', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  const fake = await fakeSettings(page);
  await page.goto('/settings?pick');
  const main = page.getByRole('main');

  const box = main.getByRole('checkbox', { name: 'order-export-lambda' });
  await expect(box).not.toBeChecked();
  await box.check();
  await main.getByRole('button', { name: 'Save' }).click();

  await expect(page).toHaveURL(/\/settings\?repo=order-export-lambda$/);
  const saved = fake.calls.find((call) => call.call === 'PUT /watched')?.body as { repos: string[] };
  expect(saved.repos).toContain('laurens-hope/order-export-lambda');
  expect(saved.repos).toHaveLength(9);
  await expect(main.getByRole('heading', { name: 'order-export-lambda' })).toBeVisible();
});

test('a watched repo with no CI and no pipeline says so in both boxes', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  await fakeSettings(page);
  await page.goto(`/settings?repo=${encodeURIComponent('midavis1111/Wren')}`);
  const main = page.getByRole('main');

  await expect(main.getByRole('region', { name: 'Path of work' })).toContainText('No CI · no pipeline');
  await expect(main.getByRole('region', { name: 'Pipelines' })).toContainText('No pipeline builds this repo');
  await expect(main.getByRole('region', { name: 'GitHub Actions workflows' })).toContainText('No workflows in this repo');
});

test('long pipeline names show in full, never cut, in the path and the list at both sizes', async ({ page }) => {
  await fakeSettings(page);
  for (const size of [NORMAL, { width: 2560, height: 720 }]) {
    await page.setViewportSize(size);
    await page.goto(`/settings?repo=${encodeURIComponent('laurens-hope-inventory')}`);
    const names = page.getByRole('main').getByText('laurens-hope-inventory-admin-deploy-production', { exact: true });
    await expect(names.first()).toBeVisible();
    for (const name of await names.all()) {
      const cut = await name.evaluate((element) => element.scrollWidth > element.clientWidth + 1 || getComputedStyle(element).textOverflow === 'ellipsis');
      expect(cut, `cut at ${size.width}`).toBe(false);
    }
  }
});

test('a watched repo: moving a deploy branch saves the new order and shows it', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  const fake = await fakeSettings(page);
  await page.goto(`/settings?repo=${encodeURIComponent('laurens-hope-inventory')}`);
  const rows = page.getByRole('main').locator('.repo-row');
  await expect(rows).toHaveCount(3);
  await expect(rows.nth(1)).toContainText('staging');

  await rows.nth(1).getByRole('button', { name: 'Move down' }).click();

  await expect(rows.nth(1)).toContainText('production');
  await expect(rows.nth(2)).toContainText('staging');
  const saved = fake.calls.filter((call) => call.call === 'PUT /watched/laurens-hope/laurens-hope-inventory/branches').at(-1)?.body;
  expect(saved).toEqual({ branches: ['master', 'production', 'staging'] });
});

test('Ops points to Settings while an account is broken', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  await fakeSettings(page);
  await page.goto('/ops');

  const sources = page.getByRole('main').getByRole('list', { name: 'Sources' });
  await expect(sources.getByRole('link', { name: 'GitHub · work expired' })).toHaveAttribute('href', '/settings?account=gh-work');
  await expect(sources.getByRole('link', { name: 'AWS · personal signed out' })).toBeVisible();
  await expect(page.getByRole('main').getByText(/5 repos have no GitHub work since/)).toBeVisible();
});

test('on the real server with nothing connected, Settings is day one and Ops shows no pointer', async ({ page }) => {
  await page.setViewportSize(NORMAL);
  await page.goto('/settings');
  await expect(page.getByRole('main').getByText('Ops is empty because nothing is connected yet.')).toBeVisible();

  await page.goto('/ops');
  await expect(page.getByRole('main').getByRole('list', { name: 'Sources' })).toContainText('GitHub · not connected yet');
  await expect(page.getByRole('main').getByText('Open Settings')).toHaveCount(0);
});

test('every Settings page loads nothing from outside Wren', async ({ page }) => {
  const outside: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.hostname !== 'localhost') outside.push(request.url());
  });
  await fakeSettings(page);

  for (const size of [NORMAL, { width: 2560, height: 720 }]) {
    await page.setViewportSize(size);
    for (const path of ['/settings', '/settings?account=gh-work', '/settings?account=aws-personal', '/settings?pick', `/settings?repo=${encodeURIComponent('midavis1111/Vermeer')}`]) {
      await page.goto(path);
      await expect(page.getByRole('main')).not.toContainText('Reading Settings…');
      // No page scrolls sideways at either size.
      const main = page.locator('main.main');
      expect(await main.evaluate((element) => element.scrollWidth <= element.clientWidth + 1), `${path} at ${size.width}`).toBe(true);
    }
  }
  expect(outside).toEqual([]);
});
