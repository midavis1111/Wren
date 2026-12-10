import { expect, test, type Page } from '@playwright/test';
import { LAYOUTS, postEvent, uniqueRepo } from './opsEvents';

/** A repo's drill-down: every session it has, whatever the dashboard does with the column. */
const openRepo = (page: Page, repo: string) => page.goto(`/ops?repo=${encodeURIComponent(repo)}`);
const sessions = (page: Page) => page.getByRole('main').locator('.ops-session');
/** The dashboard has drawn: the summary panel on a normal window, the Edge (#48, no summary) on the strip. */
const dashboardReady = (page: Page, layout: string) =>
  layout === 'strip' ? expect(page.getByRole('main').locator('.edge')).toBeVisible() : expect(page.getByRole('main').getByText('waiting on you')).toBeVisible();

// Ops has no lock (ADR 0001): it opens in every window, in the shell, with no key.
for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: /ops opens in the shell with no key, Ops current, showing the dashboard`, async ({ page }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');

    await expect(page).toHaveURL(/\/ops$/);
    await expect(page).toHaveTitle('Wren');
    await expect(page.locator('link[rel~="icon"]').first()).toHaveCount(1);
    const areas = page.getByRole('navigation', { name: 'Areas' });
    await expect(areas.getByRole('link', { name: 'Ops' })).toHaveAttribute('aria-current', 'page');
    await dashboardReady(page, layout);
    // The Edge has no source pills (#48); a source not connected yet isn't a problem, so it says nothing.
    if (layout === 'normal') await expect(page.getByRole('main').getByRole('list', { name: 'Sources' })).toContainText('GitHub · not connected yet');
    else await expect(page.getByRole('main').getByRole('list', { name: 'Sources' })).toHaveCount(0);
  });

  test(`${layout} layout: a posted session shows on an open /ops under its repo, then moves to Your turn`, async ({ page, request }) => {
    await page.setViewportSize(size);
    await page.goto('/ops');
    await dashboardReady(page, layout);
    const repo = uniqueRepo(layout);
    const sessionId = `${repo}-session`;

    await postEvent(request, 'UserPromptSubmit', sessionId, repo, 'ops-sessions');

    // No reload: the open page gets the change from the board stream.
    const card = page.getByRole('region', { name: repo });
    await expect(card).toContainText('Working');
    // The Edge's session box says how long in words, with no clock time (#48).
    if (layout === 'normal') await expect(card.locator('time').first()).toHaveAttribute('title', /^Since \d{1,2}:\d{2} [AP]M CT$/);

    await postEvent(request, 'Stop', sessionId, repo, 'ops-sessions');

    await expect(card).toContainText('Your turn');
    await expect(card).toContainText('ops-sessions');
  });

  test(`${layout} layout: a repo's name opens its drill-down, and Ops leads back`, async ({ page, request }) => {
    await page.setViewportSize(size);
    const repo = uniqueRepo(`open-${layout}`);
    await postEvent(request, 'Stop', `${repo}-s`, repo, 'main');
    await page.goto('/ops');

    await page.getByRole('region', { name: repo }).getByRole('link', { name: repo }).click();

    await expect(page).toHaveURL(`/ops?repo=${encodeURIComponent(repo)}`);
    await expect(page.getByRole('heading', { level: 1, name: repo })).toBeVisible();
    // The page's own way back, not the Ops tab (which reads just "Ops" with no open Asks).
    await page.getByRole('main').getByRole('link', { name: layout === 'strip' ? 'All repos' : 'Ops', exact: true }).click();
    await expect(page).toHaveURL(/\/ops$/);
  });
}

test('two sessions in one repo share its card; another repo gets its own', async ({ page, request }) => {
  const shared = uniqueRepo('shared');
  const other = uniqueRepo('other');

  await postEvent(request, 'UserPromptSubmit', `${shared}-1`, shared, 'one');
  await postEvent(request, 'Stop', `${shared}-2`, shared, 'two');
  await postEvent(request, 'UserPromptSubmit', `${other}-1`, other, 'three');

  await openRepo(page, shared);
  await expect(sessions(page)).toHaveCount(2);
  await openRepo(page, other);
  await expect(sessions(page)).toHaveCount(1);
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

test('on /ops and a drill-down, nothing loads from any host but Wren itself', async ({ page, baseURL, request }) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  page.on('request', (sent) => {
    const url = new URL(sent.url());
    if (url.protocol !== 'data:' && url.origin !== origin) outside.push(sent.url());
  });
  const repo = uniqueRepo('offline');
  await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'issue-7-offline');

  await page.goto('/ops');
  // Not networkidle: the board stream stays open for as long as the page does.
  await expect(page.getByRole('region', { name: repo })).toContainText('Working');
  await page.evaluate(() => document.fonts.ready);
  await openRepo(page, repo);
  await expect(sessions(page)).toHaveCount(1);
  await page.evaluate(() => document.fonts.ready);

  expect(outside).toEqual([]);
});

for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: a session that Needs you shows the tool and command it asks to run, and its issue link`, async ({ page, request }) => {
    await page.setViewportSize(size);
    const repo = uniqueRepo(`needs-${layout}`);

    await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'issue-13-detail', { prompt: 'Ship the detail' });
    await postEvent(request, 'PermissionRequest', `${repo}-s`, repo, 'issue-13-detail', {
      tool_name: 'Bash',
      tool_input: { command: 'git push origin issue-13-detail', description: 'Push' },
    });
    await page.goto('/ops');

    const card = page.getByRole('region', { name: repo });
    if (layout === 'strip') {
      // The Edge's session box (#48): Needs you, the command it asks to run, and the task; the issue link is in the drill-down.
      const box = card.locator('.edge-session');
      await expect(box).toHaveAttribute('data-state', 'needsYou');
      await expect(box.locator('.edge-doing-words')).toHaveText('Needs you');
      await expect(box.locator('.ops-request')).toHaveText('git push origin issue-13-detail');
      await expect(box.locator('.edge-task')).toHaveText('Ship the detail');
      return;
    }
    await expect(card).toHaveAttribute('data-need', 'needsYou');
    const session = card.locator('.ops-session');
    await expect(session).toContainText('Needs you');
    await expect(session.locator('.ops-session-detail')).toHaveText('Wants to run Bash:');
    await expect(session.locator('.ops-request')).toHaveText('git push origin issue-13-detail');
    await expect(session).toContainText('Ship the detail');
    await expect(card.getByRole('link', { name: /GitHub issue/ })).toHaveAttribute('href', `https://github.com/${repo}/issues/13`);
  });

  test(`${layout} layout: an ended session leaves its repo Quiet, and looks ended in the drill-down`, async ({ page, request }) => {
    await page.setViewportSize(size);
    const repo = uniqueRepo(`ended-${layout}`);

    await postEvent(request, 'UserPromptSubmit', `${repo}-s`, repo, 'main');
    await postEvent(request, 'SessionEnd', `${repo}-s`, repo, 'main', { reason: 'prompt_input_exit' });

    await page.goto('/ops');
    await dashboardReady(page, layout);
    // The Edge has no quiet line (#48): a repo with nothing live simply has no column.
    if (layout === 'normal') await expect(page.locator('.ops-quiet')).toContainText(`${repo} · no live sessions`);
    await expect(page.getByRole('region', { name: repo })).toHaveCount(0);

    await openRepo(page, repo);
    const session = sessions(page);
    await expect(session).toContainText('Ended');
    await expect(session).toHaveAttribute('data-state', 'ended');
    expect(Number(await session.evaluate((element) => getComputedStyle(element).opacity))).toBeLessThan(1);
  });
}

test('a session shows its task list progress and running subagents', async ({ page, request }) => {
  const repo = uniqueRepo('tasks');
  const plan = (input: object) => ({ tool_name: 'mcp__ccd_turn__update_plan', tool_input: input });

  // #60: a tool never puts a session on the board; a turn ending with no prompt Wren saw does, untitled.
  await postEvent(request, 'Stop', `${repo}-s`, repo, 'main', { last_assistant_message: 'Done.', stop_hook_active: false });
  await postEvent(request, 'PostToolUse', `${repo}-s`, repo, 'main', plan({ items: [{ content: 'Read', status: 'in_progress' }, { content: 'Build', status: 'pending' }, { content: 'Test', status: 'pending' }] }));
  await postEvent(request, 'PostToolUse', `${repo}-s`, repo, 'main', plan({ advance: true }));
  await postEvent(request, 'SubagentStart', `${repo}-s`, repo, 'main', { agent_id: 'a1', agent_type: 'Explore' });
  await openRepo(page, repo);

  const session = sessions(page);
  await expect(session).toContainText('1 of 3 steps');
  // #53: the title never follows the step; with no prompt and no app record, the session is untitled.
  await expect(session.locator('.ops-session-title')).toHaveText('Untitled session');
  await expect(session).toContainText('1 subagent');
  await expect(session.getByRole('list', { name: 'Task list' }).getByRole('listitem')).toHaveCount(3);
});
