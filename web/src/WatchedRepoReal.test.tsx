import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { WatchedRepoPage } from './WatchedRepoPage';
import { pageNav } from './PickRepos';
import { NOW, busySettings } from './settingsFixtures';
import type { Settings, WatchedRepo } from './settingsModel';

// The watched repo page on the real API (#28): AWS account, left-out pipelines, folders and check results.

const now = new Date(NOW);
const INVENTORY = 'laurens-hope/laurens-hope-inventory';
const REAL = `/api/settings/watched/${encodeURIComponent(INVENTORY)}`;

function show(fullName: string, edit: (repo: WatchedRepo, settings: Settings) => void = () => {}) {
  const calls: { method: string; url: string; body: unknown }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ method: init?.method ?? 'GET', url, body: init?.body ? JSON.parse(String(init.body)) : undefined });
      return new Response(null, { status: 204 });
    }),
  );
  const settings = busySettings(now);
  const repo = settings.watched.find((watched) => watched.fullName === fullName)!;
  edit(repo, settings);
  render(<WatchedRepoPage settings={settings} now={now} layout="normal" repo={repo} />);
  return calls;
}

const pipelinesFor = (leftOut: string[] = []) =>
  [
    { name: 'inventory-deploy-staging', stages: 4, approval: false, branch: 'staging' },
    { name: 'inventory-deploy-production', stages: 5, approval: true, branch: 'production' },
  ].map((pipeline) => ({ ...pipeline, leftOut: leftOut.includes(pipeline.name) }));

beforeEach(() => {
  vi.spyOn(pageNav, 'go').mockImplementation(() => {});
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

test('the AWS account can be changed to another account or to none', async () => {
  const calls = show(INVENTORY);

  fireEvent.click(screen.getByRole('button', { name: 'Change AWS account' }));
  fireEvent.change(screen.getByRole('combobox', { name: 'AWS account' }), { target: { value: 'aws-personal' } });
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ method: 'PUT', url: `${REAL}/aws`, body: { awsAccountId: 'aws-personal' } }));

  fireEvent.click(screen.getByRole('button', { name: 'Change AWS account' }));
  fireEvent.change(screen.getByRole('combobox', { name: 'AWS account' }), { target: { value: '' } });
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ url: `${REAL}/aws`, body: { awsAccountId: null } }));
});

test('the pipelines found are listed with when the check ran, and one can be left out and brought back', async () => {
  const calls = show(INVENTORY, (repo) => void (repo.pipelines = pipelinesFor(['inventory-deploy-production'])));

  const section = screen.getByRole('region', { name: 'Pipelines' });
  expect(section.textContent).toContain('Checked 2 min ago');
  const production = within(section).getByText('inventory-deploy-production').closest('li')!;
  expect(production.textContent).toContain('Left out');

  fireEvent.click(within(section).getByRole('button', { name: 'Leave out inventory-deploy-staging' }));
  await waitFor(() =>
    expect(calls.at(-1)).toMatchObject({ method: 'PUT', url: `${REAL}/left-out`, body: { pipelines: ['inventory-deploy-production', 'inventory-deploy-staging'] } }),
  );

  fireEvent.click(within(section).getByRole('button', { name: 'Include inventory-deploy-production' }));
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ url: `${REAL}/left-out`, body: { pipelines: [] } }));
});

test('a repo whose pipelines are all left out is not told that no pipeline builds it', () => {
  show(INVENTORY, (repo) => {
    repo.pipelines = pipelinesFor(['inventory-deploy-staging', 'inventory-deploy-production']);
    for (const branch of repo.deployBranches) branch.pipeline = null;
  });

  expect(screen.queryByText('No pipeline builds this repo')).toBeNull();
  expect(screen.getAllByText('Left out')).toHaveLength(2);
});

test('a failed pipeline check says why in plain words, naming the AWS action only for a refused permission', () => {
  show(INVENTORY, (repo) => {
    repo.pipelines = pipelinesFor();
    repo.pipelineCheckFailed = { reason: 'accessDenied', action: 'codepipeline:GetPipeline', at: new Date(now.getTime() - 5 * 60_000).toISOString() };
  });

  const section = screen.getByRole('region', { name: 'Pipelines' });
  expect(section.textContent).toContain(
    'The last check failed 5 min ago: not allowed to read pipelines (codepipeline:GetPipeline). These are from the last check that passed.',
  );
});

test('a pipeline check that failed because AWS signed out names the account and no action', () => {
  show(INVENTORY, (repo) => {
    repo.pipelines = pipelinesFor();
    repo.pipelineCheckFailed = { reason: 'signedOut', action: 'codepipeline:GetPipeline', at: new Date(now.getTime() - 10 * 60_000).toISOString() };
  });

  const section = screen.getByRole('region', { name: 'Pipelines' });
  expect(section.textContent).toContain('The last check failed 10 min ago: AWS · work is signed out. These are from the last check that passed.');
  expect(section.textContent).not.toContain('codepipeline');
});

test('choosing None says so, not that Wren looked and found no pipeline', () => {
  show(INVENTORY, (repo) => {
    repo.awsAccountId = null;
    repo.awsChosen = true;
    repo.pipelines = [];
    for (const branch of repo.deployBranches) branch.pipeline = null;
  });

  expect(screen.getByText('You chose no AWS account for this repo')).toBeTruthy();
  expect(screen.getByText('No AWS account chosen')).toBeTruthy();
  expect(screen.getByText('Wren doesn’t look for pipelines for this repo. Ops leaves out its Pipeline section.')).toBeTruthy();
  expect(screen.queryByText(/No pipeline in/)).toBeNull();
  expect(screen.queryByText(/^Checked AWS/)).toBeNull();
});

test('a repo Wren looked for and found no pipeline keeps saying where it looked', () => {
  show(INVENTORY, (repo) => {
    repo.awsAccountId = null;
    repo.pipelines = [];
    for (const branch of repo.deployBranches) branch.pipeline = null;
  });

  expect(screen.getByText('No pipeline in either AWS account')).toBeTruthy();
  expect(screen.getByText('No pipeline builds this repo')).toBeTruthy();
});

test('a left-out pipeline is named on its branch’s path box and deploy row', () => {
  show(INVENTORY, (repo) => {
    repo.pipelines = pipelinesFor(['inventory-deploy-production']);
    repo.deployBranches.find((branch) => branch.name === 'production')!.pipeline = null;
  });

  expect(screen.getByText('Left out: inventory-deploy-production')).toBeTruthy();
  expect(screen.getByText('You left out inventory-deploy-production')).toBeTruthy();
  // A branch that never had a pipeline keeps its words.
  expect(screen.queryByText('Left out: inventory-deploy-staging')).toBeNull();
});

test('every folder cleared says Mike cleared them, not that Wren couldn’t find it', () => {
  const folders = ['C:\\a\\inventory', 'D:\\dev\\inventory-issue-150', 'D:\\dev\\inventory-issue-151'];
  show(INVENTORY, (repo, settings) => {
    repo.folder = null;
    repo.worktrees = [];
    repo.clearedFolders = folders;
    // A healthy GitHub account, so the folder's notice is the one on top.
    for (const account of settings.accounts) account.health = { state: 'ok' };
  });

  expect(screen.getByText('Cleared')).toBeTruthy();
  expect(screen.getByText('You cleared 3 folders. Wren won’t match them again.')).toBeTruthy();
  expect(screen.getByText('No folder on this PC')).toBeTruthy();
  expect(screen.getByText(/^You cleared this repo’s folders\. Ops shows its GitHub work and pipelines, but not Claude sessions\./)).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Look again' })).toBeTruthy();
  expect(screen.queryByText(/^Wren looked in/)).toBeNull();
});

test('one folder cleared names it', () => {
  show(INVENTORY, (repo) => {
    repo.folder = null;
    repo.clearedFolders = ['C:\\a\\inventory'];
  });

  expect(screen.getByText('You cleared C:\\a\\inventory.')).toBeTruthy();
});

test('on the strip, Leave out and Include are 48px buttons', () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 204 })));
  const settings = busySettings(now);
  const repo = settings.watched.find((watched) => watched.fullName === INVENTORY)!;
  repo.pipelines = pipelinesFor(['inventory-deploy-production']);
  render(<WatchedRepoPage settings={settings} now={now} layout="strip" repo={repo} />);

  for (const name of ['Leave out inventory-deploy-staging', 'Include inventory-deploy-production']) {
    const button = screen.getByRole('button', { name });
    expect(button.className).toContain('set-button');
    expect(button.getAttribute('data-size')).toBe('large');
  }
});

test('the folder and its worktrees are listed, and each can be cleared', async () => {
  const calls = show(INVENTORY, (repo) => void (repo.worktrees = [{ path: 'D:\\dev\\inventory-issue-7', branch: 'issue-7' }]));

  expect(screen.getByText('D:\\dev\\inventory-issue-7')).toBeTruthy();
  expect(screen.getByText('Worktree · on branch issue-7')).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Clear D:\\dev\\inventory-issue-7' }));
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ method: 'POST', url: `${REAL}/folders/clear`, body: { path: 'D:\\dev\\inventory-issue-7' } }));

  const main = 'C:\\Users\\mike\\source\\repos\\laurens-hope-inventory';
  fireEvent.click(screen.getByRole('button', { name: `Clear ${main}` }));
  await waitFor(() => expect(calls.at(-1)).toMatchObject({ url: `${REAL}/folders/clear`, body: { path: main } }));
});

test('a repo whose workflows have not been listed yet is not called no CI', () => {
  show(INVENTORY, (repo) => {
    repo.workflows = [];
    repo.noCi = false;
  });

  expect(screen.queryByText('No workflows in this repo')).toBeNull();
  expect(screen.getByText('Wren hasn’t listed this repo’s workflows yet.')).toBeTruthy();
});

test('a repo whose workflows were listed and are none is called no CI', () => {
  show(INVENTORY, (repo) => {
    repo.workflows = [];
    repo.noCi = true;
  });

  expect(screen.getByText('No workflows in this repo')).toBeTruthy();
});

test('a repo its healthy GitHub account no longer lists is flagged as not readable', () => {
  show('midavis1111/Wren', (repo) => void (repo.cantRead = true));

  expect(screen.getByRole('alert').textContent).toContain('GitHub · personal no longer lists this repo');
});
