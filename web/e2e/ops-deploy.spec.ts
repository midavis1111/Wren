import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

/*
 * The deploy progress line (spec #62, #73; Design's "Ops · deploy progress", boards 1-6), played from test mode's
 * Beanstalk deploy events on the Edge strip and the normal page. Test mode swaps every window to simulated data, so this
 * runs in the shared-board project and always leaves test mode off.
 */

const SAME_ORIGIN = { 'Sec-Fetch-Site': 'same-origin' };
const GREEN = 'rgb(95, 203, 138)';
const RED = 'rgb(255, 123, 107)';
const SITE = 'laurens-hope-site-deploy-production';

async function testMode(request: APIRequestContext) {
  expect((await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } })).status()).toBe(200);
}

async function fire(request: APIRequestContext, id: string) {
  expect((await request.post('/api/test/events', { headers: SAME_ORIGIN, data: { id } })).status()).toBe(204);
}

test.afterEach(async ({ request }) => {
  await request.post('/api/test/reset', { headers: SAME_ORIGIN });
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: false } });
});

/** Opens Ops, noting every request that leaves Wren's own origin. */
async function open(page: Page, path: string, width: number, height: number) {
  const requests: string[] = [];
  page.on('request', (request) => requests.push(request.url()));
  await page.setViewportSize({ width, height });
  await page.goto(path);
  await expect(page.getByRole('status', { name: 'Test data' })).toBeVisible();
  const origin = new URL(page.url()).origin;
  return () => requests.filter((url) => !url.startsWith('data:') && new URL(url).origin !== origin);
}

const edgeLine = (page: Page) => page.locator('.edge-line-deploying').filter({ hasText: SITE });

test('on the Edge, a simulated deploy moves through its steps on two lines that never grow', async ({ page, request }) => {
  await testMode(request);
  await fire(request, 'deploy-test-server');
  const outside = await open(page, '/ops', 2560, 720);

  const line = edgeLine(page);
  await expect(line.locator('.edge-line-head')).toContainText('Pipeline');
  await expect(line.locator('.edge-line-word')).toHaveCount(0);
  await expect(line.locator('.deploy-line-row')).toContainText('Step 1 of 5Test server');
  const height = (await line.boundingBox())!.height;
  // The name never wraps: one line, cut if it must be.
  expect(await line.locator('.edge-line-name').evaluate((name) => getComputedStyle(name).whiteSpace)).toBe('nowrap');

  // Its test server comes up, then the next step: 1 of 3, one mark green.
  await fire(request, 'deploy-next-step');
  await fire(request, 'deploy-next-step');
  await expect(line.locator('.deploy-line-row')).toContainText('Step 2 of 5Remaining servers1 of 3');
  await expect(line.locator('.deploy-mark[data-mark="up"]')).toHaveCount(1);
  expect(await line.locator('.deploy-mark[data-mark="up"]').evaluate((mark) => getComputedStyle(mark).backgroundColor)).toBe(GREEN);

  // On to live and cleaning up.
  for (let press = 0; press < 6; press++) await fire(request, 'deploy-next-step');
  await expect(line.locator('.deploy-line-row')).toContainText('Step 4 of 5Live· cleaning up');
  await expect(line.locator('.deploy-count')).toHaveText('2 of 3 old shut down');
  expect(await line.locator('.deploy-live').evaluate((live) => getComputedStyle(live).color)).toBe(GREEN);

  // A finish time, while there's room for it.
  await expect(line.locator('.deploy-finish')).toHaveText(/^done ~\d{1,2}:\d{2} (AM|PM)$/);
  expect(Math.abs((await line.boundingBox())!.height - height)).toBeLessThanOrEqual(1);

  // And complete.
  await fire(request, 'deploy-next-step');
  await fire(request, 'deploy-next-step');
  await expect(line.locator('.deploy-line-row')).toContainText(/^Complete/);
  expect(outside()).toEqual([]);
});

test('on the Edge, a deploy failed on its test server says where and that the old servers are live, with Open at the end; no error', async ({ page, request }) => {
  await testMode(request);
  await fire(request, 'deploy-fails');
  await open(page, '/ops', 2560, 720);

  const line = edgeLine(page);
  await expect(line.locator('.edge-line-time')).toHaveText('after 20 min');
  await expect(line.locator('.deploy-stopped')).toHaveText('Stopped at Test server');
  expect(await line.locator('.deploy-stopped').evaluate((stopped) => getComputedStyle(stopped).color)).toBe(RED);
  await expect(line.locator('.deploy-still-live')).toHaveText('old servers still live');
  await expect(line.locator('.deploy-error')).toHaveCount(0);
  const openLink = line.getByRole('link', { name: `Open ${SITE}` });
  await expect(openLink).toBeVisible();
  // Its touch target reaches 48px, around the 38px Design drew.
  const box = (await openLink.boundingBox())!;
  const target = await openLink.evaluate((link) => {
    const before = getComputedStyle(link, '::before');
    return Number.parseFloat(before.top) * -1 + link.getBoundingClientRect().height + Number.parseFloat(before.bottom) * -1;
  });
  expect(box.height).toBeCloseTo(38, 0);
  expect(target).toBeGreaterThanOrEqual(48);
});

test('on the normal page, the line sits under the stage boxes, and a failure shows Beanstalk’s first sentence with all of it on hover', async ({ page, request }) => {
  await testMode(request);
  await fire(request, 'deploy-fails');
  const outside = await open(page, `/ops?repo=${encodeURIComponent('laurens-hope/laurens-hope-site')}`, 1600, 1000);

  const pipeline = page.locator('.ops-pipeline').filter({ hasText: SITE });
  await expect(pipeline.locator('.ops-stages + .deploy-line')).toBeVisible();
  const error = pipeline.locator('.deploy-error');
  await expect(error).toHaveText('“Command failed on instance.”');
  await expect(error).toHaveAttribute('title', /^\[Instance: i-[0-9a-f]+\] Command failed on instance\. An unexpected error has occurred \[ErrorCode: \d+\]\.$/);
  await expect(pipeline.locator('.ops-run-failure')).toHaveCount(0);
  expect(outside()).toEqual([]);
});

test('with too few past deploys, or Beanstalk denied, the line loses its finish time, or itself, and nothing else changes', async ({ page, request }) => {
  await testMode(request);
  await fire(request, 'deploy-remaining-servers');
  await open(page, '/ops', 2560, 720);
  const line = edgeLine(page);
  await expect(line.locator('.deploy-finish')).toBeVisible();

  await fire(request, 'deploy-no-finish-time');
  await expect(line.locator('.deploy-finish')).toHaveCount(0);
  await expect(line.locator('.deploy-count')).toHaveText('1 of 3');

  await fire(request, 'beanstalk-denied');
  await expect(page.locator('.edge-line').filter({ hasText: SITE }).locator('.deploy-line')).toHaveCount(0);
  await expect(page.locator('.edge-line').filter({ hasText: SITE })).toContainText('Deploying');
});
