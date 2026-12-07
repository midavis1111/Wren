import { expect, test, type APIRequestContext } from '@playwright/test';
import { postEvent, quietTheBoard, uniqueRepo } from './opsEvents';

/**
 * Holds a PermissionRequest the way the hook does: posted to the asks endpoint from a program (no Origin, no
 * Sec-Fetch-Site), waiting for the answer. Resolves with what Wren answers the hook.
 */
async function holdAsk(request: APIRequestContext, sessionId: string, repo: string, command: string) {
  const response = await request.post('/api/ops/asks', {
    data: {
      session_id: sessionId,
      hook_event_name: 'PermissionRequest',
      cwd: 'D:\\x',
      permission_mode: 'default',
      repo,
      branch: 'issue-44',
      tool_name: 'Bash',
      tool_input: { command, description: 'Run it' },
    },
    timeout: 60_000,
  });
  expect(response.status()).toBe(200);
  return (await response.json()) as { decision: string | null };
}

const LONG_COMMAND =
  'dotnet test LaurensHope.Inventory.slnx --configuration Release --filter "FullyQualifiedName~LowStockReportTests|FullyQualifiedName~AdminDashboardTests" ' +
  '--logger "trx;LogFileName=low-stock-report.trx" --results-directory ./artifacts/test-results --collect "XPlat Code Coverage" -- RunConfiguration.TestSessionTimeout=600000 END-OF-COMMAND';

// Eval 10, on the Edge's own size.
test('Edge 2560×720: a Needs you card shows its own Ask’s whole command, and its Allow and Deny answer only that Ask', async ({ page, request }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  await expect(page.getByRole('main').getByText('waiting on you')).toBeVisible();
  await quietTheBoard(page, request);
  const repo = uniqueRepo('ask');
  const other = uniqueRepo('ask-other');

  const held = holdAsk(request, `${repo}-s`, repo, LONG_COMMAND);
  const otherHeld = holdAsk(request, `${other}-s`, other, 'git push origin issue-44');
  let otherSettled = false;
  void otherHeld.then(() => (otherSettled = true));

  const card = page.getByRole('region', { name: repo }).getByRole('article', { name: 'Needs you' });
  await expect(card).toContainText('Bash');
  await card.getByRole('button', { name: 'Show all' }).click();
  const command = card.locator('.ops-ask-text');
  await expect(command).toHaveText(LONG_COMMAND);
  await expect(command.getByText('END-OF-COMMAND')).toBeVisible();
  // Buttons 48-64px tall, and no type under 15px on the card.
  const allow = card.getByRole('button', { name: 'Allow' });
  const height = (await allow.boundingBox())!.height;
  expect(height).toBeGreaterThanOrEqual(48);
  expect(height).toBeLessThanOrEqual(64);
  const smallest = await card.evaluate((element) =>
    Math.min(...[element, ...element.querySelectorAll('*')].filter((node) => node.textContent?.trim()).map((node) => parseFloat(getComputedStyle(node).fontSize))),
  );
  expect(smallest).toBeGreaterThanOrEqual(15);

  await allow.click();

  expect(await held).toEqual({ decision: 'allow' });
  await expect(card).toHaveCount(0);
  // The other repo's Ask is still held, and still answers as itself.
  await page.waitForTimeout(300);
  expect(otherSettled).toBe(false);
  await page.getByRole('region', { name: other }).getByRole('article', { name: 'Needs you' }).getByRole('button', { name: 'Deny' }).click();
  expect(await otherHeld).toEqual({ decision: 'deny' });
});

/** Holds a Stop the way the hook does. Resolves with what Wren answers the hook. */
async function holdQuestion(request: APIRequestContext, sessionId: string, repo: string, message: string) {
  const response = await request.post('/api/ops/asks', {
    data: {
      session_id: sessionId,
      hook_event_name: 'Stop',
      stop_hook_active: false,
      cwd: 'D:\\x',
      permission_mode: 'default',
      repo,
      branch: 'issue-45',
      last_assistant_message: message,
    },
    timeout: 60_000,
  });
  expect(response.status()).toBe(200);
  return (await response.json()) as { reply: string | null };
}

// E10b, on the Edge's own size.
test('Edge 2560×720: a Your turn card quotes its own Ask’s last paragraph and prompt, and Commit it answers only that Ask', async ({ page, request }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/ops');
  await expect(page.getByRole('main').getByText('waiting on you')).toBeVisible();
  await quietTheBoard(page, request);
  // One repo with two sessions asking, on one branch: the board is shared, and every repo active at once narrows the
  // other tests' columns. The Re: line tells the two cards apart.
  const repo = uniqueRepo('question');
  await postEvent(request, 'UserPromptSubmit', `${repo}-a`, repo, 'issue-45', { prompt: 'Build the low-stock report' });
  await postEvent(request, 'UserPromptSubmit', `${repo}-b`, repo, 'issue-45', { prompt: 'Tidy the branch' });

  const plan = 'Plan: rebase onto main,\nthen force-push,\nthen delete the old branch.\nShall I commit it first?';
  const held = holdQuestion(request, `${repo}-a`, repo, `The low-stock report is built and the tests pass.\n\n${plan}`);
  const otherHeld = holdQuestion(request, `${repo}-b`, repo, 'Committed as abc123. Want me to push the branch?');
  let otherSettled = false;
  void otherHeld.then(() => (otherSettled = true));

  const cards = page.getByRole('region', { name: repo }).getByRole('article', { name: 'Your turn' });
  const card = cards.filter({ hasText: 'Re: Build the low-stock report' });
  const quoted = card.locator('.ops-ask-question');
  await expect(quoted).toHaveText(plan);
  // Folded to three of its four lines until Show all; then all four show.
  await expect(quoted).toHaveAttribute('data-open', 'false');
  const folded = (await quoted.boundingBox())!.height;
  await card.getByRole('button', { name: 'Show all' }).click();
  await expect(quoted).toHaveAttribute('data-open', 'true');
  const opened = (await quoted.boundingBox())!.height;
  expect(opened).toBeGreaterThan(folded * 1.2);
  const otherCard = cards.filter({ hasText: 'Re: Tidy the branch' });
  await expect(otherCard.locator('.ops-ask-question')).toHaveText('Committed as abc123. Want me to push the branch?');
  // Read from the final sentence alone: Push, not Commit it.
  await expect(otherCard.getByRole('button', { name: 'Push' })).toBeVisible();
  await expect(otherCard.getByRole('button', { name: 'Commit it' })).toHaveCount(0);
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
  // The other session's question is still held, and a reply answers it as typed.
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
