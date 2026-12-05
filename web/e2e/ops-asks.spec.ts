import { expect, test, type APIRequestContext } from '@playwright/test';
import { uniqueRepo } from './opsEvents';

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

test('a web page, even Wren’s own, cannot post an Ask', async ({ page }) => {
  await page.goto('/ops');

  const statuses = await page.evaluate(async () => {
    const ask = await fetch('/api/ops/asks', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ session_id: 'page', hook_event_name: 'PermissionRequest', repo: 'evil/page', branch: 'main', tool_name: 'Bash', tool_input: { command: 'x' } }),
    });
    return ask.status;
  });

  expect(statuses).toBe(403);
});
