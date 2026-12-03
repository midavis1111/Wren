import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { WatchedRepoPage, pipelinesInPathOrder, reorder } from './WatchedRepoPage';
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

  expect(screen.getByText('None')).toBeTruthy();
  expect(screen.getByText('No pipeline in either AWS account')).toBeTruthy();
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
    'staginglaurens-hope-inventory-admin-deploy-stagingWatches staging',
    'productionlaurens-hope-inventory-admin-deploy-productionWatches production',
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

// set-repo-A-no-ci: midavis1111/Wren has one deploy branch, main, with no workflows and no pipeline.
const WREN = 'midavis1111/Wren';

test('no CI: the AWS fact says no pipeline in either AWS account', () => {
  show(WREN);

  expect(screen.getByText('None')).toBeTruthy();
  expect(screen.getByText('No pipeline in either AWS account')).toBeTruthy();
});

test('no CI: the path reads No CI · no pipeline', () => {
  show(WREN);

  const steps = screen.getByRole('region', { name: 'Path of work' }).querySelectorAll('li');
  expect(steps[1].textContent).toBe('mainNo CI · no pipelineOps shows branches and sessions only');
});

test('no CI: the branch row says no workflows run here and nothing deploys from main', () => {
  show(WREN);

  const row = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelector('li')!;
  expect(row.textContent).toContain('Branch exists · last push 20 min ago · no workflows run here');
  expect(row.textContent).toContain('No pipeline');
  expect(row.textContent).toContain('Nothing deploys from main');
});

test('no CI: two boxes say no pipeline builds it and no workflows are in it', () => {
  show(WREN);

  const pipelines = screen.getByRole('region', { name: 'Pipelines' });
  expect(pipelines.textContent).toContain('No pipeline builds this repo');
  expect(pipelines.textContent).toContain('Checked AWS · work and AWS · personal. That’s fine for a repo that runs only on this PC; Ops leaves out its Pipeline section.');
  const workflows = screen.getByRole('region', { name: 'GitHub Actions workflows' });
  expect(workflows.textContent).toContain('No workflows in this repo');
  expect(workflows.textContent).toContain('Wren looked in .github/workflows on main. Ops won’t show CI runs for it; add a workflow on GitHub and Wren finds it at the next check.');
});

test('no CI, in the strip: the same two boxes', () => {
  show(WREN, { layout: 'strip' });

  expect(screen.getByText('No pipeline builds this repo')).toBeTruthy();
  expect(screen.getByText('No workflows in this repo')).toBeTruthy();
  expect(screen.getByText('No CI · no pipeline')).toBeTruthy();
  expect(screen.getByText('No workflows run here · nothing deploys from main')).toBeTruthy();
  expect(screen.queryByText('No pipeline · CI only')).toBeNull();
});

test('in the strip, the Pipelines and workflows boxes have the same small label head (item 31)', () => {
  show(WREN, { layout: 'strip' });

  const pipelines = screen.getByRole('heading', { name: 'Pipelines' });
  const workflows = screen.getByRole('heading', { name: 'GitHub Actions workflows' });
  expect(workflows.tagName).toBe(pipelines.tagName);
  expect(workflows.className).toBe(pipelines.className);
});

test('a repo with pipelines has no Pipelines box', () => {
  show(INVENTORY);

  expect(screen.queryByText('No pipeline builds this repo')).toBeNull();
});

// set-repo-A-three-pipelines: long pipeline names show in full, in the path and in the list.
const LONG = 'laurens-hope-inventory-admin-deploy-production';

function threePipelines(_settings: Settings, repo: WatchedRepo) {
  const branch = (name: string, pipeline: string, stages: number, approval: boolean) => ({
    name,
    exists: true,
    lastPushAt: NOW,
    workflows: ['ci.yml'],
    pipeline: { name: pipeline, stages, approval },
  });
  repo.deployBranches = [
    branch('master', 'laurens-hope-inventory-staging', 4, false),
    branch('production', 'laurens-hope-inventory-production', 4, false),
    branch('admin-production', LONG, 5, true),
  ];
}

test('three pipelines: each full pipeline name is in the path and in the list', () => {
  show(INVENTORY, { edit: threePipelines });

  const path = screen.getByRole('region', { name: 'Path of work' });
  for (const name of ['laurens-hope-inventory-staging', 'laurens-hope-inventory-production', LONG]) {
    expect(within(path).getByText(name)).toBeTruthy();
  }
  const rows = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');
  expect(rows[2].textContent).toContain(LONG);
  expect(rows[2].textContent).toContain('Watches admin-production · 5 stages, one waits for your approval');
  expect(screen.getByText('3 pipelines on this repo')).toBeTruthy();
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

test('item 10: pipelines list in path order, left-out ones in place, off-path ones last by name', () => {
  const p = (name: string, branch: string, leftOut = false) => ({ name, branch, leftOut, stages: 3, approval: false });
  const found = [p('app-staging', 'staging'), p('app-production', 'production', true), p('zeta-preview', 'preview'), p('app-master', 'master'), p('alpha-qa', 'qa')];
  const names = pipelinesInPathOrder(found, ['master', 'staging', 'production']).map((pipeline) => pipeline.name);
  expect(names).toEqual(['app-master', 'app-staging', 'app-production', 'alpha-qa', 'zeta-preview']);
});

test('Rename turns a branch name into a field: Enter saves it in its place, Escape leaves it as it was', async () => {
  const calls = show(INVENTORY);
  const rows = () => screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li');

  fireEvent.click(within(rows()[1] as HTMLElement).getByRole('button', { name: 'Rename staging' }));
  const field = screen.getByLabelText('New name for staging') as HTMLInputElement;
  expect(field.value).toBe('staging');
  fireEvent.change(field, { target: { value: 'stage' } });
  fireEvent.keyDown(field, { key: 'Escape' });
  expect(screen.queryByLabelText('New name for staging')).toBeNull();
  expect(calls.filter((call) => call.method === 'PUT')).toHaveLength(0);

  fireEvent.click(within(rows()[1] as HTMLElement).getByRole('button', { name: 'Rename staging' }));
  fireEvent.change(screen.getByLabelText('New name for staging'), { target: { value: ' release ' } });
  fireEvent.keyDown(screen.getByLabelText('New name for staging'), { key: 'Enter' });

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['master', 'release', 'production'] }));
  expect(screen.queryByLabelText('New name for staging')).toBeNull();
});

test('Rename refuses a name already on the list, and an unchanged or empty name saves nothing', () => {
  const calls = show(INVENTORY);
  const row = screen.getByRole('region', { name: 'Deploy branches, in order' }).querySelectorAll('li')[2] as HTMLElement;

  fireEvent.click(within(row).getByRole('button', { name: 'Rename production' }));
  const field = screen.getByLabelText('New name for production');
  fireEvent.change(field, { target: { value: 'master' } });
  expect(screen.getByText('Already on the list')).toBeTruthy();
  fireEvent.keyDown(field, { key: 'Enter' });
  expect(screen.getByLabelText('New name for production')).toBeTruthy();

  fireEvent.change(field, { target: { value: '  ' } });
  fireEvent.keyDown(field, { key: 'Enter' });
  fireEvent.click(within(row).getByRole('button', { name: 'Rename production' }));
  fireEvent.keyDown(screen.getByLabelText('New name for production'), { key: 'Enter' });

  expect(calls.filter((call) => call.method === 'PUT')).toHaveLength(0);
});

test('the strip renames a branch card the same way', async () => {
  const calls = show(INVENTORY, { layout: 'strip' });

  fireEvent.click(within(screen.getByRole('article', { name: 'master' })).getByRole('button', { name: 'Rename master' }));
  fireEvent.change(screen.getByLabelText('New name for master'), { target: { value: 'main' } });
  fireEvent.keyDown(screen.getByLabelText('New name for master'), { key: 'Enter' });

  await waitFor(() => expect(lastCall(calls, 'PUT').body).toEqual({ branches: ['main', 'staging', 'production'] }));
});
