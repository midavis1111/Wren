import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { WatchedRepoPage } from './WatchedRepoPage';
import { pageNav } from './PickRepos';
import { NOW, busySettings } from './settingsFixtures';
import type { WatchedRepo } from './settingsModel';

// The watched repo page on the real API (#28): AWS account, left-out pipelines, folders and check results.

const now = new Date(NOW);
const INVENTORY = 'laurens-hope/laurens-hope-inventory';
const REAL = `/api/settings/watched/${encodeURIComponent(INVENTORY)}`;

function show(fullName: string, edit: (repo: WatchedRepo) => void = () => {}) {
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
  edit(repo);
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

test('a failed pipeline check says so, and that the pipelines are from the last check that passed', () => {
  show(INVENTORY, (repo) => {
    repo.pipelines = pipelinesFor();
    repo.pipelineCheckFailed = { reason: 'accessDenied', action: 'codepipeline:GetPipeline', at: new Date(now.getTime() - 5 * 60_000).toISOString() };
  });

  const section = screen.getByRole('region', { name: 'Pipelines' });
  expect(section.textContent).toContain('The last check failed 5 min ago: access denied on codepipeline:GetPipeline. These are from the last check that passed.');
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
