import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { glanceUrl, type GlanceFeed } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';

/*
 * The glance opens from every place Ops shows a session (#76): the Edge strip's session boxes and the drill-down's
 * session rows, the same as a board card. In the strip layout, when the strip runs short, "Said N min ago" goes first,
 * then the task list folds to a "Task 2 of 3" pill.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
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
    { content: 'Read the report', status: 'completed' },
    { content: 'Fix the sort', status: 'in_progress' },
    { content: 'Run the tests', status: 'pending' },
  ],
  subagents: 0,
  doing: { tool: 'Bash', target: 'dotnet test', since: ago(2) },
  doingKnown: true,
  title: 'Low-stock report: fix paging order',
};

const board: Board = { repos: [{ repo: 'acme/inventory', sessions: [working], asks: [] }], failures: [], source: { status: 'ok', since: null } };

const feed: GlanceFeed = {
  status: 'ok',
  items: [
    { kind: 'prompt', text: '/implement 142', quiet: false, tool: null, label: null, at: ago(40), done: false },
    { kind: 'narration', text: 'Moving the sort ahead of paging.', quiet: false, tool: null, label: null, at: ago(3), done: false },
  ],
  earlierCut: false,
  usualSeconds: 120,
  quietSeconds: 600,
  opening: null,
};

function stubFetch() {
  vi.stubGlobal('fetch', vi.fn(async (url: string) => (url === glanceUrl('s-1') ? new Response(JSON.stringify(feed), { status: 200 }) : new Response(null, { status: 404 }))));
}

test('clicking a session box on the Edge strip opens its glance over the whole window', async () => {
  stubFetch();
  render(<OpsView board={board} now={now} layout="strip" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);

  fireEvent.click(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' }));

  const glance = screen.getByRole('dialog', { name: 'Glance: Low-stock report: fix paging order' });
  expect(glance.getAttribute('data-layout')).toBe('strip');
  expect(await within(glance).findByText('Moving the sort ahead of paging.')).toBeTruthy();
  expect(document.querySelector('.ops-overlaid')!.hasAttribute('inert')).toBe(true);
});

test('Enter on an Edge session box opens its glance too', () => {
  stubFetch();
  render(<OpsView board={board} now={now} layout="strip" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);

  fireEvent.keyDown(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' }), { key: 'Enter' });

  expect(screen.getByRole('dialog', { name: 'Glance: Low-stock report: fix paging order' })).toBeTruthy();
});

test('clicking a session row in the repo drill-down opens its glance', async () => {
  stubFetch();
  render(<OpsView board={board} now={now} layout="normal" repo="acme/inventory" feeds={NOT_CONNECTED} armAfterMs={0} />);

  fireEvent.click(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' }));

  const glance = screen.getByRole('dialog', { name: 'Glance: Low-stock report: fix paging order' });
  expect(await within(glance).findByText('Moving the sort ahead of paging.')).toBeTruthy();
});

test('on a strip too short for the feed, Said goes first, then the task list folds to a pill', async () => {
  stubFetch();
  // The feed box gets 260px with the Said line, 300px without it, 400px with the task list folded too.
  vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockImplementation(function (this: HTMLElement) {
    if (!this.classList.contains('ops-glance-feed')) return 0;
    const glance = this.closest('.ops-glance')!;
    const level = Number(glance.getAttribute('data-compact') ?? '0');
    return [260, 300, 400][level];
  });
  render(<OpsView board={board} now={now} layout="strip" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);
  fireEvent.click(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' }));
  const glance = screen.getByRole('dialog', { name: 'Glance: Low-stock report: fix paging order' });
  await within(glance).findByText('Moving the sort ahead of paging.');

  // 300px is still under the 320 a readable stretch of feed needs: both steps are taken.
  expect(glance.getAttribute('data-compact')).toBe('2');
  expect(within(glance).queryByText(/^Said /)).toBeNull();
  expect(within(glance).queryByRole('list', { name: 'Tasks' })).toBeNull();
  expect(within(glance).getByText('Task 2 of 3')).toBeTruthy();
});

test('in the normal layout nothing is dropped', async () => {
  stubFetch();
  render(<OpsView board={board} now={now} layout="normal" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);
  fireEvent.click(screen.getByRole('button', { name: 'Glance at Low-stock report: fix paging order' }));
  const glance = screen.getByRole('dialog', { name: 'Glance: Low-stock report: fix paging order' });

  expect(await within(glance).findByText('Said 3 min ago')).toBeTruthy();
  expect(within(glance).getByRole('list', { name: 'Tasks' })).toBeTruthy();
  expect(glance.getAttribute('data-compact')).toBeNull();
});
