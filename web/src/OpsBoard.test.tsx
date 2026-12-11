import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import type { OpsFeeds } from './opsModel';
import type { Board, FailureView, RepoRow, SessionView } from './sessionBoard';
import { formatClock } from './time';
import { POINTER_HIDDEN_KEY } from './OpsParts';
import { busySettings } from './settingsFixtures';
import { opsPointer, type OpsPointer } from './settingsModel';

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

function session(fields: Partial<SessionView> & Pick<SessionView, 'id'>): SessionView {
  return {
    branch: 'main',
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
    ...fields,
  };
}

function board(repos: RepoRow[], extra: Partial<Board> = {}): Board {
  return { repos, failures: [], source: { status: 'ok', since: null }, ...extra };
}

function failure(sessionId: string, repo: string, minutes = 2): FailureView {
  return { sessionId, repo, branch: 'main', error: 'rate_limit', message: 'Rate limit reached. The turn stopped.', at: minutesAgo(minutes) };
}

function show(value: Board | null, { layout = 'normal', repo = null, feeds, pointer }: { layout?: Layout; repo?: string | null; feeds?: OpsFeeds; pointer?: OpsPointer } = {}) {
  return render(<OpsView board={value} now={now} layout={layout} repo={repo} feeds={feeds} pointer={pointer} />);
}

const sessionItems = () => [...document.querySelectorAll<HTMLElement>('.ops-session')];
const sessionItem = () => {
  const items = sessionItems();
  expect(items).toHaveLength(1);
  return items[0];
};

const repoNames = () => screen.getAllByRole('region').filter((region) => region.classList.contains('ops-repo')).map((region) => region.getAttribute('aria-label'));

test('before the first board arrives, it says it is connecting, never that nothing is happening', () => {
  show(null);

  expect(screen.getByText(/Connecting/)).toBeTruthy();
  expect(screen.queryByText('No Claude sessions are running')).toBeNull();
});

test('strip: an empty board says nothing is running, how many repos Wren watches, and what finished last', () => {
  show(board([]), {
    layout: 'strip',
    feeds: {
      localGit: { status: 'fresh', since: minutesAgo(5), readAt: minutesAgo(0), problem: null, data: { 'a/one': { repo: 'a/one', status: 'ok', since: null, problem: null, against: 'main', lastFetchAt: null, mergedBranches: null, folders: [] } } },
      github: { status: 'fresh', since: minutesAgo(5), readAt: minutesAgo(0), problem: null, data: { 'a/one': { runs: [], passed: null, finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: minutesAgo(40), headSha: 'abc' }] } } },
      aws: { status: 'notConnected' },
    },
  });

  const card = screen.getByRole('region', { name: 'Nothing running' });
  expect(card.textContent).toContain('No Claude sessions, runs or walks right now. Wren is watching 1 repo; they show up here the moment something starts.');
  const finished = within(screen.getByRole('list', { name: 'Last finished' })).getAllByRole('listitem');
  expect(finished.map((line) => line.textContent)).toEqual(['ci.yml · oneActionPassed40 min ago']);
  // No summary panel on the Edge: no headline count, clock or pills.
  expect(screen.queryByText('waiting on you')).toBeNull();
  expect(screen.queryByRole('list', { name: 'Sources' })).toBeNull();
});

for (const layout of ['normal'] as const) {
  test(`${layout}: an empty board says no sessions are running, with a zero count and no empty quiet line`, () => {
    show(board([]), { layout });

    expect(screen.getByText('No Claude sessions are running')).toBeTruthy();
    expect(screen.getByText('Start a session in any repo and it shows here within a second.')).toBeTruthy();
    expect(screen.getByText('waiting on you').previousElementSibling?.textContent).toBe('0');
    expect(screen.queryByText(/quiet repos?$/)).toBeNull();
    expect(screen.queryByText(/repos? active/)).toBeNull();
  });
}

for (const layout of ['normal', 'strip'] as const) {
  test(`${layout}: in test mode every Ops screen says it shows test data, with the way out`, () => {
    const leave = vi.fn();
    const busy = board([{ repo: 'laurens-hope/laurens-hope-site', sessions: [session({ id: 'sim-0001' })] }]);
    const screens: [Board | null, string | null][] = [
      [null, null],
      [board([]), null],
      [busy, null],
      [busy, 'laurens-hope/laurens-hope-site'],
    ];

    for (const [value, repo] of screens) {
      const view = render(<OpsView board={value} now={now} layout={layout} repo={repo} testMode onLeaveTestMode={leave} />);
      const marker = screen.getByRole('status', { name: 'Test data' });
      expect(marker.textContent).toContain('Test data');
      expect(marker.closest('.ops-test')?.getAttribute('data-layout')).toBe(layout);
      fireEvent.click(within(marker).getByRole('button', { name: 'Turn off test mode' }));
      view.unmount();
    }
    expect(leave).toHaveBeenCalledTimes(screens.length);
  });

  test(`${layout}: outside test mode there is no test-data marker`, () => {
    show(board([]), { layout });

    expect(screen.queryByRole('status', { name: 'Test data' })).toBeNull();
    expect(document.querySelector('.ops-test')).toBeNull();
  });
}

test('with only ended sessions, it says none are running and still lists the quiet repos', () => {
  show(board([{ repo: 'a/done', sessions: [session({ id: 'e', state: 'ended' })] }]));

  expect(screen.getByText('No Claude sessions are running')).toBeTruthy();
  expect(screen.getByText('1 quiet repo').parentElement?.textContent).toContain('a/done · no live sessions');
});

for (const layout of ['normal', 'strip'] as const) {
  test(`${layout}: repos are ordered by need: Needs you, then Turn failed, then Your turn, then Working`, () => {
    show(
      board(
        [
          { repo: 'a/working', sessions: [session({ id: 'w' })] },
          { repo: 'b/turn', sessions: [session({ id: 't', state: 'yourTurn' })] },
          { repo: 'c/failed', sessions: [session({ id: 'f', state: 'yourTurn' })] },
          { repo: 'd/needs', sessions: [session({ id: 'n', state: 'needsYou' }), session({ id: 'n2' })] },
        ],
        { failures: [failure('f', 'c/failed')] },
      ),
      { layout },
    );

    expect(repoNames()).toEqual(['d/needs', 'c/failed', 'b/turn', 'a/working']);
  });

  test(`${layout}: a repo with nothing live gets no column${layout === 'normal' ? ' and collapses to one quiet line' : ''}`, () => {
    show(
      board([
        { repo: 'a/live', sessions: [session({ id: 'l' })] },
        { repo: 'b/done', sessions: [session({ id: 'e', state: 'ended' })] },
      ]),
      { layout },
    );

    expect(repoNames()).toEqual(['a/live']);
    if (layout === 'normal') expect(screen.getByText('1 quiet repo').parentElement?.textContent).toContain('b/done · no live sessions');
  });
}

test('the headline counts every Waiting session in every repo, and failed turns apart', () => {
  show(
    board(
      [
        { repo: 'a/one', sessions: [session({ id: 'n', state: 'needsYou' }), session({ id: 't', state: 'yourTurn' })] },
        { repo: 'b/two', sessions: [session({ id: 'f', state: 'yourTurn' })] },
        { repo: 'c/three', sessions: [session({ id: 'w' })] },
      ],
      { failures: [failure('f', 'b/two')] },
    ),
  );

  expect(screen.getByText('waiting on you').previousElementSibling?.textContent).toBe('3');
  // The failed turn is one of the three, so it is counted once.
  expect(screen.getByText('1 of them a failed turn')).toBeTruthy();
});

test('two failed turns read as two of the waiting', () => {
  show(
    board(
      [
        { repo: 'a/one', sessions: [session({ id: 'f1', state: 'yourTurn' })] },
        { repo: 'b/two', sessions: [session({ id: 'f2', state: 'yourTurn' })] },
      ],
      { failures: [failure('f1', 'a/one'), failure('f2', 'b/two')] },
    ),
  );

  expect(screen.getByText('2 of them failed turns')).toBeTruthy();
});

test('a repo says what it needs and since when: the longest Needs you', () => {
  show(board([{ repo: 'a/b', sessions: [session({ id: 'n1', state: 'needsYou', stateSince: minutesAgo(3) }), session({ id: 'n2', state: 'needsYou', stateSince: minutesAgo(14) })] }]));

  const card = screen.getByRole('region', { name: 'a/b' });
  expect(card.querySelector('.ops-need')?.textContent).toBe('Needs you · 14 min');
  expect(card.getAttribute('data-need')).toBe('needsYou');
});

test('a failed turn reads Turn failed with its error, until the session moves on', () => {
  show(board([{ repo: 'a/b', sessions: [session({ id: 'f', state: 'yourTurn' })] }], { failures: [failure('f', 'a/b', 2)] }));

  const card = screen.getByRole('region', { name: 'a/b' });
  expect(card.querySelector('.ops-need')?.textContent).toBe('Turn failed · 2 min ago');
  const item = card.querySelector<HTMLElement>('.ops-session')!;
  expect(item.getAttribute('data-state')).toBe('failed');
  expect(item.textContent).toContain('Rate limit reached. The turn stopped.');
});

test('a Needs you session names the tool on its line and shows the command once, in a box', () => {
  const command = 'git push origin ops-sessions --force-with-lease';
  show(board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'needsYou', request: { tool: 'Bash', detail: command }, lastMessage: 'old' })] }]));

  const item = sessionItem();
  expect(item.textContent).toContain('Needs you');
  expect(item.querySelector('.ops-session-detail')?.textContent).toBe('Wants to run Bash:');
  expect(item.querySelector('.ops-request')?.textContent).toBe(command);
  expect(item.textContent!.split(command)).toHaveLength(2);
  // The request is what matters now, not what Claude said before it.
  expect(item.textContent).not.toContain('old');
});

test('a session is called by its own title, never its step or last prompt (#53); Your turn quotes what Claude said', () => {
  show(
    board([
      {
        repo: 'a/b',
        sessions: [
          session({ id: 'one', state: 'yourTurn', title: 'Wren Coordinator', lastPrompt: 'yes, start a new session for it', lastMessage: 'Done: built #13.' }),
          session({ id: 'two', title: null, lastPrompt: 'Ignored', tasks: [{ content: 'Build it', status: 'in_progress' }, { content: 'Test', status: 'pending' }], subagents: 2 }),
        ],
      },
    ]),
  );

  const [turn, working] = sessionItems();
  expect(turn.querySelector('.ops-session-title')?.textContent).toBe('Wren Coordinator');
  expect(turn.querySelector('.ops-session-detail')?.textContent).toBe('“Done: built #13.”');
  expect(working.querySelector('.ops-session-title')?.textContent).toBe('Untitled session');
  expect(working.textContent).toContain('0 of 2 steps');
  expect(working.textContent).toContain('2 subagents');
});

test('the age is relative, with the exact Central time it started available', () => {
  const since = minutesAgo(6);
  show(board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'yourTurn', stateSince: since })] }]));

  const age = sessionItem().querySelector('.ops-age')!;
  expect(age.textContent).toBe('6 min');
  expect(age.tagName).toBe('TIME');
  expect(age.getAttribute('title')).toBe(`Since ${formatClock(new Date(since))}`);
});

test('a session restored after a restart reads "Last known, N min ago", and its repo says last known', () => {
  show(board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'yourTurn', lastKnown: true, lastEventAt: minutesAgo(12), stateSince: minutesAgo(27) })] }]));

  expect(sessionItem().textContent).toContain('Last known, 12 min ago');
  expect(screen.getByRole('region', { name: 'a/b' }).querySelector('.ops-need')?.textContent).toBe('Your turn · 27 min, last known');
});

test('each piece of work links its GitHub issue, from the branch name, and shows no Airtable link it does not have', () => {
  show(board([{ repo: 'laurenshope/inventory', sessions: [session({ id: 's', branch: 'issue-142-reconcile', issue: 142 })] }]));

  const card = screen.getByRole('region', { name: 'laurenshope/inventory' });
  const link = within(card).getByRole('link', { name: /GitHub issue/ });
  expect(link.getAttribute('href')).toBe('https://github.com/laurenshope/inventory/issues/142');
  expect(link.textContent).toContain('#142');
  expect(within(card).queryByRole('link', { name: /Airtable/ })).toBeNull();
});

test('sources not built yet say "Not connected yet" in their sections and pills, never sample data', () => {
  show(board([{ repo: 'a/b', sessions: [session({ id: 's' })] }]));

  const card = screen.getByRole('region', { name: 'a/b' });
  expect(within(card).getByRole('region', { name: 'GitHub Actions' }).textContent).toContain('Not connected yet');
  expect(within(card).getByRole('region', { name: 'Pipeline' }).textContent).toContain('Not connected yet');
  const pills = within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem').map((pill) => pill.textContent);
  expect(pills).toEqual(['Sessions · live', 'Local git · not connected yet', 'GitHub · not connected yet', 'AWS · not connected yet']);
});

test('a connected source says how fresh it is, and shows stale when the server says it is', () => {
  const feeds: OpsFeeds = {
    localGit: { status: 'notConnected' },
    github: { status: 'stale', since: minutesAgo(8), readAt: minutesAgo(9), problem: null, data: {} },
    aws: { status: 'fresh', since: minutesAgo(30), readAt: minutesAgo(1), problem: null, data: {} },
  };
  show(board([{ repo: 'a/b', sessions: [session({ id: 's' })] }]), { feeds });

  const pills = within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem');
  expect(pills[2].textContent).toBe('GitHub · read 9 min ago');
  expect(pills[2].getAttribute('data-tone')).toBe('stale');
  expect(pills[3].textContent).toBe('AWS · live');
  expect(pills[3].getAttribute('data-tone')).toBe('live');
  const actions = within(screen.getByRole('region', { name: 'a/b' })).getByRole('region', { name: 'GitHub Actions' });
  expect(actions.querySelector('[data-fresh="stale"]')?.textContent).toBe('read 9 min ago');
});

test('GitHub Actions show failed, running and queued runs: step, time since start, usual time, and the failure', () => {
  const feeds: OpsFeeds = {
    localGit: { status: 'notConnected' },
    aws: { status: 'notConnected' },
    github: {
      status: 'fresh',
      since: minutesAgo(30),
      problem: null,
      readAt: minutesAgo(1),
      data: {
        'a/b': {
          runs: [
            { workflow: 'ci.yml', branch: 'issue-142-x', status: 'failed', step: { name: 'Integration tests', number: 5, total: 7 }, startedAt: minutesAgo(9), usualSeconds: 240, ranSeconds: 252, failure: 'expected 1 match, actual 0' },
            { workflow: 'e2e.yml', branch: 'issue-58-y', status: 'running', step: { name: 'Playwright tests', number: 3, total: 4 }, startedAt: minutesAgo(18), usualSeconds: 360, ranSeconds: null, failure: null },
            { workflow: 'ci.yml', branch: 'issue-427-z', status: 'queued', step: null, startedAt: minutesAgo(1), usualSeconds: null, ranSeconds: null, failure: null },
          ],
          passed: { count: 2, branches: ['main'] },
        },
      },
    },
  };
  show(board([{ repo: 'a/b', sessions: [session({ id: 's' })] }]), { feeds });

  const runs = within(screen.getByRole('region', { name: 'GitHub Actions' })).getAllByRole('listitem').map((run) => run.textContent);
  expect(runs[0]).toContain('Failed at Integration tests, step 5 of 7');
  expect(runs[0]).toContain('ci.yml · issue-142-x · 9 min ago · ran 4 min 12 sec');
  expect(runs[0]).toContain('expected 1 match, actual 0');
  expect(runs[1]).toContain('Playwright tests, step 3 of 4');
  expect(runs[1]).toContain('started 18 min ago · usually 6 min');
  expect(runs[1]).toContain('3× slower than usual');
  expect(runs[2]).toContain('Queued, waiting for a runner');
  expect(runs[3]).toContain('2 runs passed');
});

test('a pipeline shows five stages, each with its state and time, and an approval waiting on Mike in amber', () => {
  const feeds: OpsFeeds = {
    localGit: { status: 'notConnected' },
    github: { status: 'notConnected' },
    aws: {
      status: 'fresh',
      since: minutesAgo(30),
      problem: null,
      readAt: minutesAgo(1),
      data: {
        'a/b': {
          pipelines: [
            {
              name: 'inventory-deploy-production',
              title: 'Bin transfer cleanup',
              commit: 'a41c9e2',
              startedAt: minutesAgo(52),
              stages: [
                { name: 'Source', state: 'done', seconds: null },
                { name: 'Build', state: 'done', seconds: 180 },
                { name: 'Staging', state: 'done', seconds: 240 },
                { name: 'Approval', state: 'waiting', seconds: 38 * 60 },
                { name: 'Production', state: 'notReached', seconds: null },
              ],
            },
          ],
        },
      },
    },
  };
  show(board([{ repo: 'a/b', sessions: [session({ id: 's' })] }]), { feeds });

  const pipeline = screen.getByRole('region', { name: 'Pipeline' });
  const stages = [...pipeline.querySelectorAll('.ops-stage')].map((stage) => stage.textContent);
  expect(stages).toEqual(['SourceDone', 'Build3 min', 'Staging4 min', 'ApprovalWaiting on you, 38 min', 'ProductionNot reached']);
  expect(pipeline.querySelector('[data-state="waiting"]')).toBeTruthy();
  expect(pipeline.textContent).toContain('Bin transfer cleanup · a41c9e2 · started 52 min ago');
});

/** jsdom has no layout: gives the strip's column area a width. */
function stripWidth(width: number) {
  class FixedWidth {
    constructor(private readonly report: ResizeObserverCallback) {}
    observe() {
      this.report([{ contentRect: { width } } as ResizeObserverEntry], this as unknown as ResizeObserver);
    }
    disconnect() {}
  }
  vi.stubGlobal('ResizeObserver', FixedWidth);
}

test('on the strip, every repo gets a column headed by its name and session count, its columns sharing the width', () => {
  stripWidth(2200);
  try {
    show(
      board([
        { repo: 'a/1', sessions: [session({ id: 'a1' }), session({ id: 'a2' })] },
        { repo: 'b/2', sessions: [session({ id: 'b1' })] },
        { repo: 'c/3', sessions: [session({ id: 'c1' })] },
        { repo: 'd/4', sessions: [session({ id: 'd1' })] },
      ]),
      { layout: 'strip' },
    );

    const columns = screen.getAllByRole('region').filter((region) => region.classList.contains('edge-column'));
    expect(columns.map((column) => column.querySelector('.edge-head')?.textContent)).toEqual(['12 sessions', '21 session', '31 session', '41 session']);
    expect(columns.map((column) => column.style.width)).toEqual(Array(4).fill(`${Math.floor((2200 - 3 * 14) / 4)}px`));
    expect(screen.queryByRole('button', { name: /more/ })).toBeNull();
  } finally {
    vi.unstubAllGlobals();
  }
});

test('on the strip, columns stop narrowing at 420px and the rest sit behind "+N more"', () => {
  stripWidth(1400);
  try {
    show(board(['a/1', 'b/2', 'c/3', 'd/4', 'e/5'].map((repo) => ({ repo, sessions: [session({ id: repo })] }))), { layout: 'strip' });

    const columns = screen.getAllByRole('region').filter((region) => region.classList.contains('edge-column'));
    expect(columns).toHaveLength(5);
    expect(Number.parseInt(columns[0].style.width, 10)).toBeGreaterThanOrEqual(420);
    expect(screen.getByRole('button', { name: 'Show 2 more repos' })).toBeTruthy();
  } finally {
    vi.unstubAllGlobals();
  }
});

test('on the strip, a session box shows its title, branch, what it is doing now and how far along it is, then the last prompt', () => {
  show(
    board([
      {
        repo: 'a/1',
        sessions: [
          session({ id: 'd', title: 'Report fixes', lastPrompt: 'Fix the report', branch: 'issue-7-report', doing: { tool: 'Bash', target: 'dotnet test', since: minutesAgo(3) }, doingKnown: true }),
          session({
            id: 't',
            title: 'Ops titles',
            branch: 'issue-9',
            doingKnown: true,
            subagents: 1,
            tasks: [
              { content: 'Read the code', status: 'completed' },
              { content: 'Write the test', status: 'in_progress' },
              { content: 'Make it pass', status: 'pending' },
            ],
          }),
          session({ id: 'n', branch: 'old', lastPrompt: 'Old hook' }),
        ],
      },
    ]),
    { layout: 'strip' },
  );

  const box = (id: string) => document.getElementById(`session-${id}`)!;
  // The lines that open the glance (#76) sit in one wrapper: read through it.
  const lines = (id: string) => [...box(id).children].flatMap((child) => (child.classList.contains('edge-session-open') ? [...child.children] : [child])).map((child) => child.className);
  expect(lines('d')).toEqual(['edge-task', 'edge-branch', 'edge-doing', 'edge-you']);
  expect(box('d').querySelector('.edge-task')?.textContent).toBe('Report fixes');
  expect(box('d').querySelector('.edge-branch')?.textContent).toBe('issue-7-report');
  expect(box('d').querySelector('.edge-doing')?.textContent).toBe('Running dotnet test3 min');
  expect(box('d').querySelector('.edge-you')?.textContent).toBe('You:“Fix the report”');
  expect(box('t').querySelector('.edge-task')?.textContent).toBe('Ops titles');
  expect(box('t').querySelector('.edge-doing')?.textContent).toBe('Thinkingstep 2 of 3 · 1 subagent');
  // Nothing typed yet: no last line.
  expect(box('t').querySelector('.edge-you')).toBeNull();
  // A session whose hook doesn't send PreToolUse can't tell, so it doesn't guess.
  expect(box('n').querySelector('.edge-doing')?.textContent).toBe('Working1 min');
  expect(box('n').querySelector('.edge-task')?.textContent).toBe('Untitled session');
});

test('on the strip, a last prompt that was another session’s message reads as one, in italic, with no “You:” (#53)', () => {
  show(
    board([
      {
        repo: 'a/1',
        sessions: [session({ id: 'p', title: 'Design-system handoff notes', state: 'yourTurn', lastPrompt: '<cross-session-message from="local_15c3a741-c3e2" from-name="⏸ HOLD - T0">\nDONE' })],
      },
    ]),
    { layout: 'strip' },
  );

  const box = document.getElementById('session-p')!;
  const last = box.querySelector('.edge-you')!;
  expect(last.textContent).toBe('Message from another session');
  expect(last.getAttribute('data-kind')).toBe('peer');
  expect(box.textContent).not.toContain('cross-session');
  expect(box.textContent).not.toContain('You:');
});

test('on the strip, a nested session sits under its parent with the purple bar, as on the big board', () => {
  show(
    board([
      {
        repo: 'a/1',
        sessions: [
          session({ id: 'k', title: 'T0 Foundations tokens spec', state: 'needsYou', request: { tool: 'Bash', detail: 'dotnet test' }, parent: { id: 'p', title: 'Shared Coordinator' } }),
          session({ id: 'o', title: 'Other work', state: 'working' }),
          session({ id: 'p', title: 'Shared Coordinator', state: 'yourTurn' }),
          // Its parent isn't on the strip: no bar pointing at nothing.
          session({ id: 'l', title: 'Lone child', state: 'yourTurn', parent: { id: 'gone', title: 'Ended coordinator' } }),
        ],
      },
    ]),
    { layout: 'strip' },
  );

  const boxes = [...document.querySelectorAll('.edge-sessions > .edge-session')];
  const ids = boxes.map((box) => box.id);
  expect(ids.indexOf('session-k')).toBe(ids.indexOf('session-p') + 1);
  expect(document.getElementById('session-k')!.getAttribute('data-nested')).toBe('true');
  expect(document.getElementById('session-p')!.getAttribute('data-nested')).toBeNull();
  expect(document.getElementById('session-l')!.getAttribute('data-nested')).toBeNull();
  expect(document.getElementById('session-k')!.textContent).not.toContain('from Shared Coordinator');
});

test('walk item 7: on the strip, a side session whose only turn was a message reads as one, with no prompt of Mike’s', () => {
  show(
    board([
      {
        repo: 'a/1',
        sessions: [
          session({ id: 'c', title: 'Wren Coordinator', lastPrompt: 'yes, start a new session for it' }),
          session({ id: 's', title: 'Ops session titles', lastPrompt: null, parent: { id: 'c', title: 'Wren Coordinator' } }),
          session({ id: 'n', title: 'Fresh session', lastPrompt: null }),
        ],
      },
    ]),
    { layout: 'strip' },
  );

  expect(document.getElementById('session-s')!.querySelector('.edge-you')?.textContent).toBe('Message from another session');
  // No turn at all, and nobody started it: no last line.
  expect(document.getElementById('session-n')!.querySelector('.edge-you')).toBeNull();
});

test('on the strip, a repo with only a failed run gets a column, and its line opens the run on GitHub; nothing offers to approve', () => {
  show(board([]), {
    layout: 'strip',
    feeds: {
      localGit: { status: 'notConnected' },
      github: {
        status: 'fresh',
        since: minutesAgo(5),
        readAt: minutesAgo(0),
        problem: null,
        data: {
          'a/ci': {
            runs: [
              {
                workflow: 'ci.yml',
                branch: 'main',
                status: 'failed',
                job: 'test',
                step: null,
                startedAt: minutesAgo(10),
                usualSeconds: null,
                ranSeconds: 240,
                failure: null,
                url: 'https://github.com/a/ci/actions/runs/7',
                usualRuns: 0,
              },
            ],
            passed: null,
          },
        },
      },
      aws: {
        status: 'fresh',
        since: minutesAgo(5),
        readAt: minutesAgo(0),
        problem: null,
        data: {
          'a/ci': {
            pipelines: [
              {
                name: 'ci-production',
                status: 'waiting',
                title: null,
                commit: null,
                startedAt: minutesAgo(40),
                stages: [{ name: 'Approval', state: 'waiting', seconds: 38 * 60 }],
                url: 'https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/ci-production/view?region=us-west-2',
              },
            ],
          },
        },
      },
    },
  });

  const column = screen.getByRole('region', { name: 'a/ci' });
  expect(within(column).getByText('No Claude sessions')).toBeTruthy();
  const lines = within(screen.getByRole('list', { name: 'a/ci runs and walks' })).getAllByRole('listitem');
  expect(lines.map((line) => line.getAttribute('data-state'))).toEqual(['failed', 'waiting']);
  expect(lines[0].textContent).toContain('ci.yml · testActionFailedafter 4 min');
  expect(within(lines[0]).getByRole('link', { name: 'Open ci.yml · test' }).getAttribute('href')).toBe('https://github.com/a/ci/actions/runs/7');
  expect(lines[1].textContent).toContain('ci-productionPipelineApproval38 min');
  expect(within(lines[1]).getByRole('link', { name: 'Open ci-production' }).getAttribute('target')).toBe('_blank');
  expect(screen.queryByRole('button', { name: /Approve/ })).toBeNull();
});

test('a failure pop-up link brings its session into view on the strip, without leaving the dashboard', async () => {
  const start = window.location.href;
  window.history.replaceState(null, '', '/ops#session-f');
  try {
    show(board([{ repo: 'd/failed', sessions: [session({ id: 'f', state: 'yourTurn' })] }], { failures: [failure('f', 'd/failed')] }), { layout: 'strip' });

    const row = await waitFor(() => {
      const found = document.getElementById('session-f');
      expect(found).toBeTruthy();
      return found!;
    });
    expect(window.location.search).toBe('');
    expect(row.getAttribute('data-state')).toBe('failed');
    expect(row.querySelector('.edge-doing')?.textContent).toContain('Turn failed');
    await waitFor(() => expect(document.activeElement).toBe(row));
  } finally {
    window.history.replaceState(null, '', start);
  }
});

test('a repo drill-down shows its sessions by branch with their task lists, and leaves unbuilt sources unconnected', () => {
  show(
    board([
      {
        repo: 'laurenshope/inventory',
        sessions: [
          session({ id: 'n', branch: 'issue-142-x', issue: 142, state: 'needsYou', request: { tool: 'Bash', detail: 'dotnet test' } }),
          session({ id: 'w', branch: 'issue-142-x', issue: 142, lastPrompt: 'Reconcile settlements', tasks: [{ content: 'Read', status: 'completed' }, { content: 'Parse', status: 'in_progress' }, { content: 'Ship', status: 'pending' }] }),
          session({ id: 'o', branch: 'other', state: 'yourTurn' }),
        ],
      },
    ]),
    { repo: 'laurenshope/inventory' },
  );

  expect(screen.getByRole('heading', { level: 1 }).textContent).toBe('laurenshope/inventory');
  expect(screen.getByText('3 sessions · 1 needs you · 1 your turn')).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Ops' }).getAttribute('href')).toBe('/ops');
  const tasks = within(screen.getByRole('list', { name: 'Task list' })).getAllByRole('listitem');
  expect(tasks.map((task) => task.getAttribute('data-status'))).toEqual(['completed', 'in_progress', 'pending']);
  expect(screen.getByText('Last prompt: “Reconcile settlements”')).toBeTruthy();
  // Both sit under the row of the session they belong to, not at the end of the branch.
  const own = document.getElementById('session-w')!;
  expect(own.querySelector('.ops-session-extra')?.contains(screen.getByRole('list', { name: 'Task list' }))).toBe(true);
  expect(own.textContent).toContain('Last prompt: “Reconcile settlements”');
  expect(document.getElementById('session-n')!.querySelector('.ops-session-extra')).toBeNull();
  for (const name of ['GitHub Actions', 'Pipeline', 'What’s deployed', 'On this PC']) {
    expect(screen.getByRole('region', { name }).textContent).toContain('Not connected yet');
  }
});

test('walk items 8 and 10: the drill-down peer line sits in its own row, and an ended session spins no step', () => {
  show(
    board([
      {
        repo: 'a/b',
        sessions: [
          session({ id: 'p', title: 'Shared Coordinator', state: 'yourTurn', lastPrompt: 'Start T0', lastTurnPeer: true }),
          session({ id: 'c', title: 'T0 Foundations tokens spec', parent: { id: 'p', title: 'Shared Coordinator' }, lastPrompt: '/implement 39' }),
          session({ id: 'e', title: null, state: 'ended', tasks: [{ content: 'Read', status: 'completed' }, { content: 'Check what the commit takes in', status: 'in_progress' }, { content: 'Commit', status: 'pending' }] }),
        ],
      },
    ]),
    { repo: 'a/b' },
  );

  const peer = document.getElementById('session-p')!.querySelector('.ops-session-extra .ops-last-prompt')!;
  expect(peer.textContent).toBe('Last prompt: Message from another session');
  expect(peer.querySelector('em')?.textContent).toBe('Message from another session');
  expect(document.getElementById('session-c')!.textContent).not.toContain('Message from another session');

  const ended = document.getElementById('session-e')!;
  const unfinished = ended.querySelector('.ops-task[data-status="in_progress"]')!;
  expect(unfinished.querySelector('.ops-hollow')).toBeTruthy();
  expect(unfinished.querySelector('svg')).toBeNull();
  expect(unfinished.getAttribute('data-ended')).toBe('true');
  expect(ended.querySelector('.ops-task[data-status="completed"] svg')).toBeTruthy();
});

test('walk item 9: what Claude last said shows markdown as plain text, on the board and the Edge', () => {
  const said = 'Started [T0 Foundations tokens spec](#local_15c3a741-c3e2) on **main**, see `docs/spec.md` and *the note*.';
  show(board([{ repo: 'a/b', sessions: [session({ id: 's', title: 'Shared Coordinator', state: 'yourTurn', lastMessage: said })] }]));

  expect(sessionItem().querySelector('.ops-session-detail')?.textContent).toBe('“Started T0 Foundations tokens spec on main, see docs/spec.md and the note.”');
});

test('on the strip, the drill-down lists the other repos and leads back to all repos', () => {
  show(
    board([
      { repo: 'a/here', sessions: [session({ id: 'h', state: 'needsYou' })] },
      { repo: 'b/there', sessions: [session({ id: 't', state: 'yourTurn' })] },
      { repo: 'c/quiet', sessions: [session({ id: 'q', state: 'ended' })] },
    ]),
    { layout: 'strip', repo: 'a/here' },
  );

  const repos = screen.getByRole('navigation', { name: 'Repos' });
  expect(within(repos).getAllByRole('link').map((link) => link.getAttribute('href'))).toEqual(['/ops', '/ops?repo=b%2Fthere', '/ops?repo=c%2Fquiet']);
  expect(within(repos).getByText('No live sessions')).toBeTruthy();
});

test('a drill-down into a repo with nothing on the board says so', () => {
  show(board([]), { repo: 'a/gone' });

  expect(screen.getByText(/No sessions on the board for this repo now/)).toBeTruthy();
});

test('a broken source says so, and never reads as nothing happening', () => {
  show(board([], { source: { status: 'broken', since: minutesAgo(3) } }));

  expect(screen.getByRole('alert').textContent).toContain(`Session source broken since ${formatClock(new Date(minutesAgo(3)))}`);
  expect(within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem')[0].textContent).toBe('Sessions · broken');
});

test('a degraded source says so', () => {
  show(board([], { source: { status: 'degraded', since: minutesAgo(3) } }));

  expect(screen.getByRole('status').textContent).toContain('Session source degraded');
});

// ---------- How Ops points to Settings ----------

const brokenPointer = () => opsPointer(busySettings(now), now);
const pointerBoard = () =>
  board([
    { repo: 'laurens-hope-inventory', sessions: [session({ id: 'inv', state: 'working' })] },
    { repo: 'midavis1111/MorningWord', sessions: [session({ id: 'mw', state: 'working' })] },
    { repo: 'a/unwatched', sessions: [session({ id: 'un', state: 'working' })] },
  ]);
const card = (name: string) => screen.getByRole('region', { name });
const pillTexts = () => within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem').map((item) => item.textContent);

test('with no pointer, the source pills and cards are as they were', () => {
  localStorage.removeItem(POINTER_HIDDEN_KEY);
  show(pointerBoard());

  expect(pillTexts()).toContain('GitHub · not connected yet');
  expect(document.querySelector('.ops-pointer')).toBeNull();
  expect(document.querySelector('.ops-cant-read')).toBeNull();
});

test('a broken account replaces its provider pill with a red pill linking to the account', () => {
  show(pointerBoard(), { pointer: brokenPointer() });

  expect(pillTexts()).toEqual(['Sessions · live', 'Local git · not connected yet', 'GitHub · work expired', 'AWS · personal signed out']);
  expect(screen.getByRole('link', { name: 'GitHub · work expired' }).getAttribute('href')).toBe('/settings?account=gh-work');
  expect(screen.getByRole('link', { name: 'AWS · personal signed out' }).getAttribute('href')).toBe('/settings?account=aws-personal');
});

test('the Edge has no pills: each broken account is one line above the columns, linking to it in Settings', () => {
  localStorage.removeItem(POINTER_HIDDEN_KEY);
  show(pointerBoard(), { layout: 'strip', pointer: brokenPointer() });

  const notices = [...document.querySelectorAll<HTMLElement>('.edge-notice')];
  expect(notices.map((notice) => notice.textContent)).toEqual([
    'GitHub · work expired. Wren can’t read its repos. Check the account in Settings',
    'AWS · personal signed out. Wren can’t read its repos. Check the account in Settings',
  ]);
  expect(within(notices[0]).getByRole('link').getAttribute('href')).toBe('/settings?account=gh-work');
  expect(screen.queryByRole('list', { name: 'Sources' })).toBeNull();
  expect(document.querySelector('.ops-pointer')).toBeNull();
});

test('the dashboard says what is missing under the summary bar, with Open Settings', () => {
  localStorage.removeItem(POINTER_HIDDEN_KEY);
  show(pointerBoard(), { pointer: brokenPointer() });

  const line = document.querySelector('.ops-pointer')!;
  expect(line.textContent).toContain('5 repos have no GitHub work since Nov 29: GitHub · work expired 2 days ago.');
  expect(within(line as HTMLElement).getByRole('link', { name: 'Open Settings' }).getAttribute('href')).toBe('/settings?account=gh-work');
});

test('Hide for today hides the line, remembers it for the rest of the day in Central, and brings it back tomorrow', () => {
  localStorage.removeItem(POINTER_HIDDEN_KEY);
  const view = show(pointerBoard(), { pointer: brokenPointer() });

  fireEvent.click(screen.getByRole('button', { name: 'Hide for today' }));
  expect(document.querySelector('.ops-pointer')).toBeNull();
  expect(localStorage.getItem(POINTER_HIDDEN_KEY)).toBe('2026-12-01');

  // Later the same Central day (9 PM CT is Dec 2, 3:00 UTC): still hidden. The next Central day: back.
  view.unmount();
  render(<OpsView board={pointerBoard()} now={new Date(Date.UTC(2026, 11, 2, 3, 0, 0))} layout="normal" repo={null} pointer={brokenPointer()} />);
  expect(document.querySelector('.ops-pointer')).toBeNull();
  cleanup();
  render(<OpsView board={pointerBoard()} now={new Date(Date.UTC(2026, 11, 2, 7, 0, 0))} layout="normal" repo={null} pointer={brokenPointer()} />);
  expect(document.querySelector('.ops-pointer')).toBeTruthy();
  localStorage.removeItem(POINTER_HIDDEN_KEY);
});

test('a watched repo on a broken account says it can not be read, in both sections; others are untouched', () => {
  localStorage.removeItem(POINTER_HIDDEN_KEY);
  show(pointerBoard(), { pointer: brokenPointer() });

  const inventory = card('laurens-hope-inventory');
  const actions = within(inventory).getByRole('region', { name: 'GitHub Actions' });
  expect(actions.textContent).toContain('Can’t read · token expired');
  expect(actions.textContent).toContain('Replace the GitHub · work token in Settings.');
  // Inventory's AWS account is fine: its pipeline section is as before.
  expect(within(inventory).getByRole('region', { name: 'Pipeline' }).textContent).toContain('Not connected yet');

  const morning = within(card('midavis1111/MorningWord'));
  expect(morning.getByRole('region', { name: 'Pipeline' }).textContent).toContain('Can’t read · signed out');
  expect(morning.getByRole('region', { name: 'Pipeline' }).textContent).toContain('Run aws sso login --profile personal, or open Settings.');
  expect(morning.getByRole('region', { name: 'GitHub Actions' }).textContent).toContain('Not connected yet');

  expect(within(card('a/unwatched')).queryByText(/Can’t read/)).toBeNull();
});

test('the repo drill-down shows the same, in both layouts', () => {
  for (const layout of ['normal', 'strip'] as const) {
    show(pointerBoard(), { layout, repo: 'laurens-hope-inventory', pointer: brokenPointer() });
    expect(within(screen.getByRole('region', { name: 'GitHub Actions' })).getByText('Can’t read · token expired')).toBeTruthy();
    expect(screen.getByText('Replace the GitHub · work token in Settings.', { exact: false })).toBeTruthy();
    cleanup();
  }
});

test('a nested session sits right after its parent, from its title, and one whose parent is off the board stays in its place', () => {
  show(
    board([
      {
        repo: 'midavis1111/Wren',
        sessions: [
          // #60: within a state, the one that entered it last comes first.
          session({ id: 'a-coordinator', lastPrompt: 'Run the board', state: 'yourTurn', stateSince: minutesAgo(4) }),
          session({ id: 'b-mine', lastPrompt: 'My own work', state: 'yourTurn', stateSince: minutesAgo(5) }),
          session({ id: 'c-review', lastPrompt: 'Review #50', parent: { id: 'a-coordinator', title: 'Wren Coordinator' } }),
          session({ id: 'd-orphan', lastPrompt: 'Side work', parent: { id: 'gone', title: 'Old coordinator' } }),
          session({ id: 'e-side', lastPrompt: 'Side session', parent: { id: 'a-coordinator', title: 'Wren Coordinator' } }),
        ],
      },
    ]),
  );

  const items = sessionItems();
  expect(items.map((item) => item.id)).toEqual(['session-a-coordinator', 'session-c-review', 'session-e-side', 'session-b-mine', 'session-d-orphan']);
  const review = items[1];
  expect(review.classList.contains('ops-session-nested')).toBe(true);
  expect(review.querySelector('.ops-session-from')?.textContent).toBe('from Wren Coordinator');
  expect(items[0].classList.contains('ops-session-nested')).toBe(false);
  expect(items[0].querySelector('.ops-session-from')).toBeNull();
  const orphan = items[4];
  expect(orphan.classList.contains('ops-session-nested')).toBe(true);
  expect(orphan.querySelector('.ops-session-from')?.textContent).toBe('from Old coordinator');
});

test('a nested session keeps its repo’s need: a child that needs you still sets the column', () => {
  show(
    board([
      {
        repo: 'midavis1111/Wren',
        sessions: [
          session({ id: 'a-coordinator', lastPrompt: 'Run the board' }),
          session({ id: 'b-child', state: 'needsYou', request: { tool: 'Bash', detail: 'ls' }, parent: { id: 'a-coordinator', title: 'Coordinator' } }),
        ],
      },
    ]),
  );

  expect(screen.getByRole('region', { name: 'midavis1111/Wren' }).getAttribute('data-need')).toBe('needsYou');
  expect(sessionItems().map((item) => item.id)).toEqual(['session-a-coordinator', 'session-b-child']);
});
