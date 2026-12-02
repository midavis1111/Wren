import { expect, test } from '@playwright/test';
import { LAYOUTS, postEvent, uniqueRepo } from './opsEvents';

// Ops has no lock (ADR 0001): it opens in every window, in the shell, with no key.
for (const [layout, size] of LAYOUTS) {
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

for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: a session that Needs you shows the tool and command it asks to run`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');
    const repo = uniqueRepo(`needs-${layout}`);

    await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'issue-13-detail', { prompt: 'Ship the detail' });
    await postEvent(request, 'PermissionRequest', `${repo}-s`, repo, 'issue-13-detail', {
      tool_name: 'Bash',
      tool_input: { command: 'git push origin issue-13-detail', description: 'Push' },
    });

    const session = page.getByRole('region', { name: repo }).getByRole('listitem');
    await expect(session).toContainText('Needs you');
    await expect(session).toContainText('Asks to run Bash');
    await expect(session).toContainText('git push origin issue-13-detail');
    await expect(session).toContainText('#13');
    await expect(session).toContainText('Ship the detail');
  });

  test(`${layout} layout: an ended session looks ended`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');
    const repo = uniqueRepo(`ended-${layout}`);

    await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'main');
    await postEvent(request, 'SessionEnd', `${repo}-s`, repo, 'main', { reason: 'prompt_input_exit' });

    const session = page.getByRole('region', { name: repo }).getByRole('listitem');
    await expect(session).toContainText('Ended');
    await expect(session).toHaveAttribute('data-state', 'ended');
    expect(Number(await session.evaluate((element) => getComputedStyle(element).opacity))).toBeLessThan(1);
  });
}

test('a session shows its task list progress and running subagents', async ({ page, request }) => {
  await page.goto('/ops');
  const repo = uniqueRepo('tasks');
  const plan = (input: object) => ({ tool_name: 'mcp__ccd_turn__update_plan', tool_input: input });

  await postEvent(request, 'PostToolUse', `${repo}-s`, repo, 'main', plan({ items: [{ content: 'Read', status: 'in_progress' }, { content: 'Build', status: 'pending' }, { content: 'Test', status: 'pending' }] }));
  await postEvent(request, 'PostToolUse', `${repo}-s`, repo, 'main', plan({ advance: true }));
  await postEvent(request, 'SubagentStart', `${repo}-s`, repo, 'main', { agent_id: 'a1', agent_type: 'Explore' });

  const session = page.getByRole('region', { name: repo }).getByRole('listitem');
  await expect(session).toContainText('1 of 3');
  await expect(session).toContainText('Build');
  await expect(session).toContainText('1 subagent');
});
