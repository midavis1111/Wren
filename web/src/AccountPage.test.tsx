import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AccountPage } from './AccountPage';
import { NOW, busySettings } from './settingsFixtures';
import type { Account, GitHubAccount, Settings } from './settingsModel';

const now = new Date(NOW);
const settings = busySettings(now);
const account = (id: string) => settings.accounts.find((candidate) => candidate.id === id) as Account;

interface Call {
  method: string;
  path: string;
  body: unknown;
}

let calls: Call[] = [];
let assign: ReturnType<typeof vi.fn>;

beforeEach(() => {
  calls = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: string, init?: RequestInit) => {
      calls.push({ method: init?.method ?? 'GET', path: String(input), body: init?.body ? JSON.parse(String(init.body)) : undefined });
      return new Response(null, { status: 204 });
    }),
  );
  assign = vi.fn();
  vi.stubGlobal('location', { ...window.location, assign });
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function show(target: Account, using: Settings = settings) {
  render(<AccountPage settings={using} now={now} layout="normal" account={target} />);
}

test('an expired GitHub token: red badge, what it cost, the facts, and the repos it feeds', () => {
  show(account('gh-work'));
  expect(screen.getByRole('heading', { name: 'GitHub · work' })).toBeTruthy();
  expect(screen.getByText('Expired 2 days ago')).toBeTruthy();
  const notice = screen.getByRole('alert');
  expect(within(notice).getByText(/^The token expired 2 days ago, Nov 30 at \d{1,2}:\d{2} [AP]M CT$/)).toBeTruthy();
  expect(within(notice).getByText(/Since then Ops can’t read 5 repos: no CI runs, branches or issues for them\. Pipelines still show; they come from AWS\./)).toBeTruthy();
  expect(within(notice).getByRole('button', { name: 'Replace the token' })).toBeTruthy();

  expect(screen.getByText('mdavis-lh in laurens-hope')).toBeTruthy();
  expect(screen.getByText('Ends …a7Q2 · saved on this PC, never shown')).toBeTruthy();
  expect(screen.getByText('Read-only: contents, actions, issues, deployments')).toBeTruthy();
  expect(screen.getByText('Nov 30 · 2 days ago')).toBeTruthy();
  expect(screen.getAllByRole('button', { name: 'Replace the token' })).toHaveLength(2);

  const feeds = screen.getByRole('region', { name: 'Feeds these watched repos' });
  expect(within(feeds).getByText('5')).toBeTruthy();
  expect(within(feeds).getAllByText('Can’t be read')).toHaveLength(5);
  expect(within(feeds).getByText('laurens-hope-site')).toBeTruthy();
});

test('an expiring token: solid amber badge and an amber Replace button', () => {
  const expiring: GitHubAccount = { ...(account('gh-personal') as GitHubAccount), expiresAt: new Date(now.getTime() + 6 * 86_400_000).toISOString() };
  show(expiring);
  expect(screen.getByText('Expires in 6 days')).toBeTruthy();
  expect(screen.getByText(/^The token ends Dec 8, in 6 days$/)).toBeTruthy();
  expect(screen.getByText(/Nothing stops until then\./)).toBeTruthy();
  expect(screen.getByText('Dec 8 · in 6 days')).toBeTruthy();
  const replace = screen.getAllByRole('button', { name: 'Replace the token' });
  expect(replace.some((button) => button.getAttribute('data-kind') === 'amber')).toBe(true);
});

test('a token that is fine has the OK badge and no notice', () => {
  show(account('gh-personal'));
  expect(within(screen.getByRole('heading', { name: 'GitHub · personal' }).parentElement!).getByText('OK')).toBeTruthy();
  expect(screen.queryByRole('alert')).toBeNull();
  expect(screen.getByText('Jan 11, 2027 · in 40 days')).toBeTruthy();
  expect(screen.getByText('2 min ago')).toBeTruthy();
  expect(screen.getByText('midavis1111')).toBeTruthy();
});

test('a signed-out AWS account shows the command to sign in and the pipelines it can’t read', () => {
  show(account('aws-personal'));
  expect(screen.getByText('Sign-in ended')).toBeTruthy();
  const notice = screen.getByRole('alert');
  expect(within(notice).getByText('Sign-in ended 3 h ago')).toBeTruthy();
  expect(within(notice).getByText('aws sso login --profile personal')).toBeTruthy();
  expect(within(notice).getByRole('button', { name: 'Check now' })).toBeTruthy();
  expect(screen.getByText('personal · SSO')).toBeTruthy();
  expect(screen.getByText('us-east-2 · Ohio')).toBeTruthy();
  expect(screen.getByText('7310 2208 4419')).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Change profile or region' })).toBeTruthy();
  const pipelines = screen.getByRole('region', { name: 'Pipelines it reads' });
  expect(within(pipelines).getByText('morningword-deploy-main')).toBeTruthy();
  expect(within(pipelines).getByText('midavis1111/MorningWord · main')).toBeTruthy();
  expect(within(pipelines).getAllByText('Can’t be read')).toHaveLength(2);
});

test('Check now asks the server to check this account', async () => {
  show(account('gh-personal'));
  fireEvent.click(screen.getByRole('button', { name: 'Check now' }));
  await waitFor(() => expect(calls).toContainEqual({ method: 'POST', path: '/api/settings/accounts/gh-personal/check', body: undefined }));
});

test('Replace the token opens the dialog for this account', () => {
  show(account('gh-work'));
  fireEvent.click(screen.getAllByRole('button', { name: 'Replace the token' })[0]);
  expect(screen.getByRole('dialog', { name: 'Replace the token' })).toBeTruthy();
});

test('Rename edits the title: Enter saves, Escape leaves it as it was', async () => {
  show(account('gh-personal'));
  fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
  let field = screen.getByLabelText('Account name') as HTMLInputElement;
  expect(field.value).toBe('GitHub · personal');
  fireEvent.change(field, { target: { value: 'GitHub · home' } });
  fireEvent.keyDown(field, { key: 'Escape' });
  expect(screen.queryByLabelText('Account name')).toBeNull();
  expect(screen.getByRole('heading', { name: 'GitHub · personal' })).toBeTruthy();
  expect(calls).toHaveLength(0);

  fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
  field = screen.getByLabelText('Account name') as HTMLInputElement;
  fireEvent.change(field, { target: { value: 'GitHub · home' } });
  fireEvent.keyDown(field, { key: 'Enter' });
  await waitFor(() => expect(calls).toContainEqual({ method: 'PUT', path: '/api/settings/accounts/gh-personal', body: { name: 'GitHub · home' } }));
  await waitFor(() => expect(screen.queryByLabelText('Account name')).toBeNull());
});

test('Remove names the repos it affects, and stops watching them only when asked', async () => {
  show(account('gh-work'));
  fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
  const dialog = screen.getByRole('dialog', { name: 'Remove GitHub · work?' });
  expect(within(dialog).getByText('Wren deletes its token from this PC. Nothing changes on GitHub; delete the token there too if you no longer need it.')).toBeTruthy();
  expect(within(dialog).getByText('These 5 watched repos stop showing GitHub work in Ops:')).toBeTruthy();
  expect(within(dialog).getByText('laurens-hope-site, laurens-hope-inventory, laurens-hope-media-site, laurens-hope-shared, laurens-hope-locket')).toBeTruthy();
  expect(within(dialog).getByText('Their pipelines keep showing: those come from AWS · work.')).toBeTruthy();

  fireEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
  await waitFor(() => expect(assign).toHaveBeenCalledWith('/settings'));
  expect(calls).toContainEqual({ method: 'DELETE', path: '/api/settings/accounts/gh-work?unwatch=false', body: undefined });
});

test('Also stop watching them sends unwatch=true; Keep it closes without removing', async () => {
  show(account('gh-work'));
  fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
  let dialog = screen.getByRole('dialog');
  fireEvent.click(within(dialog).getByRole('button', { name: 'Keep it' }));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(calls).toHaveLength(0);

  fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
  dialog = screen.getByRole('dialog');
  fireEvent.click(within(dialog).getByRole('checkbox', { name: 'Also stop watching them' }));
  fireEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
  await waitFor(() => expect(assign).toHaveBeenCalledWith('/settings'));
  expect(calls).toContainEqual({ method: 'DELETE', path: '/api/settings/accounts/gh-work?unwatch=true', body: undefined });
});

test('removing an AWS account says its repos keep their GitHub work', () => {
  show(account('aws-personal'));
  fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
  const dialog = screen.getByRole('dialog', { name: 'Remove AWS · personal?' });
  expect(within(dialog).getByText('These 2 watched repos stop showing pipelines in Ops:')).toBeTruthy();
  expect(within(dialog).getByText('Their GitHub work keeps showing: that comes from GitHub · personal.')).toBeTruthy();
});

test('a failed removal stays open and says so', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 500 })));
  show(account('gh-work'));
  fireEvent.click(screen.getByRole('button', { name: 'Remove' }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Remove' }));
  await screen.findByText('Wren couldn’t remove it. Try again.');
  expect(assign).not.toHaveBeenCalled();
});
