import { expect, test } from '@playwright/test';

test('the backend serves the built app, which reaches the API and lands on JSON the first time', async ({ page }) => {
  await page.goto('/');

  await expect(page).toHaveTitle('Wren');
  await expect(page).toHaveURL(/\/utilities\/json$/);
  await expect(page.getByRole('heading', { level: 1, name: 'JSON' })).toBeVisible();
  // The health check answered, so nothing says the page is stale.
  await page.waitForLoadState('networkidle');
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('nothing loads from any host but Wren itself, fonts included', async ({ page, baseURL }) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  const fonts: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.origin !== origin) outside.push(request.url());
    if (request.resourceType() === 'font') fonts.push(request.url());
  });

  await page.goto('/');
  await page.waitForLoadState('networkidle');
  await page.evaluate(() => document.fonts.ready);

  expect(outside).toEqual([]);
  expect(await page.evaluate(() => document.fonts.check('16px "Inter Variable"'))).toBe(true);
  expect(fonts.length).toBeGreaterThan(0);
  for (const font of fonts) expect(new URL(font).origin).toBe(origin);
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

test('opening Wren again lands on the last tool used', async ({ page }) => {
  await page.goto('/utilities/json');
  await expect(page.getByRole('heading', { level: 1, name: 'JSON' })).toBeVisible();
  expect(await page.evaluate(() => localStorage.getItem('wren:last-tool'))).toBe('/utilities/json');

  await page.goto('/');

  await expect(page).toHaveURL(/\/utilities\/json$/);
});

test('when the server stops answering, the normal layout says so with the time it was last heard', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.route('**/api/health', (route) => route.abort());

  await page.goto('/utilities/json');

  const banner = page.getByRole('alert');
  await expect(banner).toContainText('Not connected to Wren');
  await expect(banner).toContainText(/Showing status from \d{1,2}:\d{2} [AP]M/);

  await page.unroute('**/api/health');
  await banner.getByRole('button', { name: 'Retry now' }).click();
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('when the server stops answering, the strip dims the board and shows the time large', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.route('**/api/health', (route) => route.abort());

  await page.goto('/ops');

  const panel = page.getByRole('alert');
  await expect(panel).toContainText('Stale since');
  await expect(panel).toContainText(/\d{1,2}:\d{2} [AP]M/);
  await expect(page.locator('.strip-board')).toHaveCSS('opacity', '0.28');
});

test('in Utilities on the strip, a stopped server shows only the banner, and the board stays usable', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.route('**/api/health', (route) => route.abort());

  await page.goto('/utilities/json');

  const banner = page.getByRole('alert');
  await expect(banner).toContainText('Not connected to Wren');
  await expect(banner).not.toContainText('Stale since');
  await expect(page.locator('.strip-board')).toHaveCSS('opacity', '1');
  await expect(page.locator('.stale-overlay')).toHaveCount(0);

  // Across the top of the content, right of the 88px rail, 64px tall, with Retry now at least 48px.
  const box = (await banner.boundingBox())!;
  expect(box.x).toBe(88);
  expect(box.y).toBe(0);
  expect(box.width).toBe(2560 - 88);
  expect(box.height).toBe(64);
  expect((await banner.getByRole('button', { name: 'Retry now' }).boundingBox())!.height).toBeGreaterThanOrEqual(48);
});
