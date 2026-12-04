import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { NOT_CONNECTED, type ActionsData, type ActionsRun, type OpsFeeds } from './opsModel';
import type { Board } from './sessionBoard';

// GitHub Actions lit up (#31): the GitHub Actions section and the GitHub source pill, from the stream's sources.

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const repo = 'laurenshope/inventory';
const board: Board = { repos: [], failures: [], source: { status: 'ok', since: null } };

function run(overrides: Partial<ActionsRun>): ActionsRun {
  return {
    workflow: 'ci.yml',
    branch: 'issue-142-bins',
    status: 'running',
    job: 'build',
    step: { name: 'Unit tests', number: 2, total: 3 },
    startedAt: minutesAgo(4),
    usualSeconds: 360,
    ranSeconds: null,
    failure: null,
    ...overrides,
  };
}

function github(data: ActionsData, status: 'fresh' | 'stale' | 'broken' = 'fresh'): OpsFeeds {
  return {
    ...NOT_CONNECTED,
    github: {
      status,
      since: minutesAgo(30),
      readAt: minutesAgo(status === 'fresh' ? 0 : 2),
      problem: status === 'broken' ? 'GitHub can’t be reached' : null,
      data: { [repo]: data },
    },
  };
}

function show(feeds: OpsFeeds) {
  return render(<OpsView board={board} now={now} layout="normal" repo={repo} feeds={feeds} />);
}

const actions = () => screen.getByRole('region', { name: 'GitHub Actions' });
const rows = () => within(actions()).getAllByRole('listitem').map((row) => row.textContent ?? '');

test('a running run shows its job and step, and no usual time while it is on pace', () => {
  show(github({ runs: [run({})], passed: null }));

  const [row] = rows();
  expect(row).toContain('build · Unit tests, step 2 of 3');
  expect(row).toContain('started 4 min ago');
  expect(row).not.toContain('usually');
  expect(row).not.toContain('slower than usual');
});

test('a run past twice its usual time says how much slower, with the usual time', () => {
  show(github({ runs: [run({ startedAt: minutesAgo(18) })], passed: null }));

  const [row] = rows();
  expect(row).toContain('started 18 min ago · usually 6 min');
  expect(row).toContain('3× slower than usual');
});

test('a failed run shows its job and the step it failed at, and passed runs sum up with their branches', () => {
  show(
    github({
      runs: [run({ status: 'failed', job: 'test', step: { name: 'Integration tests', number: 5, total: 7 }, ranSeconds: 240, startedAt: minutesAgo(13) })],
      passed: { count: 2, branches: ['main', 'staging'] },
    }),
  );

  const [failed, passed] = rows();
  expect(failed).toContain('Failed at test · Integration tests, step 5 of 7');
  expect(failed).toContain('ran 4 min');
  expect(passed).toContain('2 runs passed');
  expect(passed).toContain('main, staging');
});

test('a repo GitHub won’t read shows can’t read with the problem and a pointer to Settings, not its runs', () => {
  show(github({ runs: [run({})], passed: null, status: 'broken', problem: 'Its token can’t read Actions here' }));

  expect(within(actions()).getByText('Can’t read')).toBeTruthy();
  expect(actions().textContent).toContain('Its token can’t read Actions here. Check the account in Settings.');
  expect(within(actions()).queryByText(/Unit tests/)).toBeNull();
});

test('a broken GitHub source shows a red pill with its problem', () => {
  show(github({ runs: [], passed: null }, 'broken'));

  const pill = within(screen.getByRole('list', { name: 'Sources' })).getByText('GitHub broken').closest('li')!;
  expect(pill.getAttribute('title')).toBe('GitHub can’t be reached');
});

test('no runs on branches that matter reads as no recent runs', () => {
  show(github({ runs: [], passed: null }));

  expect(rows()).toEqual(['No recent runs']);
});
