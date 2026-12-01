import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

/** Makes a Glance link the way Settings does, from Wren's own origin, and returns the full link. */
async function createLink(request: APIRequestContext, baseURL: string, label: string) {
  const response = await request.post('/api/settings/glance-links', {
    headers: { Origin: baseURL },
    data: { deviceName: `${label} ${Date.now()}-${Math.floor(Math.random() * 1e6)}` },
  });
  expect(response.status()).toBe(201);
  const created = (await response.json()) as { id: string; link: string };
  return { ...created, key: created.link.split('#k=')[1] };
}

/** Opens an Ops address and waits for the page to settle, so "shows nothing" is checked after any answer arrived. */
async function openOps(page: Page, address: string) {
  const urls: string[] = [];
  page.on('request', (request) => urls.push(request.url()));
  await page.goto(address);
  await page.waitForLoadState('networkidle');
  return urls;
}

/** A locked Ops page is the same blank dark page every time: no name, text, icon or navigation. */
async function expectBlank(page: Page) {
  await expect(page.locator('body')).toHaveText('');
  await expect(page.locator('#root svg, #root nav, #root img')).toHaveCount(0);
  await expect(page.locator('body')).toHaveCSS('background-color', 'rgb(16, 17, 19)');
}

test('a valid Glance link opens Ops in the shell with its content area empty, and the key never goes in a request address', async ({ page, request, baseURL }) => {
  const { link, key } = await createLink(request, baseURL!, 'Xeneon Edge');
  await page.setViewportSize({ width: 2560, height: 720 });

  const urls = await openOps(page, link);

  const rail = page.getByRole('navigation', { name: 'Areas' });
  await expect(rail.getByRole('button', { name: 'Ops' })).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('main')).toBeEmpty();
  expect(urls.length).toBeGreaterThan(0);
  expect(urls.filter((url) => url.includes(key))).toEqual([]);
});

for (const [name, suffix] of [
  ['no key', ''],
  ['a bad key', '#k=not-a-real-key'],
] as const) {
  test(`Ops with ${name} is a blank dark page`, async ({ page }) => {
    await openOps(page, `/ops${suffix}`);

    await expectBlank(page);
  });
}

test('Ops with the key of a turned-off link is the same blank page', async ({ page, request, baseURL }) => {
  const { id, link } = await createLink(request, baseURL!, 'Old tablet');
  const turnOff = await request.post(`/api/settings/glance-links/${id}/turn-off`, { headers: { Origin: baseURL! } });
  expect(turnOff.status()).toBe(200);

  await openOps(page, link);

  await expectBlank(page);
});
