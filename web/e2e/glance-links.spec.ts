import { expect, test, type Page } from '@playwright/test';

// Tests run in parallel against one server, so each uses its own device name.
const uniqueName = (label: string) => `${label} ${Date.now()}-${Math.floor(Math.random() * 1e6)}`;

test.use({ permissions: ['clipboard-read', 'clipboard-write'] });

async function makeLink(page: Page, device: string) {
  await page.getByRole('button', { name: 'New Glance link' }).click();
  const dialog = page.getByRole('dialog', { name: 'New Glance link' });
  await dialog.getByLabel('Device name').fill(device);
  await dialog.getByRole('button', { name: 'Make link' }).click();
  return page.getByRole('dialog', { name: 'Copy this link now' });
}

test('Settings makes a link, shows it once with a copy action, then lists the device without the key', async ({ page, baseURL }) => {
  const device = uniqueName('Xeneon Edge');
  await page.goto('/settings/glance-links');

  const shown = await makeLink(page, device);
  await expect(shown.getByText('This is the only time the full link is shown.')).toBeVisible();
  const link = await shown.getByLabel('Glance link').inputValue();
  expect(link).toMatch(new RegExp(`^${baseURL}/ops#k=[A-Za-z0-9_-]{43,}$`));
  const key = link.split('#k=')[1];

  await shown.getByRole('button', { name: 'Copy link' }).click();
  await expect(shown.getByText('Copied')).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(link);

  await expect(shown.getByRole('button', { name: 'Done' })).toBeDisabled();
  await shown.getByLabel('I’ve saved the link').check();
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

test('Tab stays inside the new-link dialog, and closing it gives focus back to its button', async ({ page }) => {
  await page.goto('/settings/glance-links');
  const opener = page.getByRole('button', { name: 'New Glance link' });
  await opener.click();
  const dialog = page.getByRole('dialog', { name: 'New Glance link' });
  await expect(dialog.getByLabel('Device name')).toBeFocused();

  // Device name, Cancel, then Make link (disabled controls are skipped), then back to the start.
  await dialog.getByLabel('Device name').fill('x');
  for (const next of ['Cancel', 'Make link']) {
    await page.keyboard.press('Tab');
    await expect(dialog.getByRole('button', { name: next })).toBeFocused();
  }
  await page.keyboard.press('Tab');
  await expect(dialog.getByLabel('Device name')).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(dialog.getByRole('button', { name: 'Make link' })).toBeFocused();

  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(opener).toBeFocused();
});

test('turning a link off asks for confirmation first, then shows it off', async ({ page }) => {
  const device = uniqueName('Old tablet');
  await page.goto('/settings/glance-links');
  const shown = await makeLink(page, device);
  await shown.getByLabel('I’ve saved the link').check();
  await shown.getByRole('button', { name: 'Done' }).click();

  const row = page.getByRole('row', { name: new RegExp(device) });
  await row.getByRole('button', { name: `Turn off ${device}` }).click();

  const confirm = page.getByRole('alertdialog', { name: `Turn off “${device}”?` });
  await expect(confirm).toBeVisible();
  await confirm.getByRole('button', { name: 'Keep it on' }).click();
  await expect(row.getByRole('cell', { name: 'On', exact: true })).toBeVisible();

  await row.getByRole('button', { name: `Turn off ${device}` }).click();
  await confirm.getByRole('button', { name: 'Turn off', exact: true }).click();
  await expect(row.getByRole('cell', { name: 'Off', exact: true })).toBeVisible();
  await expect(row.getByRole('button')).toHaveCount(0);
  await expect(row.getByText('Can’t be undone')).toBeVisible();
});
