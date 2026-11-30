import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

const opsContent = 'Unlocked. Pipelines, GitHub Actions and cache health will show here.';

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

test('a valid Glance link opens Ops with the placeholder content, and the key never goes in a request address', async ({ page, request, baseURL }) => {
  const { link, key } = await createLink(request, baseURL!, 'Xeneon Edge');

  const urls = await openOps(page, link);

  const main = page.getByRole('main');
  await expect(main.getByRole('heading', { name: 'Ops' })).toBeVisible();
  await expect(main.getByText(opsContent)).toBeVisible();
  expect(urls.length).toBeGreaterThan(0);
  expect(urls.filter((url) => url.includes(key))).toEqual([]);
});

for (const [name, suffix] of [
  ['no key', ''],
  ['a bad key', '#k=not-a-real-key'],
] as const) {
  test(`Ops with ${name} shows nothing at all`, async ({ page }) => {
    await openOps(page, `/ops${suffix}`);

    await expect(page.getByRole('main')).toBeEmpty();
    await expect(page.getByText(opsContent)).toHaveCount(0);
  });
}

test('Ops with the key of a turned-off link shows nothing', async ({ page, request, baseURL }) => {
  const { id, link } = await createLink(request, baseURL!, 'Old tablet');
  const turnOff = await request.post(`/api/settings/glance-links/${id}/turn-off`, { headers: { Origin: baseURL! } });
  expect(turnOff.status()).toBe(200);

  await openOps(page, link);

  await expect(page.getByRole('main')).toBeEmpty();
});
