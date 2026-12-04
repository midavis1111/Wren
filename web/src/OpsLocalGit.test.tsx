import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import { NOT_CONNECTED, type LocalGitRepo, type OpsFeeds } from './opsModel';
import type { Board, SessionView } from './sessionBoard';

// Local git lit up (#30): the "On this PC" sections and the Local git source pill, from the stream's sources.

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

function session(id: string, branch: string): SessionView {
  return {
    id,
    branch,
    issue: null,
    state: 'working',
    stateSince: minutesAgo(1),
    lastEventAt: minutesAgo(1),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: null,
    tasks: null,
    subagents: 0,
  };
}

const board = (sessions: SessionView[] = []): Board => ({
  repos: sessions.length ? [{ repo: 'laurenshope/inventory', sessions }] : [],
  failures: [],
  source: { status: 'ok', since: null },
});

const inventory: LocalGitRepo = {
  repo: 'laurenshope/inventory',
  status: 'ok',
  since: null,
  problem: null,
  against: 'staging',
  lastFetchAt: minutesAgo(12),
  mergedBranches: 3,
  folders: [
    { path: 'D:\\Repos\\inventory', branch: 'master', isMain: true, missing: false, uncommitted: 2, unpushed: 1, ahead: 1, behind: 4 },
    { path: 'D:\\Repos\\inventory-issue-142', branch: 'issue-142-bins', isMain: false, missing: false, uncommitted: 0, unpushed: 0, ahead: 0, behind: 0 },
  ],
};

function localGit(repos: LocalGitRepo[], status: 'fresh' | 'stale' | 'broken' = 'fresh'): OpsFeeds {
  return {
    ...NOT_CONNECTED,
    localGit: {
      status,
      since: minutesAgo(status === 'fresh' ? 30 : 1),
      readAt: minutesAgo(status === 'fresh' ? 0 : 2),
      problem: status === 'broken' ? 'git couldn’t be started' : null,
      data: Object.fromEntries(repos.map((repo) => [repo.repo, repo])),
    },
  };
}

function show(feeds: OpsFeeds, { layout = 'normal', sessions = [] as SessionView[], repo = 'laurenshope/inventory' as string | null } = {}) {
  return render(<OpsView board={board(sessions)} now={now} layout={layout as Layout} repo={repo} feeds={feeds} />);
}

const onThisPc = () => screen.getByRole('region', { name: 'On this PC' });
const pills = () => within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem');

for (const layout of ['normal', 'strip'] as const) {
  test(`${layout}: On this PC lists each folder with what's left in it, which worktree has a session, the last fetch and merged branches`, () => {
    show(localGit([inventory]), { layout, sessions: [session('s1', 'issue-142-bins')] });

    const rows = within(onThisPc()).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(rows[0].textContent).toContain('master');
    expect(rows[0].textContent).toContain('2 uncommitted · 1 unpushed · 1 ahead, 4 behind staging');
    expect(rows[0].getAttribute('data-status')).toBe('work');
    expect(rows[0].textContent).not.toContain('session here');
    expect(rows[1].textContent).toContain('issue-142-bins worktree');
    expect(rows[1].textContent).toContain('session here');
    expect(rows[1].textContent).toContain('Clean, even with staging');
    expect(onThisPc().textContent).toContain('Ahead and behind as of your last fetch, 12 min ago');
    expect(onThisPc().textContent).toContain('3 merged branches could be cleaned up');
  });
}

test('the Local git pill reads live while fresh', () => {
  show(localGit([inventory]));

  const pill = pills()[1];
  expect(pill.textContent).toBe('Local git · live');
  expect(pill.getAttribute('data-tone')).toBe('live');
});

test('stale, the Local git pill is dashed and says when it last read, and the section still shows the last good read', () => {
  show(localGit([inventory], 'stale'));

  const pill = pills()[1];
  expect(pill.textContent).toBe('Local git · read 2 min ago');
  expect(pill.getAttribute('data-tone')).toBe('stale');
  expect(onThisPc().querySelector('[data-fresh="stale"]')?.textContent).toBe('read 2 min ago');
  expect(within(onThisPc()).getAllByRole('listitem')).toHaveLength(2);
});

test('broken, the Local git pill is red and says so', () => {
  show(localGit([inventory], 'broken'));

  const pill = pills()[1];
  expect(pill.textContent).toBe('Local git broken');
  expect(pill.getAttribute('data-tone')).toBe('broken');
  expect(pill.getAttribute('title')).toBe('git couldn’t be started');
});

test('with the whole Local git source broken, On this PC looks broken, not stale: the red pill, the reason and when it last read, and its last folders dimmed', () => {
  show(localGit([inventory], 'broken'));

  expect(onThisPc().querySelector('.ops-cant-read')?.textContent).toBe('Can’t read');
  // git not starting isn't fixed in Settings, so no pointer there.
  expect(onThisPc().querySelector('.ops-cant-read-detail')?.textContent).toBe('git couldn’t be started. Last read at 2:58 PM CT.');
  expect(onThisPc().querySelector('[data-fresh]')).toBeNull();
  expect(within(onThisPc().querySelector('.ops-last-read') as HTMLElement).getAllByRole('listitem')).toHaveLength(2);
});

test('a fresh Local git source reads live on the section too, like its pill', () => {
  show(localGit([inventory]));

  expect(onThisPc().querySelector('.ops-fresh')?.textContent).toBe('live');
});

test('a missing worktree folder isn’t a failure: the head stays as it is, and only its row says Folder missing, with where to clear it', () => {
  const gone: LocalGitRepo = {
    ...inventory,
    folders: [inventory.folders[0], { path: 'D:\\Repos\\inventory-old', branch: '', isMain: false, missing: true, gone: true, uncommitted: 0, unpushed: 0, ahead: null, behind: null }],
  };
  show(localGit([gone]));

  const section = onThisPc();
  // No red pill: a deleted worktree is normal.
  expect(section.querySelector('.ops-cant-read')).toBeNull();
  expect(section.querySelector('.ops-section-head .ops-fresh')?.textContent).toBe('live');
  const rows = within(section).getAllByRole('listitem');
  expect(rows[0].textContent).toContain('master');
  expect(rows[1].getAttribute('data-status')).toBe('gone');
  expect(rows[1].querySelector('.ops-hollow')).toBeTruthy();
  expect(rows[1].querySelector('.ops-run-title')?.textContent).toBe('Folder missing');
  expect(rows[1].querySelector('.ops-folder-path')?.textContent).toBe('D:\\Repos\\inventory-old');
  const clear = within(rows[1]).getByRole('link', { name: 'Clear it in Settings' });
  expect(clear.getAttribute('href')).toBe('/settings?repo=laurenshope%2Finventory');
  expect(pills()[1].textContent).toBe('Local git · live');
});

test('a folder that is there but won’t read is the red Can’t read, and the others still list', () => {
  const broken: LocalGitRepo = {
    ...inventory,
    status: 'broken',
    since: minutesAgo(3),
    problem: 'Couldn’t read D:\\Repos\\inventory-old',
    folders: [inventory.folders[0], { path: 'D:\\Repos\\inventory-old', branch: '', isMain: false, missing: true, uncommitted: 0, unpushed: 0, ahead: null, behind: null }],
  };
  show(localGit([broken]));

  const section = onThisPc();
  expect(section.querySelector('.ops-cant-read')?.textContent).toBe('Can’t read · git failed');
  expect(section.textContent).toContain('Couldn’t read D:\\Repos\\inventory-old');
  const rows = within(section).getAllByRole('listitem');
  expect(rows[0].textContent).toContain('master');
  expect(rows[1].getAttribute('data-status')).toBe('failed');
  // The source itself is fine: only this repo is broken.
  expect(pills()[1].textContent).toBe('Local git · live');
});

test('a watched repo not on this PC says so, and that its CI and deploys still show', () => {
  show(localGit([{ ...inventory, status: 'notOnPc', folders: [], lastFetchAt: null, mergedBranches: null }]));

  expect(onThisPc().textContent).toContain('Not on this PC. Its CI and deploys still show');
  expect(within(onThisPc()).queryAllByRole('listitem')).toHaveLength(0);
});

test('a repo that isn’t watched gets no git state', () => {
  show(localGit([inventory]), { repo: 'someone/else' });

  expect(onThisPc().textContent).toContain('Not a watched repo');
});

test('before Local git has read once, On this PC says Not connected yet', () => {
  show(NOT_CONNECTED);

  expect(onThisPc().textContent).toContain('Not connected yet');
  expect(pills()[1].textContent).toBe('Local git · not connected yet');
});
