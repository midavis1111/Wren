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
  await expect(edge.getByText('No Claude sessions are running')).toBeVisible();
  const turnOff = marker.getByRole('button', { name: 'Turn off test mode' });
  expect((await turnOff.boundingBox())!.height).toBeGreaterThanOrEqual(48);

  // Working can't apply until a session exists; the Ops tab counts the simulated board.
  await expect(desk.getByRole('button', { name: 'A session goes Working' })).toBeDisabled();
  await desk.getByRole('button', { name: 'A session starts' }).click();
  await expect(desk.getByRole('navigation', { name: 'Areas' }).getByRole('link', { name: /^Ops 1 waiting$/ })).toBeVisible();
  await expect(edge.getByRole('region', { name: simulatedRepo })).toContainText('Your turn');
  await desk.getByRole('button', { name: 'A session goes Working' }).click();
  await expect(edge.getByRole('region', { name: simulatedRepo })).toContainText('Working');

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

test('no other website can turn test mode on or fire an event', async ({ request }) => {
  const foreign = { Origin: 'https://evil.example', 'Sec-Fetch-Site': 'cross-site' };

  expect((await request.put('/api/test/mode', { headers: foreign, data: { on: true } })).status()).toBe(403);
  expect((await request.post('/api/test/events', { headers: foreign, data: { id: 'session-start' } })).status()).toBe(403);

  const state = await request.get('/api/test', { headers: SAME_ORIGIN });
  expect((await state.json()).testMode).toBe(false);
});
