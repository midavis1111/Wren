import { expect, test, type APIRequestContext } from '@playwright/test';
import { postEvent, uniqueRepo } from './opsEvents';

/*
 * Test mode (#35) is server-wide: turning it on swaps every window to the simulated board. So these run in the
 * shared-board project, one at a time and after every other browser test, and always leave test mode off.
 */

// What a browser sends from one of Wren's own pages; the test API takes nothing else.
const SAME_ORIGIN = { 'Sec-Fetch-Site': 'same-origin' };

async function leaveTestMode(request: APIRequestContext) {
  await request.post('/api/test/reset', { headers: SAME_ORIGIN });
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: false } });
}

test.afterEach(async ({ request }) => leaveTestMode(request));

test('test mode switches every window to simulated data, a fired event shows in both, and the marker turns it off', async ({ browser, request }) => {
  const desk = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
  const edge = await browser.newPage({ viewport: { width: 2560, height: 720 } });
  const realRepo = uniqueRepo('test-mode-real');
  const simulatedRepo = 'laurens-hope/laurens-hope-inventory';
  await postEvent(request, 'UserPromptSubmit', `${realRepo}-first`, realRepo, 'main');

  await edge.goto('/ops');
  await expect(edge.getByRole('region', { name: realRepo })).toBeVisible();
  await expect(edge.getByRole('status', { name: 'Test data' })).toHaveCount(0);

  // The Test page is listed on Settings home.
  await desk.goto('/settings');
  await desk.getByRole('link', { name: 'Open Test' }).click();
  await expect(desk).toHaveURL(/\/settings\/test$/);
  const toggle = desk.getByRole('switch', { name: 'Test mode' });
  await expect(toggle).toHaveAttribute('aria-checked', 'false');
  await expect(desk.getByRole('button', { name: 'A session starts' })).toBeDisabled();

  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked', 'true');

  // The other window switches with no reload: the marker shows, and the simulated board is empty.
  const marker = edge.getByRole('status', { name: 'Test data' });
  await expect(marker).toBeVisible();
  await expect(edge.getByRole('region', { name: realRepo })).toHaveCount(0);
  await expect(edge.getByRole('region', { name: 'Nothing running' })).toBeVisible();
  const turnOff = marker.getByRole('button', { name: 'Turn off test mode' });
  expect((await turnOff.boundingBox())!.height).toBeGreaterThanOrEqual(48);

  // Working can't apply until a session exists; the Ops tab counts the simulated board's open Asks.
  await expect(desk.getByRole('button', { name: 'A session goes Working' })).toBeDisabled();
  await desk.getByRole('button', { name: 'A session starts' }).click();
  await expect(edge.getByRole('region', { name: simulatedRepo })).toContainText('Your turn');
  await desk.getByRole('button', { name: 'A session goes Working' }).click();
  await expect(edge.getByRole('region', { name: simulatedRepo })).toContainText('Working');
  await desk.getByRole('button', { name: /^A session asks to run a command/ }).click();
  await expect(desk.getByRole('navigation', { name: 'Areas' }).getByRole('link', { name: /^Ops 1$/ })).toBeVisible();
  await expect(edge.getByRole('region', { name: simulatedRepo }).getByRole('article', { name: 'Needs you' })).toBeVisible();
  await edge.getByRole('region', { name: simulatedRepo }).getByRole('button', { name: 'Allow' }).click();
  await expect(edge.getByRole('region', { name: simulatedRepo })).toContainText('Working');
  await expect(desk.getByRole('navigation', { name: 'Areas' }).locator('.waiting-count')).toHaveCount(0);

  // A real session that starts meanwhile stays off the simulated board.
  await postEvent(request, 'UserPromptSubmit', `${realRepo}-second`, realRepo, 'main');
  await desk.goto('/ops');
  await expect(desk.getByRole('status', { name: 'Test data' })).toBeVisible();
  await expect(desk.getByRole('region', { name: simulatedRepo })).toContainText('Working');
  await expect(desk.getByRole('region', { name: realRepo })).toHaveCount(0);

  // Turned off from the marker: both windows are back on the real board, with what happened meanwhile.
  await turnOff.click();
  for (const page of [edge, desk]) {
    await expect(page.getByRole('status', { name: 'Test data' })).toHaveCount(0);
    await expect(page.getByRole('region', { name: simulatedRepo })).toHaveCount(0);
    await expect(page.getByRole('region', { name: realRepo })).toBeVisible();
  }
  await desk.goto(`/ops?repo=${encodeURIComponent(realRepo)}`);
  await expect(desk.locator('.ops-session')).toHaveCount(2);

  await desk.close();
  await edge.close();
});

test('each press of the path event moves the branch a step, on its repo row and in the drill-down', async ({ page, request }) => {
  const repo = 'laurens-hope/laurens-hope-inventory';
  const fire = async (id: string) => expect((await request.post('/api/test/events', { headers: SAME_ORIGIN, data: { id } })).status()).toBe(204);
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } });
  await fire('session-start');
  await fire('git-unpushed');

  // The repo's row on the dashboard: nothing has run yet, then the branch is pushed and its own run starts.
  await page.goto('/ops');
  const row = page.getByRole('region', { name: repo });
  await expect(row).toContainText('No recent runs');
  await fire('path-advances');
  await expect(row).toContainText('ci.yml');
  await expect(row).not.toContainText('No recent runs');

  // The drill-down draws the branch's whole path: each press moves it one step.
  await page.goto(`/ops?repo=${encodeURIComponent(repo)}`);
  const path = page.getByRole('group', { name: 'Path of issue-142' });
  const step = (name: string) => path.locator(`[data-step="${name}"]`);
  await expect(step('Pushed')).toContainText('Pushed');
  await expect(step('Actions')).toContainText('Running');
  await expect(step('On master')).toContainText('Not reached');

  await fire('path-advances');
  await expect(step('Actions')).toContainText('Passed');

  // Merged to master and building there, staging and production still ahead.
  await fire('path-advances');
  await expect(step('On master')).toContainText('Running');
  await expect(step('On staging')).toContainText('Not reached');
  await fire('path-advances');
  await expect(step('On master')).toContainText('Passed');

  // On to staging, where its pipeline deploys it; production is still ahead.
  await fire('path-advances');
  await expect(step('On staging')).toContainText('Deploying, 1 of 4');
  await fire('path-advances');
  await expect(step('On staging')).toContainText('Deployed');
  await expect(step('On production')).toContainText('Not reached');

  // The row on the dashboard says the same.
  await page.goto('/ops');
  await expect(row).toContainText('laurens-hope-inventory-admin-deploy-staging');
});

test('a scenario plays in every window at once: the same step on two Test pages, its board on Ops, and Stop ends it in both', async ({ browser, request }) => {
  // Bad day plays over half a minute on the server's own clock.
  test.setTimeout(90_000);
  const desk = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
  const edge = await browser.newPage({ viewport: { width: 2560, height: 720 } });
  const failingRepo = 'midavis1111/MorningWord';
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } });

  await desk.goto('/settings/test');
  await edge.goto('/settings/test');
  // The scenarios come above the single events.
  const scenarios = desk.getByRole('group', { name: 'Ops scenarios' });
  await expect(scenarios.getByRole('listitem')).toHaveCount(12);
  await expect(edge.getByRole('status')).toHaveCount(0);

  await desk.getByRole('button', { name: 'Play Bad day' }).click();

  // The window that didn't press it shows the same scenario on the same step, with no reload.
  for (const page of [desk, edge]) {
    await expect(page.getByRole('listitem').filter({ hasText: 'Bad day' }).getByRole('status')).toHaveText('Playing: step 1 of 5');
    await expect(page.getByRole('button', { name: 'Stop Bad day' })).toBeVisible();
  }
  for (const page of [desk, edge]) await expect(page.getByRole('status')).toHaveText('Playing: step 2 of 5', { timeout: 15_000 });

  // Ops in the other window is the scenario's board: its sessions, then its run failing as the scenario plays on.
  await edge.goto('/ops');
  await expect(edge.getByRole('status', { name: 'Test data' })).toBeVisible();
  await expect(edge.getByRole('region', { name: failingRepo })).toContainText('Working');
  await expect(desk.getByRole('status')).toHaveText('Playing: step 3 of 5', { timeout: 15_000 });
  await expect(edge.getByRole('region', { name: failingRepo })).toContainText('Failed');

  // Stop leaves the board as it stands, and no window shows it playing.
  await desk.getByRole('button', { name: 'Stop Bad day' }).click();
  await expect(desk.getByRole('status')).toHaveCount(0);
  await expect(desk.getByRole('button', { name: 'Play Bad day' })).toBeEnabled();
  await expect(edge.getByRole('region', { name: failingRepo })).toContainText('Failed');
  await edge.goto('/settings/test');
  await expect(edge.getByRole('button', { name: 'Play Bad day' })).toBeEnabled();
  await expect(edge.getByRole('status')).toHaveCount(0);

  await desk.close();
  await edge.close();
});

test('no other website can turn test mode on or fire an event', async ({ request }) => {
  const foreign = { Origin: 'https://evil.example', 'Sec-Fetch-Site': 'cross-site' };
  expect((await request.post('/api/test/scenarios', { headers: foreign, data: { id: 'busy-afternoon' } })).status()).toBe(403);

  expect((await request.put('/api/test/mode', { headers: foreign, data: { on: true } })).status()).toBe(403);
  expect((await request.post('/api/test/events', { headers: foreign, data: { id: 'session-start' } })).status()).toBe(403);

  const state = await request.get('/api/test', { headers: SAME_ORIGIN });
  expect((await state.json()).testMode).toBe(false);
});

// #70: a simulated session's glance opens from its board card over the whole window, shows the sample turn, and
// closes on Esc. Nothing loads from outside Wren.
test('a simulated session’s glance opens from its board card with the sample turn, and closes on Esc', async ({ page, request }) => {
  const repo = 'laurens-hope/laurens-hope-inventory';
  const fire = async (id: string) => expect((await request.post('/api/test/events', { headers: SAME_ORIGIN, data: { id } })).status()).toBe(204);
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } });
  await fire('session-start');
  await fire('session-working');
  const outside: string[] = [];
  page.on('request', (sent) => {
    const url = new URL(sent.url());
    if (url.protocol !== 'data:' && url.hostname !== 'localhost' && url.hostname !== '127.0.0.1') outside.push(sent.url());
  });

  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/ops');
  const row = page.getByRole('region', { name: repo }).getByRole('button', { name: /^Glance at / });
  await expect(row).toBeVisible();
  await row.click();

  const glance = page.getByRole('dialog', { name: /^Glance: / });
  await expect(glance).toBeVisible();
  await expect(glance.getByRole('button', { name: 'Close the glance' })).toBeFocused();
  const feed = glance.getByRole('list', { name: 'This turn' });
  // The turn's prompt is in the header (walk item 11); the feed starts with what Claude did.
  await expect(glance.locator('.ops-glance-turn')).toContainText('You: “Add the low-stock report to the admin dashboard');
  await expect(feed.getByRole('listitem').first()).toContainText('start by reading how the dashboard builds');
  await expect(feed).toContainText('Found the report.');
  // Runs of tool rows are folded (#72): opening one shows its rows.
  await glance.getByRole('button', { name: /^Read 2 files, searched 1 pattern/ }).click();
  await expect(feed).toContainText('src/Reports/LowStockReport.cs');
  // Over the whole window, not one repo's column.
  const box = (await glance.boundingBox())!;
  expect(box.width).toBeGreaterThan(1000);

  await page.keyboard.press('Escape');
  await expect(glance).toHaveCount(0);
  expect(outside).toEqual([]);
});

// #76: the glance opens from the board, the Edge strip and the drill-down, in both layouts. On the 2560×720 strip the
// header, the Now band and the feed fit without the page scrolling, the feed scrolls in its own box, and every tap
// target in it is at least 48px. Nothing loads from outside Wren.
for (const [layout, size, url] of [
  ['the board', { width: 1600, height: 1000 }, '/ops'],
  ['the Edge strip', { width: 2560, height: 720 }, '/ops'],
  ['the drill-down, normal', { width: 1600, height: 1000 }, `/ops?repo=${encodeURIComponent('laurens-hope/laurens-hope-inventory')}`],
  ['the drill-down, strip', { width: 2560, height: 720 }, `/ops?repo=${encodeURIComponent('laurens-hope/laurens-hope-inventory')}`],
] as const) {
  test(`a glance opens from ${layout}`, async ({ page, request }) => {
    const fire = async (id: string) => expect((await request.post('/api/test/events', { headers: SAME_ORIGIN, data: { id } })).status()).toBe(204);
    await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } });
    await request.post('/api/test/reset', { headers: SAME_ORIGIN });
    await fire('session-start');
    await fire('session-working');
    await fire('session-tasks');
    const outside: string[] = [];
    page.on('request', (sent) => {
      const address = new URL(sent.url());
      if (address.protocol !== 'data:' && address.hostname !== 'localhost' && address.hostname !== '127.0.0.1') outside.push(sent.url());
    });

    await page.setViewportSize(size);
    await page.goto(url);
    const opener = page.getByRole('button', { name: /^Glance at / }).first();
    await expect(opener).toBeVisible();
    await opener.click();

    const glance = page.getByRole('dialog', { name: /^Glance: / });
    await expect(glance).toBeVisible();
    await expect(glance.getByRole('list', { name: 'This turn' })).toContainText('Found the report.');
    const box = (await glance.boundingBox())!;
    expect(box.width).toBeGreaterThan(1000);

    // Walk item 18: the TEST DATA bar stays above the glance's dim, and the glance starts below it.
    const marker = (await page.getByRole('status', { name: 'Test data' }).boundingBox())!;
    expect(box.y).toBeGreaterThanOrEqual(marker.y + marker.height);
    const onTop = await page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.closest('.ops-test-marker') !== null, [marker.x + 20, marker.y + marker.height / 2]);
    expect(onTop).toBe(true);
    // Walk item 11: the title leads; repo, branch and the turn's prompt are on the line under it, never to its left.
    const title = (await glance.locator('.ops-glance-title').boundingBox())!;
    const where = (await glance.locator('.ops-glance-where').boundingBox())!;
    expect(where.y).toBeGreaterThanOrEqual(title.y + title.height - 2);
    await expect(glance.locator('.ops-glance-turn')).toContainText('You: “Add the low-stock report');
    // Walk item 13: the running tool row runs the feed's full width, its spinner and clock at the right edge.
    const feedBox = (await glance.getByRole('region', { name: 'Feed' }).boundingBox())!;
    const running = (await glance.locator('.ops-glance-row[data-running]').first().boundingBox())!;
    expect(running.x + running.width).toBeGreaterThan(feedBox.x + feedBox.width - 30);
    if (size.height === 720) {
      await expect(glance).toHaveAttribute('data-layout', 'strip');
      // Header, Now band and feed inside the window; the page itself doesn't scroll.
      expect(box.y + box.height).toBeLessThanOrEqual(720);
      expect(await page.evaluate(() => document.scrollingElement!.scrollHeight <= window.innerHeight)).toBe(true);
      const feed = glance.getByRole('region', { name: 'Feed' });
      expect(await feed.evaluate((element) => getComputedStyle(element).overflowY)).toBe('auto');
      for (const target of await glance.locator('button').all()) {
        if (await target.isVisible()) expect((await target.boundingBox())!.height).toBeGreaterThanOrEqual(48);
      }
    }
    await page.keyboard.press('Escape');
    await expect(glance).toHaveCount(0);
    expect(outside).toEqual([]);
  });
}
