import { afterEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { glanceUrl, type GlanceFeed, type GlanceItem } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';

/*
 * The glance's feed reads like the desktop app's transcript and keeps up while open (#72): runs of tool rows fold into
 * one line, the newest open while Working; a change to the session on the board rereads the feed, at most every 2
 * seconds; scrolled up, new rows wait behind a "New activity" pill; and the Now band turns amber when stuck.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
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
  tasks: null,
  subagents: 0,
  doing: { tool: 'Bash', target: 'dotnet test tests/Inventory.Tests', since: ago(2) },
  doingKnown: true,
  title: 'Low-stock report: fix paging order',
};

const other: SessionView = { ...working, id: 's-2', branch: 'issue-150', title: 'Report page', doing: null };

function boardWith(sessions: SessionView[]): Board {
  return { repos: [{ repo: 'acme/inventory', sessions, asks: [] }], failures: [], source: { status: 'ok', since: null } };
}

const item = (kind: GlanceItem['kind'], fields: Partial<GlanceItem> = {}): GlanceItem => ({
  kind,
  text: null,
  quiet: false,
  tool: null,
  label: null,
  at: null,
  done: true,
  ...fields,
});

const feedOf = (items: GlanceItem[], fields: Partial<GlanceFeed> = {}): GlanceFeed => ({
  status: 'ok',
  items,
  earlierCut: false,
  usualSeconds: null,
  quietSeconds: 600,
  opening: null,
  ...fields,
});

const turn = feedOf([
  item('prompt', { text: '/implement 142' }),
  item('narration', { text: 'Starting with the report itself.' }),
  item('tool', { tool: 'Read', label: 'src/Reports/LowStockQuery.cs' }),
  item('tool', { tool: 'Read', label: 'src/Reports/LowStockReport.cs' }),
  item('tool', { tool: 'Grep', label: 'OrderBy' }),
  item('tool', { tool: 'Bash', label: 'Run the build' }),
  item('tool', { tool: 'Edit', label: 'src/Reports/LowStockQuery.cs' }),
  item('tool', { tool: 'WebFetch', label: 'https://learn.microsoft.com/ef' }),
  item('tool', { tool: 'Agent', label: 'Review the diff' }),
  item('narration', { text: 'Moving the sort ahead of paging.' }),
  item('tool', { tool: 'Edit', label: 'src/Reports/LowStockQuery.cs' }),
  item('tool', { tool: 'Bash', label: 'Run the report tests', done: false }),
]);

/** Serves each glance URL from a queue of answers (the last one repeats). Records every URL asked for. */
function stubFetch(answers: Record<string, GlanceFeed[]>) {
  const urls: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => {
      urls.push(url);
      const queue = answers[url];
      if (!queue) return new Response(null, { status: 404 });
      const feed = queue.length > 1 ? queue.shift()! : queue[0];
      return new Response(JSON.stringify(feed), { status: 200 });
    }),
  );
  return urls;
}

const view = (board: Board, at = now) => <OpsView board={board} now={at} layout="normal" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />;

function openGlance(title: string) {
  fireEvent.click(screen.getByRole('button', { name: `Glance at ${title}` }));
  return screen.getByRole('dialog', { name: `Glance: ${title}` });
}

test('each run of tool rows between narration folds into one line with counts by kind, and opens on a click', async () => {
  stubFetch({ [glanceUrl('s-1')]: [turn] });
  render(view(boardWith([{ ...working, state: 'yourTurn', doing: null }])));

  const glance = openGlance('Low-stock report: fix paging order');
  const first = await within(glance).findByRole('button', { name: /^Read 2 files, edited 1 file, searched 1 pattern, opened 1 page, ran 1 command, started 1 subagent/ });
  expect(first.textContent).toContain('7 rows');
  expect(first.getAttribute('aria-expanded')).toBe('false');
  expect(within(glance).queryByText('src/Reports/LowStockReport.cs')).toBeNull();

  fireEvent.click(first);
  expect(first.getAttribute('aria-expanded')).toBe('true');
  const rows = within(glance).getByRole('list', { name: /^Read 2 files/ });
  expect(within(rows).getAllByRole('listitem').map((row) => row.textContent)).toEqual([
    'Read src/Reports/LowStockQuery.cs',
    'Read src/Reports/LowStockReport.cs',
    'Searched OrderBy',
    'Ran Run the build',
    'Edited src/Reports/LowStockQuery.cs',
    'Opened https://learn.microsoft.com/ef',
    'Started Review the diff',
  ]);

  fireEvent.click(first);
  expect(first.getAttribute('aria-expanded')).toBe('false');
  expect(within(glance).getByRole('button', { name: /^Edited 1 file, ran 1 command/ }).textContent).toContain('2 rows');
});

test('the newest run is open while Working and folded once the turn ends', async () => {
  stubFetch({ [glanceUrl('s-1')]: [turn] });
  const { rerender } = render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');
  const newest = await within(glance).findByRole('button', { name: /^Edited 1 file, ran 1 command/ });
  expect(newest.getAttribute('aria-expanded')).toBe('true');
  expect(within(glance).getByText('Run the report tests')).toBeTruthy();
  expect(within(glance).getByRole('button', { name: /^Read 2 files/ }).getAttribute('aria-expanded')).toBe('false');

  rerender(view(boardWith([{ ...working, state: 'yourTurn', doing: null, lastEventAt: now.toISOString() }])));
  await waitFor(() => expect(within(glance).getByRole('button', { name: /^Edited 1 file, ran 1 command/ }).getAttribute('aria-expanded')).toBe('false'));
});

test('a change to the session on the board rereads the feed, at most once every 2 seconds; other sessions don’t', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const urls = stubFetch({ [glanceUrl('s-1')]: [turn] });
  const { rerender } = render(view(boardWith([working, other])));

  const glance = openGlance('Low-stock report: fix paging order');
  await within(glance).findByText('Starting with the report itself.');
  expect(urls).toHaveLength(1);

  // Another session changing doesn't reread this one.
  rerender(view(boardWith([working, { ...other, lastEventAt: ago(0) }])));
  await act(async () => vi.advanceTimersByTimeAsync(3000));
  expect(urls).toHaveLength(1);

  // This one changing does: once, straight away, since the last read was over 2 seconds ago.
  rerender(view(boardWith([{ ...working, lastEventAt: ago(0.5) }, other])));
  await act(async () => vi.advanceTimersByTimeAsync(10));
  expect(urls).toHaveLength(2);

  // Two more changes inside 2 seconds make one more read, when the 2 seconds are up.
  rerender(view(boardWith([{ ...working, lastEventAt: ago(0.4) }, other])));
  rerender(view(boardWith([{ ...working, lastEventAt: ago(0.3) }, other])));
  await act(async () => vi.advanceTimersByTimeAsync(500));
  expect(urls).toHaveLength(2);
  await act(async () => vi.advanceTimersByTimeAsync(1600));
  expect(urls).toHaveLength(3);
  expect(urls.every((url) => url === glanceUrl('s-1'))).toBe(true);
});

/** Gives the feed box a size: it holds 300px of a 1000px feed, scrolled to `top`. */
function sizeFeed(feed: HTMLElement, top: number) {
  Object.defineProperty(feed, 'scrollHeight', { configurable: true, value: 1000 });
  Object.defineProperty(feed, 'clientHeight', { configurable: true, value: 300 });
  Object.defineProperty(feed, 'scrollTop', { configurable: true, writable: true, value: top });
  fireEvent.scroll(feed);
}

const longer = feedOf([...turn.items, item('narration', { text: 'Both checks pass now.' }), item('tool', { tool: 'Bash', label: 'Run the full suite', done: false })]);

test('at the bottom, new rows show in place and the feed stays at the bottom', async () => {
  stubFetch({ [glanceUrl('s-1')]: [turn, longer] });
  const { rerender } = render(view(boardWith([working])));
  const glance = openGlance('Low-stock report: fix paging order');
  await within(glance).findByText('Starting with the report itself.');
  const feed = within(glance).getByRole('region', { name: 'Feed' });
  sizeFeed(feed, 700);

  rerender(view(boardWith([{ ...working, lastEventAt: ago(0) }])));

  // The reread waits out the 2 seconds since the first read.
  await within(glance).findByText('Both checks pass now.', undefined, { timeout: 3000 });
  expect(feed.scrollTop).toBe(1000);
  expect(within(glance).queryByRole('button', { name: /New activity/ })).toBeNull();
});

test('scrolled up, the position holds and a New activity pill scrolls down on a click', async () => {
  stubFetch({ [glanceUrl('s-1')]: [turn, longer] });
  const { rerender } = render(view(boardWith([working])));
  const glance = openGlance('Low-stock report: fix paging order');
  await within(glance).findByText('Starting with the report itself.');
  const feed = within(glance).getByRole('region', { name: 'Feed' });
  sizeFeed(feed, 100);

  rerender(view(boardWith([{ ...working, lastEventAt: ago(0) }])));

  const pill = await within(glance).findByRole('button', { name: /New activity/ }, { timeout: 3000 });
  expect(pill.textContent).toContain('2 rows');
  expect(feed.scrollTop).toBe(100);

  fireEvent.click(pill);
  expect(feed.scrollTop).toBe(1000);
  expect(within(glance).queryByRole('button', { name: /New activity/ })).toBeNull();
});

/** A command running `runFor` minutes, whose newest row was written `quietFor` minutes ago, usually 2 minutes. */
function stuckCase(runFor: number, quietFor: number, quietSeconds = 600) {
  const session = { ...working, doing: { tool: 'Bash', target: 'dotnet test tests/Inventory.Tests', since: ago(runFor) } };
  const feed = feedOf(
    [
      item('prompt', { text: '/implement 142', at: ago(40) }),
      item('narration', { text: 'Running the report tests next.', at: ago(quietFor + 1) }),
      item('tool', { tool: 'Bash', label: 'Run the report tests', at: ago(quietFor), done: false }),
    ],
    { usualSeconds: 120, quietSeconds },
  );
  stubFetch({ [glanceUrl('s-1')]: [feed] });
  render(view(boardWith([session])));
  return openGlance('Low-stock report: fix paging order');
}

test('stuck: past its usual time with no new rows for 10 minutes turns the Now band amber, with its line', async () => {
  const glance = stuckCase(12, 11);
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.getAttribute('data-stuck')).toBe('true'));
  expect(band.textContent).toContain('usually about 2 min · no new rows for 11 min');
  expect(band.textContent).toContain('Said 12 min ago');
});

test('past its usual time alone is not stuck', async () => {
  const glance = stuckCase(5, 3);
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.textContent).toContain('running · usually about 2 min'));
  expect(band.getAttribute('data-stuck')).toBeNull();
});

test('with a usual time, no new rows for 10 minutes alone is not stuck', async () => {
  const session = { ...working, doing: { tool: 'Bash', target: 'dotnet test', since: ago(1) } };
  stubFetch({
    [glanceUrl('s-1')]: [feedOf([item('narration', { text: 'Thinking it over.', at: ago(15) }), item('tool', { tool: 'Bash', label: 'Run it', at: ago(12), done: false })], { usualSeconds: 120 })],
  });
  render(view(boardWith([session])));
  const glance = openGlance('Low-stock report: fix paging order');
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.textContent).toContain('running · usually about 2 min'));
  expect(band.getAttribute('data-stuck')).toBeNull();
});

test('the quiet setting changes the 10 minutes', async () => {
  const glance = stuckCase(12, 11, 20 * 60);
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.textContent).toContain('running · usually about 2 min'));
  expect(band.getAttribute('data-stuck')).toBeNull();
});

test('a tool finishing while scrolled up is no new activity: the pill counts only new rows', async () => {
  const before = feedOf([item('narration', { text: 'Running it.', at: ago(3) }), item('tool', { tool: 'Bash', label: 'Run it', at: ago(2), done: false })]);
  const finished = feedOf([item('narration', { text: 'Running it.', at: ago(3) }), item('tool', { tool: 'Bash', label: 'Run it', at: ago(2), done: true })]);
  const grown = feedOf([...finished.items, item('narration', { text: 'It passed.', at: ago(0.5) })]);
  stubFetch({ [glanceUrl('s-1')]: [before, finished, grown] });
  const { rerender } = render(view(boardWith([working])));
  const glance = openGlance('Low-stock report: fix paging order');
  await within(glance).findByText('Running it.');
  sizeFeed(within(glance).getByRole('region', { name: 'Feed' }), 100);

  rerender(view(boardWith([{ ...working, lastEventAt: ago(0.9) }])));
  await waitFor(() => expect(within(glance).queryByText('Run it')).toBeTruthy(), { timeout: 3000 });
  await new Promise((resolve) => setTimeout(resolve, 2100));
  expect(within(glance).queryByRole('button', { name: /New activity/ })).toBeNull();

  rerender(view(boardWith([{ ...working, lastEventAt: ago(0.8) }])));
  const pill = await within(glance).findByRole('button', { name: /New activity/ }, { timeout: 3000 });
  expect(pill.textContent).toContain('1 row');
});
