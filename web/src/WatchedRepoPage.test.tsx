import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { WatchedRepoPage, reorder } from './WatchedRepoPage';
import { pageNav } from './PickRepos';
import { NOW, busySettings } from './settingsFixtures';
import type { Settings, WatchedRepo } from './settingsModel';
import type { Layout } from './layout';

const now = new Date(NOW);

function stubServer() {
  const calls: { method: string; url: string; body: unknown }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ method: init?.method ?? 'GET', url, body: init?.body ? JSON.parse(String(init.body)) : undefined });
      return new Response(null, { status: 204 });
    }),
  );
  return calls;
}

function show(fullName: string, options: { layout?: Layout; edit?: (settings: Settings, repo: WatchedRepo) => void } = {}) {
  const calls = stubServer();
  const settings = busySettings(now);
  const repo = settings.watched.find((watched) => watched.fullName === fullName)!;
  options.edit?.(settings, repo);
  render(<WatchedRepoPage settings={settings} now={now} layout={options.layout ?? 'normal'} repo={repo} />);
  return calls;
}

const INVENTORY = 'laurens-hope/laurens-hope-inventory';
const lastCall = (calls: { method: string; url: string; body: unknown }[], method: string) =>
  calls.filter((call) => call.method === method).at(-1) as { url: string; body: { branches: string[] } };

beforeEach(() => {
  vi.spyOn(pageNav, 'go').mockImplementation(() => {});
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

test('reorder moves one item to a new place', () => {
  expect(reorder(['a', 'b', 'c'], 0, 2)).toEqual(['b', 'c', 'a']);
  expect(reorder(['a', 'b', 'c'], 2, 0)).toEqual(['c', 'a', 'b']);
  expect(reorder(['a', 'b'], 1, 1)).toEqual(['a', 'b']);
});

test('the header has the repo, a way back, Check now and Stop watching', () => {
  const calls = show(INVENTORY);

  expect(screen.getByRole('heading', { name: 'laurens-hope-inventory' })).toBeTruthy();
  expect(screen.getByText('Watched')).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Watched repos' }).getAttribute('href')).toBe('/settings/watched-repos');

  fireEvent.click(screen.getByRole('button', { name: 'Check now' }));
  return waitFor(() => expect(calls.at(-1)).toMatchObject({ method: 'POST', url: `/api/settings/watched/${encodeURIComponent(INVENTORY)}/check` }));
});

test('Stop watching removes the repo and goes back to Settings', async () => {
  const calls = show(INVENTORY);

  fireEvent.click(screen.getByRole('button', { name: 'Stop watching' }));

  await waitFor(() => expect(pageNav.go).toHaveBeenCalledWith('/settings'));
  expect(calls.at(-1)).toMatchObject({ method: 'DELETE', url: `/api/settings/watched/${encodeURIComponent(INVENTORY)}` });
});

test('a repo on a broken GitHub account says so, with the last read date and the way to fix it', () => {
  show(INVENTORY);

  const notice = screen.getByRole('alert');
  expect(notice.textContent).toContain('GitHub · work expired 2 days ago');
  expect(notice.textContent).toContain('Branches, pushes and workflows below are from Nov 30, the last time Wren could read them.');
  expect(notice.textContent).toContain('Pipelines still come from AWS · work.');
  expect(within(notice).getByRole('link', { name: 'Replace the token' }).getAttribute('href')).toBe('/settings?account=gh-work');
});

test('the three facts: GitHub, AWS and the folder on this PC', () => {
  show(INVENTORY);

  expect(screen.getByText('laurens-hope/laurens-hope-inventory')).toBeTruthy();
  expect(screen.getByText('AWS · work')).toBeTruthy();
  expect(screen.getByText('2 pipelines on this repo')).toBeTruthy();
  expect(screen.getByText('C:\\Users\\mike\\source\\repos\\laurens-hope-inventory')).toBeTruthy();
  expect(screen.getByText('Found by Wren · on branch issue-142')).toBeTruthy();
});

test('a repo with no AWS account says so', () => {
  show('laurens-hope/laurens-hope-shared');

  expect(screen.getByText('No AWS account')).toBeTruthy();
});

test('a repo not on this PC gets a gray notice, Look again, and a disabled Add a folder', async () => {
  const calls = show('midavis1111/Vermeer');

  expect(screen.getByText('Wren looked in C:\\Users\\mike\\source\\repos and D:\\dev')).toBeTruthy();
  expect(screen.getAllByText('Not on this PC').length).toBe(2);
  expect((screen.getByRole('button', { name: 'Add a folder Wren looks in' }) as HTMLButtonElement).disabled).toBe(true);
  expect(screen.queryByRole('alert')).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Look again' }));
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ method: 'POST', url: '/api/settings/folders/look-again' }));
});

test('a repo whose pipelines cannot be read (AWS signed out) gets a red notice with the sign-in command', () => {
  show('midavis1111/MorningWord');

  const notice = screen.getByRole('alert');
  expect(notice.textContent).toContain('Pipeline can’t be read · AWS · personal signed out 3 h ago');
  expect(notice.textContent).toContain('aws sso login --profile personal');
  expect(within(notice).getByRole('link', { name: 'Open the account' }).getAttribute('href')).toBe('/settings?account=aws-personal');
});

test('a healthy repo has no notice', () => {
  show('midavis1111/Wren');

  expect(screen.queryByRole('alert')).toBeNull();
  expect(screen.queryByText('Not on this PC')).toBeNull();
});

test('the path of work runs from the work branches through each deploy branch', () => {
  show(INVENTORY);

  const steps = screen.getByRole('region', { name: 'Path of work' }).querySelectorAll('li');
  expect([...steps].map((step) => step.textContent)).toEqual([
    'issue-*Work branchesSessions work here',
    'masterCI onlyci.yml, e2e.yml',
    'stagingPipeline: stagingWatches staging',
    'productionPipeline: productionWatches production',
  ]);
});

test('deploy branches list in order with their facts, pipeline or CI only', () => {
  show(INVENTORY);

  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');
  expect(rows).toHaveLength(3);
  expect(rows[0].textContent).toContain('Branch exists · last push 2 h ago · runs ci.yml');
  expect(rows[0].textContent).toContain('No pipeline');
  expect(rows[0].textContent).toContain('CI only: nothing deploys from master');
  expect(rows[1].textContent).toContain('laurens-hope-inventory-admin-deploy-staging');
  expect(rows[1].textContent).toContain('Watches staging · 4 stages');
  expect(rows[2].textContent).toContain('Watches production · 5 stages, one waits for your approval');
});

test('a branch that does not exist says so', () => {
  show(INVENTORY, { edit: (_settings, repo) => (repo.deployBranches[0] = { ...repo.deployBranches[0], exists: false, lastPushAt: null }) });

  expect(screen.getByText('Branch not found on GitHub')).toBeTruthy();
});

test('Move down sends the new order straight away', async () => {
  const calls = show(INVENTORY);
  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');

  fireEvent.click(within(rows[0] as HTMLElement).getByRole('button', { name: 'Move down' }));

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['staging', 'master', 'production'] }));
  expect(lastCall(calls, 'PUT').url).toBe(`/api/settings/watched/${encodeURIComponent(INVENTORY)}/branches`);
});

test('Move up sends the new order, and the first and last rows cannot go past the ends', async () => {
  const calls = show(INVENTORY);
  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');

  expect((within(rows[0] as HTMLElement).getByRole('button', { name: 'Move up' }) as HTMLButtonElement).disabled).toBe(true);
  expect((within(rows[2] as HTMLElement).getByRole('button', { name: 'Move down' }) as HTMLButtonElement).disabled).toBe(true);

  fireEvent.click(within(rows[2] as HTMLElement).getByRole('button', { name: 'Move up' }));
  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['master', 'production', 'staging'] }));
});

test('dragging a row onto another reorders', async () => {
  const calls = show(INVENTORY);
  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');
  const data = { effectAllowed: '', setData: () => {} };

  fireEvent.dragStart(rows[2], { dataTransfer: data });
  fireEvent.dragOver(rows[0], { dataTransfer: data });
  fireEvent.drop(rows[0], { dataTransfer: data });

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['production', 'master', 'staging'] }));
});

test('Remove drops that branch from the list', async () => {
  const calls = show(INVENTORY);
  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');

  fireEvent.click(within(rows[1] as HTMLElement).getByRole('button', { name: 'Remove' }));

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['master', 'production'] }));
});

test('Add a branch opens a field; Add puts the name at the end, and a name already there is refused', async () => {
  const calls = show(INVENTORY);

  fireEvent.click(screen.getByRole('button', { name: 'Add a branch' }));
  const field = screen.getByLabelText('Branch name');
  fireEvent.change(field, { target: { value: 'master' } });
  expect(screen.getByText('Already on the list')).toBeTruthy();
  expect((screen.getByRole('button', { name: 'Add' }) as HTMLButtonElement).disabled).toBe(true);

  fireEvent.change(field, { target: { value: ' release ' } });
  fireEvent.click(screen.getByRole('button', { name: 'Add' }));

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['master', 'staging', 'production', 'release'] }));
  expect(screen.queryByLabelText('Branch name')).toBeNull();
});

test('the workflows are listed with what they run on', () => {
  show(INVENTORY);

  const section = screen.getByRole('region', { name: /GitHub Actions workflows/ });
  expect(section.textContent).toContain('found, nothing to set');
  expect(section.textContent).toContain('nightly.ymlNightly data checkschedule · 2:00 AM CT');
});

test('a repo with no workflows says Ops shows no CI for it', () => {
  show('midavis1111/Wren', { edit: (_settings, repo) => (repo.workflows = []) });

  expect(screen.getByText('No GitHub Actions workflows: Ops shows no CI for this repo.')).toBeTruthy();
});

test('the strip lays branches left to right with Move left, Move right and Remove', async () => {
  const calls = show(INVENTORY, { layout: 'strip' });

  expect(screen.getByRole('heading', { name: 'laurens-hope-inventory' })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Watched repos' })).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Check now' })).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Add a branch' })).toBeTruthy();
  expect(screen.getAllByRole('button', { name: 'Move left' })).toHaveLength(3);
  expect(screen.getAllByRole('button', { name: 'Move right' })).toHaveLength(3);
  expect(screen.queryByRole('button', { name: 'Move up' })).toBeNull();
  expect(screen.getByText('No pipeline · CI only')).toBeTruthy();
  expect(screen.getByText('Watches staging · 4 stages')).toBeTruthy();

  fireEvent.click(screen.getAllByRole('button', { name: 'Move right' })[0]);
  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['staging', 'master', 'production'] }));
});

test('the strip carries the same notice for a broken account', () => {
  show(INVENTORY, { layout: 'strip' });

  expect(screen.getByRole('alert').textContent).toContain('GitHub · work expired 2 days ago');
});
