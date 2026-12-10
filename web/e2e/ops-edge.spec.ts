import { expect, test, type APIRequestContext, type Page } from '@playwright/test';

/*
 * The Edge board (#48, walks #49): Design's "Ops · Edge, all states", boards 1-3 and 7, played from test mode's scenarios on the
 * Edge's 2560×720 strip. Test mode swaps every window to simulated data, so these run in the shared-board project, one
 * at a time, and always leave test mode off.
 */

const SAME_ORIGIN = { 'Sec-Fetch-Site': 'same-origin' };
const AMBER = 'rgb(245, 181, 68)';
const GREEN = 'rgb(95, 203, 138)';
const RED = 'rgb(255, 123, 107)';
const BLUE = 'rgb(106, 165, 240)';

async function fire(request: APIRequestContext, id: string) {
  expect((await request.post('/api/test/events', { headers: SAME_ORIGIN, data: { id } })).status()).toBe(204);
}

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
  // #60: within a state, the one that entered it last comes first; the dotnet test session has been working longer.
  await expect(inventory.locator('.edge-doing')).toHaveText([/^Thinkingstep 2 of 5 · 1 subagent$/, 'Running dotnet test LaurensHope.Inventory.slnx3 min']);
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

test('a column with more sessions than fit scrolls them with the wheel; its runs stay pinned at the bottom (#60)', async ({ page, request }) => {
  await play(request, 'edge-working');
  await edge(page);
  // Short enough that the inventory column's two sessions and its runs don't all fit.
  await page.setViewportSize({ width: 2560, height: 330 });

  const inventory = page.getByRole('region', { name: 'laurens-hope/laurens-hope-inventory' });
  const runs = inventory.getByRole('region', { name: 'Runs and walks' });
  const claude = inventory.getByRole('region', { name: 'Claude sessions' });
  // How far the last session's bottom edge sits below what the sessions section shows, in pixels.
  const hidden = () =>
    claude.evaluate((section) => {
      const cards = section.querySelectorAll('.edge-session');
      return Math.round(cards[cards.length - 1].getBoundingClientRect().bottom - section.getBoundingClientRect().bottom);
    });
  await expect(runs).toBeInViewport({ ratio: 1 });
  expect(await hidden()).toBeGreaterThan(0);

  await inventory.locator('.edge-session').first().hover();
  await page.mouse.wheel(0, 2000);

  await expect.poll(hidden).toBeLessThanOrEqual(0);
  await expect(runs).toBeInViewport({ ratio: 1 });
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

test('T5: a walk shows each stage as one blue line under its repo, as on board 2; You decide is amber (#49)', async ({ page, request }) => {
  expect((await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } })).status()).toBe(200);
  await request.post('/api/test/reset', { headers: SAME_ORIGIN });
  await edge(page);

  const line = page.getByRole('list', { name: 'midavis1111/Wren runs and walks' }).locator('.edge-line[data-kind="walk"]');
  const stages: [string, string, string | RegExp, string][] = [
    ['walk-walking', 'Taking shots', '4 of 12 shots', BLUE],
    ['walk-review', 'Design is reviewing', '9 of 12 pass', BLUE],
    ['walk-decide', 'You decide', '', AMBER],
    ['walk-fixing', 'Code is fixing 2', '', BLUE],
    ['walk-signed-off', 'Signed off', /^\d+ sec ago$/, BLUE],
  ];
  for (const [id, word, time, color] of stages) {
    await fire(request, id);
    await expect(line.locator('.edge-line-word')).toHaveText(word);
    await expect(line).toHaveCount(1);
    await expect(line.locator('.edge-line-name')).toHaveText('Walk · Edge layout · R1');
    await expect(line.locator('.edge-line-time')).toHaveText(time);
    await expect(line.locator('.edge-line-word')).toHaveCSS('color', color);
    await expect(line.locator('.edge-line-icon')).toHaveCSS('color', color);
    // The blue edge at every stage, deciding included.
    await expect(line).toHaveCSS('box-shadow', /rgb\(106, 165, 240\).* inset|inset.*rgb\(106, 165, 240\)/);
    // A walk has no page of its own: never an Open, and no Action or Pipeline kind beside its name.
    await expect(line.getByRole('link')).toHaveCount(0);
    await expect(line.locator('.edge-line-kind')).toHaveCount(0);
    expect((await line.boundingBox())!.height).toBeGreaterThanOrEqual(48);
    expect(await sizeProblems(page)).toEqual([]);
  }
});

test('T7: an AskUserQuestion shows as a question on the pop-up, the stack card, the open card and the session box, with nothing to answer it (#52)', async ({ page, request }) => {
  // An Ask is held only while a page is watching, so the page opens first.
  expect((await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } })).status()).toBe(200);
  await request.post('/api/test/reset', { headers: SAME_ORIGIN });
  await edge(page);
  for (const id of ['session-start', 'session-working', 'session-asks-question']) await fire(request, id);

  const answerButtons = /^(Allow|Deny|Open to allow)$/;
  const popup = page.getByRole('complementary', { name: 'New ask' });
  await expect(popup.locator('.ops-asked-text')).toContainText('Report placement');
  await expect(popup.getByRole('list', { name: 'Options' }).getByRole('listitem')).toHaveText(['Own panel', 'Table column', 'Both']);
  await expect(popup.getByText('+1 more question')).toBeVisible();
  await expect(popup.getByText('Answer in the session')).toBeVisible();
  await expect(popup.getByRole('button', { name: answerButtons })).toHaveCount(0);
  await popup.getByRole('button', { name: 'Close the pop-up' }).click();

  const card = page.locator('.ops-ask');
  await expect(card).toHaveAttribute('aria-label', 'Needs you');
  // Folded to two lines: the header and the question's first line.
  await expect(card.locator('.ops-asked-text')).toHaveCSS('-webkit-line-clamp', '2');
  await expect(card.getByText('Answer in the session')).toBeVisible();
  await expect(card.getByRole('button', { name: answerButtons })).toHaveCount(0);
  await expect(card).not.toContainText('{');

  // The session box's request is the question in words, folded to two lines.
  const words = page.locator('.edge-session .ops-request-words');
  await expect(words).toContainText('Report placement');
  await expect(words).toHaveCSS('-webkit-line-clamp', '2');
  expect(await sizeProblems(page)).toEqual([]);

  await card.locator('.ops-ask-label').click();
  const open = page.getByRole('dialog');
  await expect(open.locator('.ops-asked-text')).toHaveAttribute('data-open', 'true');
  await expect(open.locator('.ops-asked-text')).toContainText('Which should it be?');
  await expect(open.getByText('Answer in the session')).toBeVisible();
  await expect(open.getByRole('button', { name: answerButtons })).toHaveCount(0);
  await expect(open.getByRole('textbox')).toHaveCount(0);
});

test('T6: a walk waiting on your decision sits under the stack, as on board 3, and the open card lists it as moving (#49)', async ({ page, request }) => {
  // An Ask is held only while a page is watching, so the page opens first.
  expect((await request.put('/api/test/mode', { headers: SAME_ORIGIN, data: { on: true } })).status()).toBe(200);
  await edge(page);
  await play(request, 'new-ask-while-two-wait');
  for (const id of ['walk-walking', 'walk-review', 'walk-decide']) await fire(request, id);

  const wren = page.getByRole('region', { name: 'midavis1111/Wren' });
  const top = wren.locator('.ops-ask');
  await expect(top).toHaveAttribute('aria-label', 'Your turn');
  const line = wren.locator('.edge-line[data-kind="walk"]');
  await expect(line.locator('.edge-line-word')).toHaveText('You decide');
  await expect(line.locator('.edge-line-word')).toHaveCSS('color', AMBER);
  expect((await line.boundingBox())!.y).toBeGreaterThan((await top.boundingBox())!.y);

  await top.locator('.ops-ask-label').click();
  // Moving draws the column's own line (spec #42 review-3 item 9).
  const moving = page.getByRole('dialog').getByRole('complementary', { name: 'Also in this repo' }).locator('.edge-line[data-kind="walk"]');
  await expect(moving.locator('.edge-line-name')).toHaveText('Walk · Edge layout · R1');
  await expect(moving.locator('.edge-line-word')).toHaveText('You decide');
  await expect(moving.locator('.edge-line-word')).toHaveCSS('color', AMBER);
});
