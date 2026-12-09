import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

/*
 * The Edge board (#48): Design's "Ops · Edge, all states", boards 1, 2 and 7, played from test mode's scenarios on the
 * Edge's 2560×720 strip. Test mode swaps every window to simulated data, so these run in the shared-board project, one
 * at a time, and always leave test mode off.
 */

const SAME_ORIGIN = { 'Sec-Fetch-Site': 'same-origin' };
const AMBER = 'rgb(245, 181, 68)';
const GREEN = 'rgb(95, 203, 138)';
const RED = 'rgb(255, 123, 107)';

async function play(request: APIRequestContext, scenario: string) {
  expect((await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } })).status()).toBe(200);
  expect((await request.post('/api/test/scenarios', { headers: SAME_ORIGIN, data: { id: scenario } })).status()).toBe(204);
}

test.afterEach(async ({ request }) => {
  await request.post('/api/test/reset', { headers: SAME_ORIGIN });
  await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: false } });
});

async function edge(page: Page) {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  await expect(page.getByRole('status', { name: 'Test data' })).toBeVisible();
}

/**
 * T4: read from arm's length. No visible text on the board is under 15px, and every button and Open link is 48-64px
 * tall. Answers what breaks either rule, so a failure names it.
 */
async function sizeProblems(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const problems: string[] = [];
    const main = document.querySelector('main') ?? document.body;
    for (const element of main.querySelectorAll<HTMLElement>('*')) {
      const ownText = [...element.childNodes].some((node) => node.nodeType === Node.TEXT_NODE && node.textContent!.trim().length > 0);
      if (!ownText || element.getClientRects().length === 0) continue;
      const size = Number.parseFloat(getComputedStyle(element).fontSize);
      if (size < 15) problems.push(`${size}px: ${element.textContent!.trim().slice(0, 40)}`);
    }
    for (const control of main.querySelectorAll<HTMLElement>('button, .edge-open')) {
      if (control.getClientRects().length === 0) continue;
      const height = control.getBoundingClientRect().height;
      if (height < 48 || height > 64) problems.push(`${Math.round(height)}px tall: ${control.textContent!.trim().slice(0, 40)}`);
    }
    return problems;
  });
}

test('T1: "Edge: working" matches board 2: a column per repo, its sessions, then its runs one line each', async ({ page, request }) => {
  await play(request, 'edge-working');
  await edge(page);

  const columns = page.locator('.edge-column');
  await expect(columns).toHaveCount(4);
  // Each column's head is the repo's name, without its owner (walk item 7), and its session count, nothing else.
  await expect(columns.locator('.edge-head')).toHaveText([
    /^laurens-hope-inventory2 sessions$/,
    /^laurens-hope-site1 session$/,
    /^MorningWord1 session$/,
    /^Wren1 session$/,
  ]);
  // No summary panel: no headline count, clock or source pills.
  await expect(page.getByText('waiting on you')).toHaveCount(0);
  await expect(page.getByRole('list', { name: 'Sources' })).toHaveCount(0);

  // Every session shows its task, branch, what it is doing and how long or how far along.
  const sessions = page.locator('.edge-session');
  await expect(sessions).toHaveCount(5);
  for (const session of await sessions.all()) {
    for (const part of ['.edge-task', '.edge-branch', '.edge-doing-words', '.edge-doing-time']) await expect(session.locator(part)).not.toBeEmpty();
  }
  const inventory = page.getByRole('region', { name: 'laurens-hope/laurens-hope-inventory' });
  await expect(inventory.locator('.edge-doing')).toHaveText(['Running dotnet test LaurensHope.Inventory.slnx3 min', /^Thinkingstep 2 of 5 · 1 subagent$/]);
  await expect(page.getByRole('region', { name: 'laurens-hope/laurens-hope-site' }).locator('.edge-doing-words')).toHaveText('Editing Checkout/GiftCard.cs');

  // Sessions come first; the runs sit at the bottom of the column. Wren has no runs, so no runs section.
  await expect(page.getByRole('region', { name: 'midavis1111/Wren' }).getByRole('region', { name: 'Runs and walks' })).toHaveCount(0);
  for (const column of (await columns.all()).slice(0, 3)) {
    const claude = await column.getByRole('region', { name: 'Claude sessions' }).boundingBox();
    const runs = await column.getByRole('region', { name: 'Runs and walks' }).boundingBox();
    expect(runs!.y).toBeGreaterThan(claude!.y + claude!.height);
  }

  // Morning Word's three workflows are three lines: running, queued, passed.
  const morningWord = page.getByRole('list', { name: 'midavis1111/MorningWord runs and walks' }).getByRole('listitem');
  await expect(morningWord).toHaveCount(3);
  await expect(morningWord.locator('.edge-line-word')).toHaveText(['Running', 'Queued', 'Passed']);
  await expect(morningWord.nth(2).locator('.edge-line-word')).toHaveCSS('color', GREEN);
  await expect(morningWord.nth(2).locator('.edge-line-time')).toHaveText('2 min ago');

  // The site's end-to-end run is slow: its time in amber, against its usual.
  const slow = page.getByRole('list', { name: 'laurens-hope/laurens-hope-site runs and walks' }).locator('.edge-line[data-state="slow"]');
  await expect(slow.locator('.edge-line-name')).toHaveText('e2e.yml · e2e');
  await expect(slow.locator('.edge-line-time')).toHaveText('18 min · usually 6');
  await expect(slow.locator('.edge-line-time')).toHaveCSS('color', AMBER);
  // The pipeline deploying beside it says its stage.
  await expect(page.getByRole('region', { name: 'laurens-hope/laurens-hope-site' }).locator('.edge-line[data-kind="pipeline"] .edge-line-name')).toHaveText(
    'laurens-hope-site-deploy-master · Build',
  );

  // Lines are 48px or taller, with the orange edge for Actions and pipelines.
  for (const line of await page.locator('.edge-line').all()) expect((await line.boundingBox())!.height).toBeGreaterThanOrEqual(48);
  await expect(page.locator('.edge-line').first()).toHaveCSS('box-shadow', /rgb\(224, 138, 79\).* inset|inset.*rgb\(224, 138, 79\)/);

  expect(await sizeProblems(page)).toEqual([]);
});

test('T2: "Edge: failed and waiting" matches board 7: a failed line and an approval, each opening its page, nothing approving', async ({ page, request }) => {
  await play(request, 'edge-failed-and-waiting');
  await edge(page);

  const failed = page.locator('.edge-line[data-state="failed"]');
  await expect(failed).toHaveCount(1);
  await expect(failed.locator('.edge-line-word')).toHaveText('Failed');
  await expect(failed.locator('.edge-line-word')).toHaveCSS('color', RED);
  await expect(failed.locator('.edge-line-time')).toHaveText('after 4 min');
  const openRun = failed.getByRole('link', { name: /^Open / });
  await expect(openRun).toHaveAttribute('href', /^https:\/\/github\.com\/laurens-hope\/laurens-hope-site\/actions\/runs\/\d+$/);
  await expect(openRun).toHaveAttribute('target', '_blank');

  const waiting = page.locator('.edge-line[data-state="waiting"]');
  await expect(waiting).toHaveCount(1);
  await expect(waiting.locator('.edge-line-name')).toHaveText('laurens-hope-inventory-admin-deploy-production');
  await expect(waiting.locator('.edge-line-word')).toHaveText('Approval');
  await expect(waiting.locator('.edge-line-word')).toHaveCSS('color', AMBER);
  await expect(waiting.locator('.edge-line-time')).toHaveText('38 min');
  await expect(waiting.getByRole('link', { name: /^Open / })).toHaveAttribute(
    'href',
    'https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/laurens-hope-inventory-admin-deploy-production/view?region=us-west-2',
  );

  // Watch-only: no Approve anywhere.
  await expect(page.getByRole('button', { name: /Approve/ })).toHaveCount(0);
  await expect(page.getByRole('link', { name: /Approve/ })).toHaveCount(0);

  expect(await sizeProblems(page)).toEqual([]);
});

test('T3: "Quiet morning" matches board 1: nothing running, how many repos Wren watches, and what finished last', async ({ page, request }) => {
  await play(request, 'quiet-morning');
  await edge(page);

  const card = page.getByRole('region', { name: 'Nothing running' });
  await expect(card).toBeVisible();
  await expect(card).toContainText('No Claude sessions, runs or walks right now. Wren is watching 4 repos; they show up here the moment something starts.');
  await expect(page.locator('.edge-column')).toHaveCount(0);
  const finished = page.getByRole('list', { name: 'Last finished' }).getByRole('listitem');
  await expect(finished).toHaveCount(4);
  await expect(finished.locator('.edge-line-word')).toHaveText(['Passed', 'Passed', 'Passed', 'Passed']);
  await expect(finished.first().locator('.edge-line-time')).toHaveText('34 min ago');

  expect(await sizeProblems(page)).toEqual([]);
});
