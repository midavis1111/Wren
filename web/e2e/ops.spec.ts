import { expect, test } from '@playwright/test';

// Ops has no lock (ADR 0001): it opens in every window, in the shell, with no key.
for (const [layout, size] of [
  ['normal', { width: 1600, height: 1000 }],
  ['strip', { width: 2560, height: 720 }],
] as const) {
  test(`${layout} layout: /ops opens in the shell with no key, Ops current, its area empty`, async ({ page }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');

    await expect(page).toHaveURL(/\/ops$/);
    await expect(page).toHaveTitle('Wren');
    await expect(page.locator('link[rel~="icon"]').first()).toHaveCount(1);
    const areas = page.getByRole('navigation', { name: 'Areas' });
    await expect(areas.getByRole('button', { name: 'Ops' })).toHaveAttribute('aria-current', 'page');
    await expect(page.getByRole('main')).toBeEmpty();
  });
}

test('an unbuilt Ops section address opens /ops', async ({ page }) => {
  await page.goto('/ops/aws-pipelines');

  await expect(page).toHaveURL(/\/ops$/);
  await expect(page.getByRole('navigation', { name: 'Areas' })).toBeVisible();
});

test('the Ops API answers Wren’s own page, with no key', async ({ page }) => {
  await page.goto('/ops');

  const answer = await page.evaluate(async () => {
    const response = await fetch('/api/ops');
    return { status: response.status, body: await response.json() };
  });

  expect(answer.status).toBe(200);
  expect(answer.body.title).toBe('Ops');
});

test('on /ops, nothing loads from any host but Wren itself', async ({ page, baseURL }) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.origin !== origin) outside.push(request.url());
  });

  await page.goto('/ops');
  await page.waitForLoadState('networkidle');

  expect(outside).toEqual([]);
});
