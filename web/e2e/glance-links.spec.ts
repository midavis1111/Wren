import { expect, test } from '@playwright/test';

// Tests run in parallel against one server, so each uses its own device name.
const uniqueName = (label: string) => `${label} ${Date.now()}-${Math.floor(Math.random() * 1e6)}`;

test.use({ permissions: ['clipboard-read', 'clipboard-write'] });

test('Settings creates a link, shows it once with a copy action, then lists the device without the key', async ({ page, baseURL }) => {
  const device = uniqueName('Xeneon Edge');
  await page.goto('/settings/glance-links');

  await page.getByLabel('Device name').fill(device);
  await page.getByRole('button', { name: 'Create link' }).click();

  const shown = page.getByRole('region', { name: `New Glance link for ${device}` });
  await expect(shown.getByText("This link won't be shown again.")).toBeVisible();
  const link = await shown.getByLabel('Glance link').inputValue();
  expect(link).toMatch(new RegExp(`^${baseURL}/ops#k=[A-Za-z0-9_-]{43,}$`));
  const key = link.split('#k=')[1];

  await shown.getByRole('button', { name: 'Copy link' }).click();
  await expect(shown.getByText('Copied')).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(link);

  await shown.getByRole('button', { name: 'Done' }).click();
  await expect(shown).toHaveCount(0);

  const row = page.getByRole('row', { name: new RegExp(device) });
  await expect(row.getByRole('cell', { name: 'On', exact: true })).toBeVisible();
  expect(await page.content()).not.toContain(key);

  // Not retrievable later either: a fresh load lists the device, never the key.
  await page.reload();
  await expect(page.getByRole('row', { name: new RegExp(device) })).toBeVisible();
  expect(await page.content()).not.toContain(key);
});

test('turning a link off asks for confirmation first, then shows it off', async ({ page }) => {
  const device = uniqueName('Old tablet');
  await page.goto('/settings/glance-links');
  await page.getByLabel('Device name').fill(device);
  await page.getByRole('button', { name: 'Create link' }).click();
  await page.getByRole('button', { name: 'Done' }).click();

  const row = page.getByRole('row', { name: new RegExp(device) });
  await row.getByRole('button', { name: `Turn off ${device}` }).click();

  const confirm = page.getByRole('alertdialog', { name: `Turn off ${device}?` });
  await expect(confirm).toBeVisible();
  await confirm.getByRole('button', { name: 'Cancel' }).click();
  await expect(row.getByRole('cell', { name: 'On', exact: true })).toBeVisible();

  await row.getByRole('button', { name: `Turn off ${device}` }).click();
  await confirm.getByRole('button', { name: 'Turn off', exact: true }).click();
  await expect(row.getByRole('cell', { name: 'Off', exact: true })).toBeVisible();
  await expect(row.getByRole('button')).toHaveCount(0);
});
