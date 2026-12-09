import { expect, test, type Page } from '@playwright/test';
import { LAYOUTS, holdAsk, postEvent, uniqueRepo } from './opsEvents';

/*
 * Things every window shares: the Waiting count, failure pop-ups and the source's health. These run in their own
 * Playwright project, one at a time and after every other browser test, so no other test's sessions or pop-ups
 * race them.
 */

/** The Ops tab's badge, the open Asks as a bare number, or 0 when it shows none. */
async function waitingOnTab(page: Page): Promise<number> {
  const count = page.getByRole('navigation', { name: 'Areas' }).locator('.waiting-count');
  if ((await count.count()) === 0) return 0;
  return Number((await count.textContent())?.match(/\d+/)?.[0] ?? 0);
}

for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: the Ops tab counts open Asks live, and clicking it opens Ops with them first`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/utilities/json');
    await expect(page.getByRole('navigation', { name: 'Areas' })).toBeVisible();
    // Let the first board arrive before reading the count.
    await page.waitForTimeout(500);
    const before = await waitingOnTab(page);
    const repo = uniqueRepo(`count-${layout}`);

    await postEvent(request, 'UserPromptSubmit', `${repo}-busy`, repo, 'main');
    // A session waiting with no Ask held isn't counted; a held one is (this page keeps it held).
    await postEvent(request, 'Stop', `${repo}-done`, repo, 'main', { last_assistant_message: 'Done.' });
    const held = holdAsk(request, `${repo}-asking`, repo, 'ls', 'main');

    const ops = page.getByRole('navigation', { name: 'Areas' }).getByRole('link', { name: new RegExp(`^Ops ${before + 1}$`) });
    await expect(ops).toBeVisible();
    const box = await ops.boundingBox();
    expect(box!.height).toBeGreaterThanOrEqual(layout === 'strip' ? 48 : 40);

    await ops.click();

    await expect(page).toHaveURL(/\/ops$/);
    // The Edge's session boxes on the strip (#48), the dashboard's rows on a normal window.
    const session = layout === 'strip' ? '.edge-session' : '.ops-session';
    const first = page.getByRole('main').locator(session).first();
    await expect(first).toHaveAttribute('data-state', /needsYou|yourTurn/);
    const row = page.getByRole('region', { name: repo }).locator(session);
    await expect(row.first()).toContainText('Needs you');
    await expect(row.last()).toContainText('Working');

    // Answered in the session: the count goes back down, live.
    await postEvent(request, 'UserPromptSubmit', `${repo}-asking`, repo, 'main');
    expect(await held).toEqual({ decision: null });
    await expect.poll(() => waitingOnTab(page)).toBe(before);
    for (const id of ['busy', 'done', 'asking']) await postEvent(request, 'SessionEnd', `${repo}-${id}`, repo, 'main');
  });
}

test('a failure pop-up shows in every window, stays until dismissed, and dismissing it in one clears both', async ({ browser, request }) => {
  const strip = await browser.newPage({ viewport: { width: 2560, height: 720 } });
  const normal = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
  await strip.goto('/ops');
  await normal.goto('/utilities/json');
  const repo = uniqueRepo('failure');
  const sessionId = `${repo}-s`;

  await postEvent(request, 'UserPromptSubmit', sessionId, repo, 'main');
  // Prompt, finished-turn and permission events never pop up.
  await postEvent(request, 'Stop', sessionId, repo, 'main', { last_assistant_message: 'Done' });
  await postEvent(request, 'PermissionRequest', sessionId, repo, 'main', { tool_name: 'Bash', tool_input: { command: 'ls' } });
  await expect(strip.getByRole('region', { name: repo })).toContainText('Needs you');
  await expect(normal.getByRole('alert').filter({ hasText: repo })).toHaveCount(0);

  await postEvent(request, 'StopFailure', sessionId, repo, 'main', { error: 'rate_limit', last_assistant_message: 'API Error: first' });
  await postEvent(request, 'StopFailure', sessionId, repo, 'main', { error: 'server_error', last_assistant_message: 'API Error: second' });

  for (const page of [strip, normal]) {
    const popup = page.getByRole('alert').filter({ hasText: repo });
    // A newer failure from the same session replaces the older one.
    await expect(popup).toHaveCount(1);
    await expect(popup).toContainText(`Session failed in ${repo}`);
    await expect(popup).toContainText('API Error: second');
  }
  const box = await strip.getByRole('button', { name: `Dismiss the failure in ${repo}` }).boundingBox();
  expect(box!.width).toBeGreaterThanOrEqual(48);
  expect(box!.height).toBeGreaterThanOrEqual(48);

  // It doesn't fade on its own.
  await normal.waitForTimeout(3_000);
  await expect(normal.getByRole('alert').filter({ hasText: repo })).toHaveCount(1);

  // Dismissed by keyboard in one window, gone from both.
  await normal.getByRole('button', { name: `Dismiss the failure in ${repo}` }).focus();
  await normal.keyboard.press('Enter');
  await expect(normal.getByRole('alert').filter({ hasText: repo })).toHaveCount(0);
  await expect(strip.getByRole('alert').filter({ hasText: repo })).toHaveCount(0);

  await strip.close();
  await normal.close();
});

test('clicking a failure pop-up opens Ops at that session and clears the pop-up', async ({ page, request }) => {
  await page.goto('/utilities/json');
  const repo = uniqueRepo('failure-click');
  const sessionId = `${repo}-s`;

  await postEvent(request, 'StopFailure', sessionId, repo, 'main', { error: 'server_error', last_assistant_message: 'API Error: 500' });
  await page.getByRole('alert').filter({ hasText: repo }).getByRole('link').click();

  // The dashboard at the session, or, when its repo went slim on the strip (item 21), its drill-down.
  await expect(page).toHaveURL(/\/ops(\?repo=[^#]+)?#session-/);
  const session = page.locator(`[id="session-${sessionId}"]`);
  await expect(session).toBeInViewport();
  await expect(session).toContainText('API Error: 500');
  await expect(page.getByRole('alert').filter({ hasText: repo })).toHaveCount(0);
});

for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: an event Wren cannot read shows the source as broken, keeping the board`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');
    const repo = uniqueRepo(`broken-${layout}`);
    await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'main');
    await expect(page.getByRole('region', { name: repo })).toContainText('Working');

    const bad = await request.post('/api/ops/events', { data: { sessionId: 'x', event: 'prompt' } });
    expect(bad.status()).toBe(400);

    await expect(page.getByRole('alert').filter({ hasText: 'Session source broken' })).toBeVisible();
    await expect(page.getByRole('region', { name: repo })).toContainText('Working');

    // Understood again: the notice goes.
    await postEvent(request, 'Stop', `${repo}-s`, repo, 'main');
    await expect(page.getByText('Session source broken')).toHaveCount(0);
  });
}
