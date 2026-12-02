import { expect, test, type APIRequestContext } from '@playwright/test';

/**
 * Posts a session event the way the hook does: the hook payload plus repo and branch, from a program, so with
 * no Origin or Sec-Fetch-Site.
 */
async function postEvent(request: APIRequestContext, hookEventName: string, sessionId: string, repo: string, branch: string) {
  const response = await request.post('/api/ops/events', {
    data: { session_id: sessionId, hook_event_name: hookEventName, cwd: 'D:\\x', permission_mode: 'default', repo, branch },
  });
  expect(response.status()).toBe(204);
}

/** A repo name no other test uses, since the browser tests share one server and run in parallel. */
const uniqueRepo = (label: string) => `e2e/${label}-${Math.random().toString(36).slice(2, 8)}`;

// Ops has no lock (ADR 0001): it opens in every window, in the shell, with no key.
for (const [layout, size] of [
  ['normal', { width: 1600, height: 1000 }],
  ['strip', { width: 2560, height: 720 }],
] as const) {
  test(`${layout} layout: /ops opens in the shell with no key, Ops current, showing the session board`, async ({ page }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');

    await expect(page).toHaveURL(/\/ops$/);
    await expect(page).toHaveTitle('Wren');
    await expect(page.locator('link[rel~="icon"]').first()).toHaveCount(1);
    const areas = page.getByRole('navigation', { name: 'Areas' });
    await expect(areas.getByRole('button', { name: 'Ops' })).toHaveAttribute('aria-current', 'page');
    await expect(page.getByRole('main').getByRole('heading', { name: 'Claude sessions' })).toBeVisible();
  });

  test(`${layout} layout: a posted session shows on an open /ops under its repo and branch, then moves to Your turn`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');
    await expect(page.getByRole('main').getByRole('heading', { name: 'Claude sessions' })).toBeVisible();
    const repo = uniqueRepo(layout);
    const sessionId = `${repo}-session`;

    await postEvent(request, 'UserPromptSubmit', sessionId, repo, 'ops-sessions');

    // No reload: the open page gets the change from the board stream.
    const row = page.getByRole('region', { name: repo });
    const session = row.getByRole('listitem').filter({ hasText: 'ops-sessions' });
    await expect(session).toContainText('Working');
    await expect(session.locator('time')).toHaveAttribute('title', /^Since \d{1,2}:\d{2} [AP]M CT$/);

    await postEvent(request, 'Stop', sessionId, repo, 'ops-sessions');

    await expect(session).toContainText('Your turn');
  });
}

test('two sessions in one repo share its row; another repo gets its own', async ({ page, request }) => {
  await page.goto('/ops');
  const shared = uniqueRepo('shared');
  const other = uniqueRepo('other');

  await postEvent(request, 'UserPromptSubmit', `${shared}-1`, shared, 'one');
  await postEvent(request, 'Stop', `${shared}-2`, shared, 'two');
  await postEvent(request, 'UserPromptSubmit', `${other}-1`, other, 'three');

  await expect(page.getByRole('region', { name: shared }).getByRole('listitem')).toHaveCount(2);
  await expect(page.getByRole('region', { name: other }).getByRole('listitem')).toHaveCount(1);
});

test('a session posted before the page opens is on the board when it connects', async ({ page, request }) => {
  const repo = uniqueRepo('before');
  await postEvent(request, 'UserPromptSubmit', `${repo}-1`, repo, 'main');

  await page.goto('/ops');

  await expect(page.getByRole('region', { name: repo })).toContainText('Working');
});

test('a web page, even Wren’s own, cannot post a session event', async ({ page }) => {
  await page.goto('/ops');

  const status = await page.evaluate(async () => {
    const response = await fetch('/api/ops/events', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ session_id: 'page', hook_event_name: 'UserPromptSubmit', repo: 'evil/page', branch: 'main' }),
    });
    return response.status;
  });

  expect(status).toBe(403);
  await expect(page.getByRole('region', { name: 'evil/page' })).toHaveCount(0);
});

test('an unbuilt Ops section address opens /ops', async ({ page }) => {
  await page.goto('/ops/aws-pipelines');

  await expect(page).toHaveURL(/\/ops$/);
  await expect(page.getByRole('navigation', { name: 'Areas' })).toBeVisible();
});

test('on /ops, nothing loads from any host but Wren itself', async ({ page, baseURL }) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.protocol !== 'data:' && url.origin !== origin) outside.push(request.url());
  });

  await page.goto('/ops');
  // Not networkidle: the board stream stays open for as long as the page does.
  await expect(page.getByRole('main').getByRole('heading', { name: 'Claude sessions' })).toBeVisible();
  await page.evaluate(() => document.fonts.ready);

  expect(outside).toEqual([]);
});
