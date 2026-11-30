import { expect, test } from '@playwright/test';

test('the backend serves the built app, which reaches the API', async ({ page }) => {
  await page.goto('/');

  await expect(page).toHaveTitle('Wren');
  await expect(page.getByRole('heading', { name: 'Wren' })).toBeVisible();
  await expect(page.getByText('Server: ok')).toBeVisible();
});

test('nothing loads from any host but Wren itself', async ({ page, baseURL }) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.origin !== origin) outside.push(request.url());
  });

  await page.goto('/');
  await page.waitForLoadState('networkidle');

  expect(outside).toEqual([]);
});

test('a web app manifest lets the browser install Wren as an app window', async ({ page, request }) => {
  await page.goto('/');
  const href = await page.locator('link[rel="manifest"]').getAttribute('href');
  expect(href).toBeTruthy();

  const manifest = await (await request.get(href!)).json();
  expect(manifest.name).toBe('Wren');
  expect(manifest.display).toBe('standalone');
  expect(manifest.start_url).toBe('/');

  const sizes = manifest.icons.map((icon: { sizes: string }) => icon.sizes);
  expect(sizes).toEqual(expect.arrayContaining(['192x192', '512x512']));
  for (const icon of manifest.icons as { src: string; type: string }[]) {
    const response = await request.get(icon.src);
    expect(response.ok()).toBe(true);
    expect(response.headers()['content-type']).toContain(icon.type);
  }
});
