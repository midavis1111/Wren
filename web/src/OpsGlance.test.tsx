import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { glanceUrl, type AskView, type GlanceFeed, type GlanceItem } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';

/*
 * The glance (#70): clicking a session on the board opens what it is doing over the whole Ops window. The headline
 * (state, task list, Now) comes from the board stream; the feed is read from Wren by session id.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const now = new Date(Date.UTC(2026, 11, 10, 18, 0, 0));
const ago = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

const working: SessionView = {
  id: 's-1',
  branch: 'issue-142-low-stock',
  issue: 142,
  state: 'working',
  stateSince: ago(40),
  lastEventAt: ago(1),
  lastKnown: false,
  lastPrompt: '/implement 142',
  lastMessage: null,
  request: null,
  tasks: [
    { content: 'Read the report and its tests', status: 'completed' },
    { content: 'Fix the sort', status: 'in_progress' },
    { content: 'Run the full test suite', status: 'pending' },
  ],
  subagents: 0,
  doing: { tool: 'Bash', target: 'dotnet test tests/Inventory.Tests', since: ago(2) },
  doingKnown: true,
  title: 'Low-stock report: fix paging order',
};

const finished: SessionView = {
  ...working,
  id: 's-2',
  branch: 'issue-150',
  state: 'yourTurn',
  stateSince: ago(3),
  tasks: null,
  doing: null,
  title: 'Report page',
};

const question: AskView = {
  id: 'q-1',
  sessionId: 's-2',
  branch: 'issue-150',
  kind: 'question',
  tool: null,
  text: 'Shall I commit it?',
  buttons: ['commit'],
  openedAt: ago(2),
  state: 'open',
  prompt: 'Build the report',
  message: 'Built it.\n\nShall I commit it?',
  options: null,
  more: null,
};

function boardWith(sessions: SessionView[], asks: AskView[] = []): Board {
  return { repos: [{ repo: 'acme/inventory', sessions, asks }], failures: [], source: { status: 'ok', since: null } };
}

const item = (kind: GlanceItem['kind'], fields: Partial<GlanceItem> = {}): GlanceItem => ({ kind, text: null, quiet: false, tool: null, label: null, at: null, done: true, ...fields });
const timing = { usualSeconds: null, quietSeconds: 600, opening: null };

const workingFeed: GlanceFeed = {
  status: 'ok',
  items: [
    item('prompt', { text: '/implement 142' }),
    item('narration', { text: 'Starting with the report itself.' }),
    item('tool', { tool: 'Read', label: 'src/Reports/LowStockQuery.cs' }),
    item('tool', { tool: 'Grep', label: 'OrderBy' }),
    item('narration', { text: 'Moving the sort ahead of paging.' }),
    item('tool', { tool: 'Bash', label: 'Run the report tests' }),
  ],
  earlierCut: false,
  ...timing,
};

/** Answers each glance URL from the table; anything else is a 404. Records every URL asked for. */
function stubFetch(feeds: Record<string, GlanceFeed | number>) {
  const urls: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => {
      urls.push(url);
      const feed = feeds[url];
      if (feed === undefined) return new Response(null, { status: 404 });
      if (typeof feed === 'number') return new Response(null, { status: feed });
      return new Response(JSON.stringify(feed), { status: 200 });
    }),
  );
  return urls;
}

function show(board: Board) {
  render(<OpsView board={board} now={now} layout="normal" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);
}

function openGlance(title: string) {
  fireEvent.click(screen.getByRole('button', { name: `Glance at ${title}` }));
  return screen.getByRole('dialog', { name: `Glance: ${title}` });
}

test('clicking a session row opens its glance, read by session id', async () => {
  const urls = stubFetch({ [glanceUrl('s-1')]: workingFeed });
  show(boardWith([working]));

  const glance = openGlance('Low-stock report: fix paging order');

  await within(glance).findByText('Starting with the report itself.');
  expect(urls).toEqual([glanceUrl('s-1')]);
  // Over the whole window: the board behind can't be reached.
  expect(document.querySelector('.ops-overlaid')!.hasAttribute('inert')).toBe(true);
});

test('the feed shows narration and labeled tool rows in order; the prompt is in the header, not the feed', async () => {
  stubFetch({ [glanceUrl('s-1')]: workingFeed });
  show(boardWith([working]));

  const glance = openGlance('Low-stock report: fix paging order');
  const feed = await within(glance).findByRole('list', { name: 'This turn' });

  // Each run of tool rows is one line; the newest is open while Working (#72).
  const rows = [...feed.children].map((row) => row.textContent);
  expect(rows).toEqual([
    'Starting with the report itself.',
    'Read 1 file, searched 1 pattern2 rows',
    'Moving the sort ahead of paging.',
    'Ran 1 command1 rowRan Run the report tests',
  ]);
});

test('the headline shows the title, repo, branch, state, task list by name and the Now line', async () => {
  stubFetch({ [glanceUrl('s-1')]: workingFeed });
  show(boardWith([working]));

  const glance = openGlance('Low-stock report: fix paging order');

  expect(within(glance).getByRole('heading', { name: 'Low-stock report: fix paging order' })).toBeTruthy();
  expect(within(glance).getByText('inventory')).toBeTruthy();
  expect(within(glance).getByText('issue-142-low-stock')).toBeTruthy();
  expect(within(glance).getByText('Working · 40 min')).toBeTruthy();

  const tasks = within(glance).getByRole('list', { name: 'Tasks' });
  expect(within(tasks).getAllByRole('listitem').map((step) => step.textContent)).toEqual([
    'Read the report and its tests',
    'Fix the sort',
    'Run the full test suite',
  ]);
  expect(within(tasks).getByText('Read the report and its tests').closest('li')!.getAttribute('data-status')).toBe('completed');
  expect(within(tasks).getByText('Fix the sort').closest('li')!.getAttribute('data-status')).toBe('in_progress');
  expect(within(glance).getByText('1 of 3 done')).toBeTruthy();

  const nowBand = within(glance).getByRole('group', { name: 'Now' });
  expect(nowBand.textContent).toContain('dotnet test tests/Inventory.Tests');
  expect(nowBand.textContent).toContain('2 min');
  // Claude's latest narration, from the feed.
  await waitFor(() => expect(nowBand.textContent).toContain('Moving the sort ahead of paging.'));
});

test('a Your turn session ends with its final reply', async () => {
  stubFetch({
    [glanceUrl('s-2')]: {
      status: 'ok',
      items: [item('prompt', { text: 'Build the report' }), item('tool', { tool: 'Edit', label: 'src/Report.cs' }), item('reply', { text: '14 tests pass. Commit it?' })],
      earlierCut: false,
      ...timing,
    },
  });
  show(boardWith([finished]));

  const glance = openGlance('Report page');
  const feed = await within(glance).findByRole('list', { name: 'This turn' });

  const rows = within(feed).getAllByRole('listitem');
  expect(rows.at(-1)!.textContent).toContain('14 tests pass. Commit it?');
  expect(rows.at(-1)!.getAttribute('data-kind')).toBe('reply');
});

test('clicking an Ask’s stack card still opens the open card, not a glance', () => {
  stubFetch({});
  show(boardWith([finished], [question]));

  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-question')!);

  expect(screen.getByRole('dialog', { name: 'Your turn in acme/inventory' })).toBeTruthy();
  expect(screen.queryByRole('dialog', { name: /^Glance/ })).toBeNull();
});

test('a turn cut short says earlier rows are not shown', async () => {
  stubFetch({ [glanceUrl('s-1')]: { ...workingFeed, items: workingFeed.items.slice(1), earlierCut: true } });
  show(boardWith([working]));

  const glance = openGlance('Low-stock report: fix paging order');

  expect(await within(glance).findByText('Earlier rows not shown')).toBeTruthy();
});

test('a quiet prompt is named in the header as a message from another session, never shown raw', async () => {
  const opening = item('prompt', { quiet: true, at: ago(4) });
  stubFetch({ [glanceUrl('s-1')]: { ...workingFeed, items: [opening, ...workingFeed.items.slice(1)], opening } });
  show(boardWith([{ ...working, parent: { id: 'c-1', title: 'Wren Coordinator' } }]));

  const glance = openGlance('Low-stock report: fix paging order');
  const where = glance.querySelector('.ops-glance-where')!;

  await waitFor(() => expect(where.textContent).toContain('Turn started 4 min ago by a message from another session (Wren Coordinator)'));
  expect(within(where as HTMLElement).getByText('a message from another session').tagName).toBe('EM');
  expect(within(glance).getByRole('list', { name: 'This turn' }).textContent).not.toContain('another session');
});

test('a transcript Wren can’t read says so, and the headline still shows', async () => {
  stubFetch({ [glanceUrl('s-1')]: { status: 'unreadable', items: [], earlierCut: false, ...timing } });
  show(boardWith([working]));

  const glance = openGlance('Low-stock report: fix paging order');

  expect(await within(glance).findByText('No feed: the transcript couldn’t be read')).toBeTruthy();
  expect(within(glance).getByRole('list', { name: 'Tasks' })).toBeTruthy();
});

test('focus starts on Close, and X and Esc close it', async () => {
  stubFetch({ [glanceUrl('s-1')]: workingFeed });
  show(boardWith([working]));

  let glance = openGlance('Low-stock report: fix paging order');
  const close = within(glance).getByRole('button', { name: 'Close the glance' });
  expect(document.activeElement).toBe(close);
  fireEvent.click(close);
  expect(screen.queryByRole('dialog')).toBeNull();

  glance = openGlance('Low-stock report: fix paging order');
  fireEvent.keyDown(glance, { key: 'Escape' });
  expect(screen.queryByRole('dialog')).toBeNull();
  await waitFor(() => expect(document.querySelector('.ops-overlaid')!.hasAttribute('inert')).toBe(false));
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' })));
});

test('an Ask that arrives while a glance is open pops up once the glance closes', async () => {
  stubFetch({ [glanceUrl('s-1')]: workingFeed });
  const view = (board: Board) => <OpsView board={board} now={now} layout="normal" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />;
  const { rerender } = render(view(boardWith([working, finished])));

  const glance = openGlance('Low-stock report: fix paging order');
  rerender(view(boardWith([working, finished], [question])));
  expect(screen.queryByRole('complementary', { name: 'New ask' })).toBeNull();

  fireEvent.click(within(glance).getByRole('button', { name: 'Close the glance' }));

  expect(await screen.findByRole('complementary', { name: 'New ask' })).toBeTruthy();
});
