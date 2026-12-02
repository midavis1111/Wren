import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { SettingsHome } from './SettingsHome';
import { NOW, busySettings, dayOneSettings } from './settingsFixtures';
import { EMPTY_SETTINGS, type Settings } from './settingsModel';
import type { Layout } from './layout';

const now = new Date(NOW);

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

/** Stubs fetch and records every call; each answers 204. */
function stubServer() {
  const calls: { method: string; url: string }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ method: init?.method ?? 'GET', url });
      return new Response(null, { status: 204 });
    }),
  );
  return calls;
}

function show(settings: Settings, layout: Layout = 'normal', section?: string) {
  return render(<SettingsHome settings={settings} now={now} layout={layout} section={section} />);
}

test('busy: three things need you, in order: GitHub expired, AWS signed out, a repo not on this PC', () => {
  show(busySettings(now));

  const needs = screen.getByRole('region', { name: 'Things that need you' });
  expect(within(needs).getByRole('heading', { name: '3 things need you' })).toBeTruthy();
  const titles = [...needs.querySelectorAll('.set-notice-title')].map((title) => title.textContent);
  expect(titles).toEqual(['GitHub · work expired 2 days ago', 'AWS · personal: sign-in ended 3 h ago', 'midavis1111/Vermeer isn’t on this PC']);
  expect(needs.textContent).toContain('5 watched repos can’t be read');
  expect(needs.textContent).toContain('MorningWord’s and Vermeer’s pipelines can’t be read. Run this, then press Check:');
  expect(within(needs).getByText('aws sso login --profile personal')).toBeTruthy();
  expect(within(needs).getByRole('button', { name: 'Replace the token' })).toBeTruthy();
  expect(within(needs).getByRole('button', { name: 'Check' })).toBeTruthy();
  expect(within(needs).getByRole('button', { name: 'Look again' })).toBeTruthy();
});

test('busy: every account and every watched repo is a row, with its status', () => {
  show(busySettings(now));

  const accounts = screen.getByRole('region', { name: 'Accounts' });
  const rows = [...accounts.querySelectorAll('a.sh-account')];
  expect(rows.map((row) => row.querySelector('.sh-account-title')?.textContent)).toEqual(['GitHub · work', 'GitHub · personal', 'AWS · work', 'AWS · personal']);
  expect(rows[0].getAttribute('href')).toBe('/settings?account=gh-work');
  expect(rows[0].textContent).toContain('mdavis-lh in laurens-hope · Token ending …a7Q2');
  expect(rows[0].textContent).toContain('Expired 2 days ago');
  expect(rows[1].textContent).toContain('midavis1111 · Token ending …9fKc');
  expect(rows[1].textContent).toContain('OK');
  expect(rows[2].textContent).toContain('Profile lh-ops · us-east-1 · Account 4821 0937 1156');
  expect(rows[2].textContent).toContain('9 pipelines · checked 2 min ago');
  expect(rows[3].textContent).toContain('Sign-in ended');
  expect(rows[3].textContent).toContain('3 h ago · 2 pipelines can’t be read');

  const watched = screen.getByRole('region', { name: 'Watched repos' });
  expect(watched.querySelectorAll('a.set-repo-row')).toHaveLength(8);
  expect(within(watched).getByText('8 of 27')).toBeTruthy();
  expect(within(watched).getByText('Pipeline can’t be read')).toBeTruthy();
  expect(within(watched).getByText('Not on this PC')).toBeTruthy();
  expect(within(watched).getByRole('link', { name: 'Pick repos' }).getAttribute('href')).toBe('/settings?pick');
});

test('busy: the header says when it was last checked, and On this PC says what it found', () => {
  show(busySettings(now));

  expect(screen.getByText('Where Ops gets its data. Last checked 2 min ago.')).toBeTruthy();
  const pc = screen.getByRole('region', { name: 'On this PC' });
  expect(pc.textContent).toContain('Claude sessions · live');
  expect(pc.textContent).toContain('hook installed Nov 28');
  expect(pc.textContent).toContain('Local git · 7 of 8 repos found');
  expect(pc.textContent).toContain('Wren looks in C:\\Users\\mike\\source\\repos and D:\\dev');
  expect((within(pc).getByRole('button', { name: 'Change folders' }) as HTMLButtonElement).disabled).toBe(true);
});

test('with nothing wrong, the "need you" block is left out', () => {
  const settings = busySettings(now);
  settings.accounts = settings.accounts.filter((account) => account.id === 'gh-personal');
  settings.watched = settings.watched.filter((repo) => repo.githubAccountId === 'gh-personal' && repo.folder !== null);
  show(settings);

  expect(screen.queryByRole('region', { name: 'Things that need you' })).toBeNull();
});

test('an OK token ending within two weeks is an amber notice with Replace the token', () => {
  const settings = busySettings(now);
  const personal = settings.accounts.find((account) => account.id === 'gh-personal')!;
  if (personal.provider === 'github') personal.expiresAt = new Date(now.getTime() + 6 * 86_400_000).toISOString();
  show(settings);

  const needs = screen.getByRole('region', { name: 'Things that need you' });
  expect(within(needs).getByRole('heading', { name: '4 things need you' })).toBeTruthy();
  expect(needs.textContent).toContain('GitHub · personal expires in 6 days');
  expect(within(screen.getByRole('region', { name: 'Accounts' })).getByText('Expires in 6 days')).toBeTruthy();
});

test('Check everything, Check and Look again call the right endpoints', async () => {
  const calls = stubServer();
  show(busySettings(now));

  fireEvent.click(screen.getByRole('button', { name: 'Check everything' }));
  await waitFor(() => expect(calls).toContainEqual({ method: 'POST', url: '/api/settings/check' }));

  fireEvent.click(screen.getByRole('button', { name: 'Check' }));
  await waitFor(() => expect(calls).toContainEqual({ method: 'POST', url: '/api/settings/accounts/aws-personal/check' }));

  fireEvent.click(screen.getByRole('button', { name: 'Look again' }));
  await waitFor(() => expect(calls).toContainEqual({ method: 'POST', url: '/api/settings/folders/look-again' }));
});

test('a call that fails is said on the page, not swallowed', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 404 })));
  show(busySettings(now));

  fireEvent.click(screen.getByRole('button', { name: 'Check everything' }));
  expect((await screen.findByRole('alert')).textContent).toContain('couldn’t start that');
});

test('/settings/accounts and /settings/watched-repos scroll their section into view', () => {
  const scroll = vi.fn();
  Element.prototype.scrollIntoView = scroll;
  show(busySettings(now), 'normal', 'watched-repos');

  expect(scroll).toHaveBeenCalledTimes(1);
  expect(scroll.mock.contexts[0]).toBe(document.getElementById('watched-repos'));
  expect(document.getElementById('accounts')).toBeTruthy();
});

test('day one: the three steps, with the Claude sessions line live', () => {
  show(dayOneSettings(now));

  expect(screen.getByText(/Ops is empty because nothing is connected yet/)).toBeTruthy();
  expect(screen.getByText('Live. The hook on this PC is sending sessions, so Ops already shows them.')).toBeTruthy();
  expect(screen.getByText('Connect GitHub', { selector: '.sh-step-title' })).toBeTruthy();
  expect(screen.getByText('Connect AWS', { selector: '.sh-step-title' })).toBeTruthy();
  expect(screen.getByText('Pick repos to watch')).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Pick repos' }).getAttribute('href')).toBe('/settings?pick');
  expect(screen.getByText(/Local git starts on its own: Wren looks in C:\\Users\\mike\\source\\repos and D:\\dev/)).toBeTruthy();
  expect(screen.queryByText(/things? needs? you/)).toBeNull();
});

test('EMPTY_SETTINGS (the server\'s 404 today) is day one, and does not claim sessions are live', () => {
  show(EMPTY_SETTINGS);

  expect(screen.getByText('Connect GitHub', { selector: '.sh-step-title' })).toBeTruthy();
  expect(screen.queryByText(/Live\./)).toBeNull();
  expect(screen.getByText('Sessions show in Ops once the hook is installed on this PC.')).toBeTruthy();
});

test('strip: its own header, a tile per account with its colored top bar, and the watched repos summary', () => {
  show(busySettings(now), 'strip');

  expect(screen.getByRole('heading', { name: 'Settings' })).toBeTruthy();
  const summary = screen.getByRole('complementary', { name: 'Settings summary' });
  expect(summary.textContent).toContain('3');
  expect(summary.textContent).toContain('things need you');

  const tiles = ['GitHub · work', 'GitHub · personal', 'AWS · work', 'AWS · personal'].map((name) => screen.getByRole('region', { name }));
  expect(tiles.map((tile) => tile.getAttribute('data-tone'))).toEqual(['failed', 'ok', 'ok', 'failed']);
  expect(tiles[0].textContent).toContain('Expired 2 days ago');
  expect(tiles[0].textContent).toContain('Nov 30 · 5 watched repos can’t be read');
  expect(within(tiles[0]).getByRole('button', { name: 'Replace the token' })).toBeTruthy();
  expect(tiles[1].textContent).toContain('8 repos visible · 3 watched');
  expect(tiles[2].textContent).toContain('9 pipelines · 6 on watched repos');

  const watched = screen.getByRole('region', { name: 'Watched repos' });
  expect(watched.textContent).toContain('8 watched · 7 on this PC');
  expect(watched.textContent).toContain('5 can’t be read while GitHub · work is expired');
  expect(watched.textContent).toContain('Vermeer isn’t on this PC');
});

test('strip: "Show the sign-in command" reveals the command, and Look again calls the endpoint', async () => {
  const calls = stubServer();
  show(busySettings(now), 'strip');

  const tile = screen.getByRole('region', { name: 'AWS · personal' });
  expect(within(tile).queryByText('aws sso login --profile personal')).toBeNull();
  fireEvent.click(within(tile).getByRole('button', { name: 'Show the sign-in command' }));
  expect(within(tile).getByText('aws sso login --profile personal')).toBeTruthy();

  fireEvent.click(within(screen.getByRole('region', { name: 'Watched repos' })).getByRole('button', { name: 'Look again' }));
  await waitFor(() => expect(calls).toContainEqual({ method: 'POST', url: '/api/settings/folders/look-again' }));
});

test('strip day one: the same three steps, with large buttons', () => {
  show(dayOneSettings(now), 'strip');

  const connect = screen.getByRole('button', { name: 'Connect GitHub' });
  expect(connect.getAttribute('data-size')).toBe('large');
  expect(screen.getByRole('button', { name: 'Connect AWS' }).getAttribute('data-size')).toBe('large');
  expect(screen.getByRole('link', { name: 'Pick repos' }).getAttribute('data-size')).toBe('large');
});
