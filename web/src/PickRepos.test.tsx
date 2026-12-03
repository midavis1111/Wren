import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { PickRepos, pageNav } from './PickRepos';
import { NOW, busyCandidates, busySettings } from './settingsFixtures';

const now = new Date(NOW);

/** Stubs fetch: candidates answer with the busy fixture; every other call is recorded and answers 204. */
function stubServer() {
  const calls: { method: string; url: string; body: unknown }[] = [];
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    calls.push({ method, url, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    if (url === '/api/settings/repos/candidates') return Response.json(busyCandidates(now));
    return new Response(null, { status: 204 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return calls;
}

async function show() {
  const calls = stubServer();
  render(<PickRepos settings={busySettings(now)} now={now} layout="normal" />);
  await screen.findByText('laurens-hope-site');
  return calls;
}

const group = (name: string) => screen.getByRole('region', { name });
const names = (section: HTMLElement) => within(section).getAllByRole('checkbox').map((box) => box.getAttribute('aria-label'));

beforeEach(() => {
  vi.spyOn(pageNav, 'go').mockImplementation(() => {});
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

test('every account is a group with its owner, repo count and, when broken, when it was last read', async () => {
  await show();

  expect(screen.getByPlaceholderText('Filter 27 repos')).toBeTruthy();
  expect(screen.getByText('laurens-hope · 19 repos · read Nov 30, before the token expired')).toBeTruthy();
  expect(screen.getByText('midavis1111 · 8 repos')).toBeTruthy();
});

test('ticks start from the watched repos', async () => {
  await show();

  expect(screen.getByText('8 ticked')).toBeTruthy();
  expect((screen.getByRole('checkbox', { name: 'laurens-hope-site' }) as HTMLInputElement).checked).toBe(true);
  expect((screen.getByRole('checkbox', { name: 'order-export-lambda' }) as HTMLInputElement).checked).toBe(false);
});

test('repos are sorted by last push, newest first, even where the list came in another order', async () => {
  await show();

  // The fixture lists site before inventory, but inventory was pushed an hour later than site's 2 h.
  expect(names(group('GitHub · work')).slice(0, 3)).toEqual(['laurens-hope-inventory', 'laurens-hope-site', 'laurens-hope-media-site']);
});

test('repos pushed over six months ago collapse behind a button that shows them, then hides them again', async () => {
  await show();

  expect(screen.queryByText('old-checkout')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: '+ 9 more pushed over 6 months ago' }));

  expect(screen.getByText('old-checkout')).toBeTruthy();
  expect(screen.queryByRole('button', { name: '+ 9 more pushed over 6 months ago' })).toBeNull();
  // The personal account's own group is still collapsed.
  expect(screen.getByRole('button', { name: '+ 3 more pushed over 6 months ago' })).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Hide older repos' }));
  expect(screen.queryByText('old-checkout')).toBeNull();
  expect(screen.getByRole('button', { name: '+ 9 more pushed over 6 months ago' })).toBeTruthy();
});

test('the filter looks through every repo, old ones included', async () => {
  await show();

  fireEvent.change(screen.getByLabelText('Filter repos'), { target: { value: 'OLD-' } });

  expect(screen.getByText('old-checkout')).toBeTruthy();
  expect(screen.getByText('midavis1111/old-blog')).toBeTruthy();
  expect(screen.queryByText('laurens-hope-site')).toBeNull();
});

test('Only on this PC hides the repos Wren did not find a folder for', async () => {
  await show();
  expect(screen.getByText('laurens-hope-email-templates')).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Only on this PC' }));

  expect(screen.queryByText('laurens-hope-email-templates')).toBeNull();
  expect(screen.getByText('laurens-hope-site')).toBeTruthy();
});

test('Tick none clears one account and leaves the other', async () => {
  await show();

  fireEvent.click(within(group('GitHub · work')).getByRole('button', { name: 'Tick none' }));

  expect(screen.getByText('3 ticked')).toBeTruthy();
  expect((screen.getByRole('checkbox', { name: 'midavis1111/Wren' }) as HTMLInputElement).checked).toBe(true);
});

test('each row says when it was pushed, whether it is on this PC and how many pipelines it has', async () => {
  await show();

  const row = screen.getByRole('checkbox', { name: 'laurens-hope-media-site' }).closest('label')!;
  expect(row.textContent).toContain('pushed 1 day ago');
  expect(row.textContent).toContain('on this PC');
  expect(row.textContent).toContain('1 pipeline');
  expect(screen.getByRole('checkbox', { name: 'laurens-hope-email-templates' }).closest('label')!.textContent).toContain('not on this PC');
});

test('Save sends every ticked repo by full name, then opens the newly ticked repo', async () => {
  const calls = await show();

  fireEvent.click(screen.getByRole('checkbox', { name: 'laurens-hope-site' }));
  fireEvent.click(screen.getByRole('checkbox', { name: 'avatax-sync' }));
  expect(screen.getByText('8 ticked')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(pageNav.go).toHaveBeenCalledWith('/settings?repo=avatax-sync'));
  const save = calls.find((call) => call.method === 'PUT');
  expect(save?.url).toBe('/api/settings/watched');
  expect((save?.body as { repos: string[] }).repos.sort()).toEqual(
    [
      'laurens-hope/avatax-sync',
      'laurens-hope/laurens-hope-inventory',
      'laurens-hope/laurens-hope-locket',
      'laurens-hope/laurens-hope-media-site',
      'laurens-hope/laurens-hope-shared',
      'midavis1111/MorningWord',
      'midavis1111/Vermeer',
      'midavis1111/Wren',
    ].sort(),
  );
});

test('several newly ticked: Save opens the first one ticked', async () => {
  await show();

  fireEvent.click(screen.getByRole('checkbox', { name: 'order-export-lambda' }));
  fireEvent.click(screen.getByRole('checkbox', { name: 'avatax-sync' }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(pageNav.go).toHaveBeenCalledWith('/settings?repo=order-export-lambda'));
});

test('nothing newly ticked (only unticks): Save goes back to Settings', async () => {
  await show();

  fireEvent.click(screen.getByRole('checkbox', { name: 'laurens-hope-site' }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(pageNav.go).toHaveBeenCalledWith('/settings'));
});

test('there is a way back to Settings', async () => {
  await show();

  expect(screen.getByRole('link', { name: 'Settings' }).getAttribute('href')).toBe('/settings');
});
