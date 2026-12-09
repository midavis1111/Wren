import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type APIRequestContext, type Locator, type Page } from '@playwright/test';
import { holdAsk, holdQuestion, postEvent, quietTheBoard, uniqueRepo } from './opsEvents';

const LONG_COMMAND =
  'dotnet test LaurensHope.Inventory.slnx --configuration Release --filter "FullyQualifiedName~LowStockReportTests|FullyQualifiedName~AdminDashboardTests" ' +
  '--logger "trx;LogFileName=low-stock-report.trx" --results-directory ./artifacts/test-results --collect "XPlat Code Coverage" -- RunConfiguration.TestSessionTimeout=600000 END-OF-COMMAND';

// Eval 10, on the Edge's own size. Allow goes first on the newer Ask's card, in the other repo: a card wired to "the
// oldest open Ask" instead of its own would answer the older one, and the older one must stay held.
test('Edge 2560×720: a Needs you card shows its own Ask’s whole command, and its Allow and Deny answer only that Ask', async ({ page, request }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  // The Edge has drawn (#48: it has no summary panel).
  await expect(page.getByRole('main').locator('.edge')).toBeVisible();
  await quietTheBoard(page, request);
  const repo = uniqueRepo('ask');
  const other = uniqueRepo('ask-other');

  // The older Ask first, on the board before the newer one is posted, so which is older is certain.
  const held = holdAsk(request, `${repo}-s`, repo, LONG_COMMAND);
  let heldSettled = false;
  void held.then(() => (heldSettled = true));
  const card = page.getByRole('region', { name: repo }).getByRole('article', { name: 'Needs you' });
  await expect(card).toContainText('Bash');
  const otherHeld = holdAsk(request, `${other}-s`, other, 'git push origin issue-44');
  const otherCard = page.getByRole('region', { name: other }).getByRole('article', { name: 'Needs you' });
  await expect(otherCard).toContainText('git push origin issue-44');
  // The newer one's pop-up goes first, so nothing covers the cards.
  const popup = page.getByRole('complementary', { name: 'New ask' });
  await expect(popup).toContainText(other.slice(other.indexOf('/') + 1));
  await popup.getByRole('button', { name: 'Close the pop-up' }).click();
  await expect(popup).toBeHidden();

  // Allow only beside the command shown whole, measured at the card's width (spec #42 review-3 item 6): whole, with
  // Allow and Deny; or cut at three lines, with Open to allow and Deny. Never Show all on Ops.
  const command = card.locator('.ops-ask-text');
  await expect(command).toHaveText(LONG_COMMAND);
  await expect(card.getByRole('button', { name: 'Show all' })).toHaveCount(0);
  const cut = await command.evaluate((element) => element.scrollHeight > element.clientHeight + 1);
  if (cut) {
    await expect(card.getByRole('button', { name: 'Open to allow' })).toBeVisible();
    await expect(card.getByRole('button', { name: 'Allow', exact: true })).toHaveCount(0);
  } else {
    await expect(card.getByRole('button', { name: 'Allow', exact: true })).toBeVisible();
  }
  // Buttons 48-64px tall, and no type under 15px on the card.
  const deny = card.getByRole('button', { name: 'Deny' });
  const height = (await deny.boundingBox())!.height;
  expect(height).toBeGreaterThanOrEqual(48);
  expect(height).toBeLessThanOrEqual(64);
  const smallest = await card.evaluate((element) =>
    Math.min(...[element, ...element.querySelectorAll('*')].filter((node) => node.textContent?.trim()).map((node) => parseFloat(getComputedStyle(node).fontSize))),
  );
  expect(smallest).toBeGreaterThanOrEqual(15);

  // Allow on the newer card answers the newer Ask, and only it.
  await otherCard.getByRole('button', { name: 'Allow' }).click();

  expect(await otherHeld).toEqual({ decision: 'allow' });
  await expect(otherCard).toHaveCount(0);
  // The older Ask is still held, its card still up, and Deny answers it as itself.
  await page.waitForTimeout(300);
  expect(heldSettled).toBe(false);
  await expect(card).toBeVisible();
  await card.getByRole('button', { name: 'Deny' }).click();
  expect(await held).toEqual({ decision: 'deny' });
  await expect(card).toHaveCount(0);
});

// E10b, on the Edge's own size. Two in one repo stack (#46): the older on top, then the other once it is answered.
test('Edge 2560×720: a Your turn card quotes its own Ask’s last paragraph and prompt, and Commit it answers only that Ask', async ({ page, request }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  // The Edge has drawn (#48: it has no summary panel).
  await expect(page.getByRole('main').locator('.edge')).toBeVisible();
  await quietTheBoard(page, request);
  // One repo with two sessions asking, on one branch: the board is shared, and every repo active at once narrows the
  // other tests' columns. The Re: line tells the two cards apart.
  const repo = uniqueRepo('question');
  await postEvent(request, 'UserPromptSubmit', `${repo}-a`, repo, 'issue-45', { prompt: 'Build the low-stock report' });
  await postEvent(request, 'UserPromptSubmit', `${repo}-b`, repo, 'issue-45', { prompt: 'Tidy the branch' });

  const plan = 'Plan: rebase onto main,\nthen force-push,\nthen delete the old branch.\nShall I commit it first?';
  const held = holdQuestion(request, `${repo}-a`, repo, `The low-stock report is built and the tests pass.\n\n${plan}`);
  const cards = page.getByRole('region', { name: repo }).locator('.ops-ask');
  const card = cards.filter({ hasText: 'Re: Build the low-stock report' });
  const quoted = card.locator('.ops-ask-question');
  await expect(quoted).toHaveText(plan);
  // The newer one stacks behind it.
  const otherHeld = holdQuestion(request, `${repo}-b`, repo, 'Committed as abc123. Want me to push the branch?');
  let otherSettled = false;
  void otherHeld.then(() => (otherSettled = true));
  await expect(card.locator('.ops-ask-age')).toContainText('1 of 2');
  await expect(cards).toHaveCount(1);
  // Folded to three of its four lines until Show all; then all four show.
  await expect(quoted).toHaveAttribute('data-open', 'false');
  const folded = (await quoted.boundingBox())!.height;
  await card.getByRole('button', { name: 'Show all' }).click();
  await expect(quoted).toHaveAttribute('data-open', 'true');
  const opened = (await quoted.boundingBox())!.height;
  expect(opened).toBeGreaterThan(folded * 1.2);
  // Buttons 48-64px tall, and no type under 15px on the card.
  const commit = card.getByRole('button', { name: 'Commit it' });
  const height = (await commit.boundingBox())!.height;
  expect(height).toBeGreaterThanOrEqual(48);
  expect(height).toBeLessThanOrEqual(64);
  const smallest = await card.evaluate((element) =>
    Math.min(...[element, ...element.querySelectorAll('*')].filter((node) => node.textContent?.trim()).map((node) => parseFloat(getComputedStyle(node).fontSize))),
  );
  expect(smallest).toBeGreaterThanOrEqual(15);

  await commit.click();

  expect(await held).toEqual({ reply: 'Yes, commit it.' });
  await expect(card).toHaveCount(0);
  // The other session's question comes to the top, still held, and a reply answers it as typed.
  const otherCard = cards.filter({ hasText: 'Re: Tidy the branch' });
  await expect(otherCard.locator('.ops-ask-question')).toHaveText('Committed as abc123. Want me to push the branch?');
  // Read from the final sentence alone: Push, not Commit it; and so headed Wants to push.
  await expect(otherCard.getByRole('button', { name: 'Push' })).toBeVisible();
  await expect(otherCard.getByRole('button', { name: 'Commit it' })).toHaveCount(0);
  await expect(otherCard.locator('.ops-ask-label')).toHaveText('Wants to push');
  await page.waitForTimeout(300);
  expect(otherSettled).toBe(false);
  await otherCard.getByRole('button', { name: 'Reply…' }).click();
  await otherCard.getByRole('textbox', { name: 'Reply' }).fill('Not yet: run the e2e tests first.');
  await otherCard.getByRole('button', { name: 'Send' }).click();
  expect(await otherHeld).toEqual({ reply: 'Not yet: run the e2e tests first.' });

  // The repo goes Quiet again, so it doesn't narrow the columns of tests that run after it.
  await postEvent(request, 'SessionEnd', `${repo}-a`, repo, 'issue-45');
  await postEvent(request, 'SessionEnd', `${repo}-b`, repo, 'issue-45');
});

/*
 * Stacks, the pop-up and the open card (#46, boards 5 and 6), on the Edge's own size. Each test starts from a quiet
 * board and ends its own sessions, which releases anything still held.
 */

async function onTheEdge(page: Page, request: APIRequestContext) {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  // The Edge has drawn (#48: it has no summary panel).
  await expect(page.getByRole('main').locator('.edge')).toBeVisible();
  await quietTheBoard(page, request);
}

async function endSessions(request: APIRequestContext, repo: string, ...sessionIds: string[]) {
  for (const sessionId of sessionIds) await postEvent(request, 'SessionEnd', sessionId, repo, 'issue-46');
}

/** E6: no visible text under 15px, and every button 48-64px tall. */
async function readableFromTheChair(box: Locator) {
  const { smallest, heights } = await box.evaluate((element) => {
    const shown = [element, ...element.querySelectorAll('*')].filter((node) => node.textContent?.trim() && node.getClientRects().length > 0);
    return {
      smallest: Math.min(...shown.map((node) => parseFloat(getComputedStyle(node).fontSize))),
      heights: [...element.querySelectorAll('button')].filter((button) => button.getClientRects().length > 0).map((button) => button.getBoundingClientRect().height),
    };
  });
  expect(smallest).toBeGreaterThanOrEqual(15);
  expect(heights.length).toBeGreaterThan(0);
  for (const height of heights) {
    expect(height).toBeGreaterThanOrEqual(48);
    expect(height).toBeLessThanOrEqual(64);
  }
}

// E1.
test('Edge 2560×720: three Asks across two repos stack as board 5, the oldest on top with "1 of 2", and the badge reads 3', async ({ page, request }) => {
  await onTheEdge(page, request);
  const two = uniqueRepo('stack-two');
  const one = uniqueRepo('stack-one');
  const column = (repo: string) => page.getByRole('region', { name: repo });

  const older = holdAsk(request, `${two}-a`, two, 'dotnet test Wren.slnx', 'issue-46');
  await expect(column(two).locator('.ops-ask')).toHaveCount(1);
  const newer = holdQuestion(request, `${two}-b`, two, 'The branch is reviewed.\n\nMerge it into main?', 'issue-46');
  const third = holdQuestion(request, `${one}-c`, one, 'Shall I commit it?', 'issue-46');

  const top = column(two).locator('.ops-ask');
  await expect(top.locator('.ops-ask-age')).toContainText('1 of 2');
  await expect(top).toHaveCount(1);
  await expect(top).toHaveAttribute('aria-label', 'Needs you');
  await expect(top).toContainText('dotnet test Wren.slnx');
  await expect(column(two).locator('.ops-ask-slab')).toBeVisible();
  await expect(column(one).locator('.ops-ask')).toHaveAttribute('aria-label', 'Your turn');
  await expect(column(one).locator('.ops-ask-age')).not.toContainText('of');
  await expect(page.getByRole('navigation', { name: 'Areas' }).locator('.waiting-count')).toHaveText('3');

  await endSessions(request, two, `${two}-a`, `${two}-b`);
  await endSessions(request, one, `${one}-c`);
  expect(await older).toEqual({ decision: null });
  expect(await newer).toEqual({ reply: null });
  expect(await third).toEqual({ reply: null });
  await expect(page.getByRole('navigation', { name: 'Areas' }).locator('.waiting-count')).toHaveCount(0);
});

// E2 and E6 on the pop-up.
test('Edge 2560×720: a new Ask pops up for 8 seconds and stays on its stack; answering from the pop-up answers that Ask', async ({ page, request }) => {
  test.setTimeout(60_000);
  await onTheEdge(page, request);
  const repo = uniqueRepo('popup');
  const column = page.getByRole('region', { name: repo });

  const first = holdAsk(request, `${repo}-a`, repo, 'git status', 'issue-46');
  const popup = page.getByRole('complementary', { name: 'New ask' });
  await expect(popup).toBeVisible();
  const shownAt = Date.now();
  // The repo's name without its owner (item 8).
  const name = repo.slice(repo.indexOf('/') + 1);
  await expect(popup).toContainText(`${name} · just now`);
  await expect(popup).toContainText('Wants to run Bash');
  await expect(popup).toContainText(`Goes away in 8 sec; it stays on the ${name} stack`);
  await expect(column).toHaveAttribute('data-popup', 'true');
  await expect(column.getByRole('article', { name: 'Needs you' })).toBeVisible();
  const width = (await popup.boundingBox())!.width;
  expect(width).toBeGreaterThan(560);
  await readableFromTheChair(popup);

  await expect(popup).toBeHidden({ timeout: 12_000 });
  expect(Date.now() - shownAt).toBeGreaterThan(6_500);
  await expect(column.getByRole('article', { name: 'Needs you' })).toBeVisible();
  await expect(column).not.toHaveAttribute('data-popup', 'true');

  // A second one, answered from the pop-up once its buttons arm.
  const second = holdQuestion(request, `${repo}-b`, repo, 'Committed on the branch.\n\nWant me to push it?', 'issue-46');
  await expect(popup).toContainText('Wants to push');
  await popup.getByRole('button', { name: 'Push' }).click();
  expect(await second).toEqual({ reply: 'Yes, push it.' });
  await expect(popup).toBeHidden();

  await column.getByRole('article', { name: 'Needs you' }).getByRole('button', { name: 'Deny' }).click();
  expect(await first).toEqual({ decision: 'deny' });
  await endSessions(request, repo, `${repo}-a`, `${repo}-b`);
});

// E3 and E6 on the open card.
test('Edge 2560×720: tapping a top card opens board 6 with its whole message; Send posts the reply, it closes and the next card is on top', async ({ page, request }) => {
  test.setTimeout(60_000);
  await onTheEdge(page, request);
  const repo = uniqueRepo('open');
  const column = page.getByRole('region', { name: repo });
  // Long enough to overflow the Edge's 720px: it scrolls in its own box, and the card still fits.
  const files = Array.from({ length: 40 }, (_, index) => `- src/Reports/LowStock${index}.cs`).join('\n');
  const message = `The low-stock report is built.\n\nIt adds:\n${files}\n\nShall I commit it?`;

  const held = holdQuestion(request, `${repo}-a`, repo, message, 'issue-46');
  const top = column.locator('.ops-ask');
  await expect(top).toHaveAttribute('aria-label', 'Your turn');
  const next = holdAsk(request, `${repo}-b`, repo, 'npm run build', 'issue-46');
  await expect(top.locator('.ops-ask-age')).toContainText('1 of 2');

  // X returns to the board.
  await top.locator('.ops-ask-label').click();
  const card = page.getByRole('dialog');
  await expect(card.getByLabel('Claude’s message')).toHaveText(message);
  await expect(card.locator('.ops-open-repo')).toHaveText(repo.slice(repo.indexOf('/') + 1));
  await expect(card.getByRole('complementary', { name: 'Also in this repo' })).toContainText('Wants to run Bash');
  await expect(card.getByRole('complementary', { name: 'Also in this repo' })).toContainText('Nothing moving.');
  await expect(card.getByRole('button', { name: /Open session/ })).toHaveCount(0);
  // Over the board, not the rail.
  const rail = (await page.getByRole('navigation', { name: 'Areas' }).boundingBox())!;
  expect((await card.boundingBox())!.x).toBeGreaterThanOrEqual(rail.x + rail.width);
  await readableFromTheChair(card);
  const fits = (await card.boundingBox())!;
  expect(fits.y + fits.height).toBeLessThanOrEqual(720);
  await expect(card.getByRole('button', { name: 'Send' })).toBeInViewport({ ratio: 1 });
  expect(await card.getByLabel('Claude’s message').evaluate((box) => box.scrollHeight > box.clientHeight)).toBe(true);
  await card.getByRole('button', { name: 'Close the card' }).click();
  await expect(card).toHaveCount(0);

  await top.locator('.ops-ask-label').click();
  await card.getByRole('textbox', { name: 'Reply' }).fill('Commit it, then run the e2e tests.');
  await card.getByRole('button', { name: 'Send' }).click();

  expect(await held).toEqual({ reply: 'Commit it, then run the e2e tests.' });
  await expect(card).toHaveCount(0);
  await expect(top).toHaveAttribute('aria-label', 'Needs you');
  await expect(top).toContainText('npm run build');

  await top.getByRole('button', { name: 'Deny' }).click();
  expect(await next).toEqual({ decision: 'deny' });
  await endSessions(request, repo, `${repo}-a`, `${repo}-b`);
});

// #47: Show the diff on the open card, read from a real repo the session works in.
test('Edge 2560×720: Show the diff lists the files, a file shows its lines, ‹ Files goes back, and Commit it stays in view and answers', async ({ page, request }) => {
  await onTheEdge(page, request);
  const folder = mkdtempSync(join(tmpdir(), 'wren-e2e-diff-'));
  const git = (...args: string[]) =>
    execFileSync('git', ['-C', folder, '-c', 'user.name=e2e', '-c', 'user.email=e2e@example.com', '-c', 'core.autocrlf=false', ...args], { stdio: 'pipe' });
  git('init', '-b', 'main');
  writeFileSync(join(folder, 'report.cs'), 'one\ntwo\nthree\n');
  git('add', '-A');
  git('commit', '-m', 'first');
  writeFileSync(join(folder, 'report.cs'), 'one\nTWO\nthree\n');
  writeFileSync(join(folder, 'query.cs'), 'new\n');
  const repo = uniqueRepo('diff');

  const held = holdQuestion(request, `${repo}-a`, repo, 'Built the report.\n\nShall I commit it?', 'issue-47', folder);
  const top = page.getByRole('region', { name: repo }).locator('.ops-ask');
  await top.locator('.ops-ask-label').click();
  const card = page.getByRole('dialog');
  const commit = card.getByRole('button', { name: 'Commit it' });
  const fitsTheEdge = async () => {
    await expect(commit).toBeInViewport({ ratio: 1 });
    await expect(card.getByRole('button', { name: 'Send' })).toBeInViewport({ ratio: 1 });
    const box = (await card.boundingBox())!;
    expect(box.y + box.height).toBeLessThanOrEqual(720);
    await readableFromTheChair(card);
  };

  // Files: the changed one and the untracked new one, each with green +n and red −n.
  await card.getByRole('button', { name: 'Show the diff' }).click();
  const list = card.getByRole('list', { name: 'Changed files' });
  await expect(list.getByRole('button')).toHaveText([/^query\.csnew\+1−0$/, /^report\.cs\+1−1$/]);
  await fitsTheEdge();

  // Then a file's lines, in 15px monospace, wrapped.
  await list.getByRole('button', { name: /report\.cs/ }).click();
  const lines = card.getByRole('region', { name: 'Lines of report.cs' }).locator('.ops-diff-line');
  await expect(lines).toHaveCount(5);
  expect(await lines.evaluateAll((all) => all.map((line) => line.textContent))).toEqual(['@@ -1,3 +1,3 @@', ' one', '-two', '+TWO', ' three']);
  expect(await lines.first().evaluate((line) => [getComputedStyle(line).fontSize, getComputedStyle(line).whiteSpace])).toEqual(['15px', 'pre-wrap']);
  await fitsTheEdge();

  // Then back.
  await card.getByRole('button', { name: '‹ Files' }).click();
  await expect(list).toBeVisible();
  await fitsTheEdge();

  await commit.click();
  expect(await held).toEqual({ reply: 'Yes, commit it.' });
  await expect(card).toHaveCount(0);
  await endSessions(request, repo, `${repo}-a`);
  rmSync(folder, { recursive: true, force: true, maxRetries: 3 });
});

// E4.
test('Edge 2560×720: an Ask answered in the session while its card is open stays, says so, and its buttons and Send stop', async ({ page, request }) => {
  await onTheEdge(page, request);
  const repo = uniqueRepo('elsewhere');
  const held = holdQuestion(request, `${repo}-a`, repo, 'Shall I commit it?', 'issue-46');
  const top = page.getByRole('region', { name: repo }).locator('.ops-ask');
  await top.locator('.ops-ask-label').click();
  const card = page.getByRole('dialog');
  await card.getByRole('textbox', { name: 'Reply' }).fill('Yes');

  // Mike answers in the session: its next prompt releases the Ask.
  await postEvent(request, 'UserPromptSubmit', `${repo}-a`, repo, 'issue-46', { prompt: 'Yes, commit it.' });

  expect(await held).toEqual({ reply: null });
  await expect(card.getByRole('status')).toHaveText('No longer waiting here.');
  await expect(card.getByRole('button', { name: 'Commit it' })).toBeDisabled();
  await expect(card.getByRole('button', { name: 'Send' })).toBeDisabled();
  await expect(card.getByRole('textbox', { name: 'Reply' })).toBeDisabled();
  await card.getByRole('button', { name: 'Close the card' }).click();
  await expect(card).toHaveCount(0);
  await endSessions(request, repo, `${repo}-a`);
});

test('a web page, even Wren’s own, cannot post an Ask', async ({ page }) => {
  await page.goto('/ops');

  const statuses = await page.evaluate(async () => {
    const ask = await fetch('/api/ops/asks', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ session_id: 'page', hook_event_name: 'PermissionRequest', repo: 'evil/page', branch: 'main', tool_name: 'Bash', tool_input: { command: 'x' } }),
    });
    const question = await fetch('/api/ops/asks', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ session_id: 'page', hook_event_name: 'Stop', repo: 'evil/page', branch: 'main', last_assistant_message: 'Commit it?' }),
    });
    return [ask.status, question.status];
  });

  expect(statuses).toEqual([403, 403]);
});
