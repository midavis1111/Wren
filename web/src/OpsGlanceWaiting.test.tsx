import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { glanceUrl, type AskView, type GlanceFeed, type GlanceItem } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';

/*
 * Waiting sessions, subagents and nested sessions (#75): an open Ask shows as a banner that swaps to its open card;
 * a running subagent spins; a coordinator lists the sessions it started; an ended session spins nothing; a glance whose
 * session leaves the board closes itself and says so.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const now = new Date(Date.UTC(2026, 11, 10, 18, 0, 0));
const ago = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

const base: SessionView = {
  id: 's-1',
  branch: 'issue-142-low-stock',
  issue: 142,
  state: 'working',
  stateSince: ago(40),
  lastEventAt: ago(1),
  lastKnown: false,
  lastPrompt: 'Coordinate #142',
  lastMessage: null,
  request: null,
  tasks: null,
  subagents: 0,
  doing: null,
  doingKnown: true,
  title: 'Low-stock report: coordinator',
};

const waiting: SessionView = { ...base, id: 's-w', state: 'needsYou', stateSince: ago(2), title: 'Write the tests for this branch' };

const permission: AskView = {
  id: 'a-1',
  sessionId: 's-w',
  branch: 'issue-142-low-stock',
  kind: 'permission',
  tool: 'Bash',
  text: 'dotnet test tests/LaurensHope.Inventory.Tests --filter Reconciliation',
  buttons: ['allow', 'deny'],
  openedAt: ago(2),
  state: 'open',
  prompt: 'Write tests for the low-stock report',
  message: null,
  options: null,
  more: null,
};

function boardWith(sessions: SessionView[], asks: AskView[] = []): Board {
  return { repos: [{ repo: 'acme/inventory', sessions, asks }], failures: [], source: { status: 'ok', since: null } };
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

const feedOf = (items: GlanceItem[]): GlanceFeed => ({ status: 'ok', items, earlierCut: false, usualSeconds: null, quietSeconds: 600, opening: null });

function stubFetch(feeds: Record<string, GlanceFeed>) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => (feeds[url] ? new Response(JSON.stringify(feeds[url]), { status: 200 }) : new Response(null, { status: 404 }))),
  );
}

const view = (board: Board) => <OpsView board={board} now={now} layout="normal" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />;

function openGlance(title: string) {
  fireEvent.click(screen.getByRole('button', { name: `Glance at ${title}` }));
  return screen.getByRole('dialog', { name: `Glance: ${title}` });
}

test('an open Ask shows as a banner whose one button swaps the glance for its open card; the glance answers nothing', () => {
  stubFetch({ [glanceUrl('s-w')]: feedOf([item('prompt', { text: 'Write tests' })]) });
  render(view(boardWith([waiting], [permission])));

  const glance = openGlance('Write the tests for this branch');
  const banner = within(glance).getByRole('group', { name: 'Waiting on you' });
  expect(banner.textContent).toContain('Waiting on you: wants to run Bash');
  expect(banner.textContent).toContain('dotnet test tests/LaurensHope.Inventory.Tests');
  expect(within(glance).queryByRole('button', { name: /^(Allow|Deny)/ })).toBeNull();

  fireEvent.click(within(banner).getByRole('button', { name: 'Open to answer' }));

  expect(screen.queryByRole('dialog', { name: /^Glance/ })).toBeNull();
  expect(screen.getByRole('dialog', { name: /in acme\/inventory$/ })).toBeTruthy();
});

test('the banner goes when the Ask stops being open', () => {
  stubFetch({ [glanceUrl('s-w')]: feedOf([]) });
  const { rerender } = render(view(boardWith([waiting], [permission])));
  const glance = openGlance('Write the tests for this branch');
  expect(within(glance).getByRole('group', { name: 'Waiting on you' })).toBeTruthy();

  rerender(view(boardWith([{ ...waiting, state: 'working' }], [{ ...permission, state: 'answered' }])));

  expect(within(glance).queryByRole('group', { name: 'Waiting on you' })).toBeNull();
});

test('a running subagent’s row spins with its description, and shows done once its result is in', async () => {
  stubFetch({
    [glanceUrl('s-1')]: feedOf([
      item('prompt', { text: 'Coordinate #142' }),
      item('tool', { tool: 'Agent', label: 'Review the glance diff', done: true }),
      item('tool', { tool: 'Agent', label: 'Draw Q1 pop-up prototypes', done: false }),
    ]),
  });
  render(view(boardWith([{ ...base, subagents: 1 }])));

  const glance = openGlance('Low-stock report: coordinator');
  const rows = await within(glance).findByRole('list', { name: 'Started 2 subagents' });
  const [review, draw] = within(rows).getAllByRole('listitem');
  expect(review.textContent).toContain('Review the glance diff');
  expect(review.getAttribute('data-running')).toBeNull();
  expect(draw.textContent).toContain('Draw Q1 pop-up prototypes');
  expect(draw.getAttribute('data-running')).toBe('true');
});

test('a coordinator’s glance lists its nested sessions with title and state, each opening its own glance', async () => {
  const child = (id: string, title: string, state: SessionView['state']): SessionView => ({
    ...base,
    id,
    title,
    state,
    stateSince: ago(9),
    parent: { id: 's-1', title: 'Low-stock report: coordinator' },
  });
  stubFetch({ [glanceUrl('s-1')]: feedOf([item('prompt', { text: 'Coordinate' })]), [glanceUrl('c-2')]: feedOf([item('narration', { text: 'Exporting.' })]) });
  render(view(boardWith([base, child('c-1', 'Fix paging order', 'working'), child('c-2', 'Export the report as CSV', 'yourTurn')])));

  const glance = openGlance('Low-stock report: coordinator');
  const nested = within(glance).getByRole('list', { name: 'Sessions it started' });
  const rows = within(nested).getAllByRole('button');
  expect(rows.map((row) => row.textContent)).toEqual(['Fix paging orderWorking · 9 min', 'Export the report as CSVYour turn · 9 min']);

  fireEvent.click(rows[1]);
  const childGlance = screen.getByRole('dialog', { name: 'Glance: Export the report as CSV' });
  expect(await within(childGlance).findByText('Exporting.')).toBeTruthy();
});

test('an ended session’s glance has nothing spinning', async () => {
  stubFetch({
    [glanceUrl('s-1')]: feedOf([item('prompt', { text: 'Go' }), item('narration', { text: 'Running it.' }), item('tool', { tool: 'Bash', label: 'Run it', done: false })]),
  });
  const { rerender } = render(view(boardWith([base])));
  const glance = openGlance('Low-stock report: coordinator');
  // The board shows an ended session off its main column; its glance, once open, follows it there.
  rerender(view(boardWith([{ ...base, state: 'ended', doing: null }])));

  await within(glance).findByText('Running it.');
  fireEvent.click(within(glance).getByRole('button', { name: /^Ran 1 command/ }));
  expect(within(glance).getByText('Run it')).toBeTruthy();
  expect(glance.querySelector('[data-running]')).toBeNull();
  expect(within(glance).getByRole('group', { name: 'Now' }).querySelector('.ops-glance-now-clock')).toBeNull();
});

test('a glance whose session leaves the board closes with a short line saying so', async () => {
  stubFetch({ [glanceUrl('s-1')]: feedOf([]) });
  const { rerender } = render(view(boardWith([base])));
  openGlance('Low-stock report: coordinator');

  rerender(view(boardWith([])));

  await waitFor(() => expect(screen.queryByRole('dialog', { name: /^Glance/ })).toBeNull());
  expect(screen.getByText('Low-stock report: coordinator left the board, so its glance closed.').getAttribute('aria-live')).toBe('polite');
});

test('the banner masks a secret in the command, which the open card still shows whole', () => {
  const token = 'ghp_abcdefghijklmnopqrstuvwxyz0123456789';
  stubFetch({ [glanceUrl('s-w')]: feedOf([]) });
  render(view(boardWith([waiting], [{ ...permission, text: `curl -H "Authorization: token ${token}" -d '{"password": "hunter2 hunter"}' https://api.example.com` }])));

  const glance = openGlance('Write the tests for this branch');
  const banner = within(glance).getByRole('group', { name: 'Waiting on you' });
  expect(banner.textContent).not.toContain(token.slice(6));
  expect(banner.textContent).not.toContain('hunter');
  expect(banner.textContent).toContain('ghp_ab••••••••');
  expect(banner.textContent).toContain('"password": "hu••••••••"');

  fireEvent.click(within(banner).getByRole('button', { name: 'Open to answer' }));
  expect(screen.getByRole('dialog', { name: /in acme\/inventory$/ }).textContent).toContain(token);
});
