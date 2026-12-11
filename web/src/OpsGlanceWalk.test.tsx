import { afterEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { glanceUrl, type AskView, type GlanceFeed, type GlanceItem } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';
import type { Layout } from './layout';

/*
 * Design's walk of the glance, round 1 (#77), items 11–19 and D1: the header leads with the title and keeps the turn's
 * prompt; the running row has its clock; waiting, your turn and can't read each take the Now band's place their own way;
 * coordinator rows show their state; "Said just now"; and with no usual time, stuck rests on the quiet time alone.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const now = new Date(Date.UTC(2026, 11, 10, 18, 0, 0));
const ago = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const secondsAgo = (seconds: number) => new Date(now.getTime() - seconds * 1000).toISOString();

const working: SessionView = {
  id: 's-1',
  branch: 'issue-142-low-stock',
  issue: 142,
  state: 'working',
  stateSince: ago(52),
  lastEventAt: ago(1),
  lastKnown: false,
  lastPrompt: '/implement 142',
  lastMessage: null,
  request: null,
  tasks: null,
  subagents: 0,
  doing: { tool: 'Bash', target: 'dotnet test tests/Inventory.Tests', since: secondsAgo(130) },
  doingKnown: true,
  title: 'Low-stock report: fix paging order',
};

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

const prompt = item('prompt', { text: '/implement 142', at: ago(40) });

const feedOf = (items: GlanceItem[], fields: Partial<GlanceFeed> = {}): GlanceFeed => ({
  status: 'ok',
  items,
  earlierCut: false,
  usualSeconds: null,
  quietSeconds: 600,
  opening: items[0]?.kind === 'prompt' ? items[0] : null,
  ...fields,
});

const runningTurn = feedOf([
  prompt,
  item('narration', { text: 'Running the report tests next.', at: secondsAgo(140) }),
  item('tool', { tool: 'Bash', label: 'Run the report tests', at: secondsAgo(130), done: false }),
]);

function boardWith(sessions: SessionView[], asks: AskView[] = []): Board {
  return { repos: [{ repo: 'acme/inventory', sessions, asks }], failures: [], source: { status: 'ok', since: null } };
}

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

const view = (board: Board, layout: Layout = 'normal', testMode = false) => (
  <OpsView board={board} now={now} layout={layout} repo={null} feeds={NOT_CONNECTED} armAfterMs={0} testMode={testMode} />
);

function openGlance(title: string) {
  fireEvent.click(screen.getAllByRole('button', { name: `Glance at ${title}` })[0]);
  return screen.getByRole('dialog', { name: `Glance: ${title}` });
}

// ----- 11 -----

for (const layout of ['normal', 'strip'] as const) {
  test(`11 (${layout}): the title leads, then the state, then X; under it repo, branch with its icon, and the turn's prompt`, async () => {
    stubFetch({ [glanceUrl('s-1')]: [runningTurn] });
    render(view(boardWith([working]), layout));

    const glance = openGlance('Low-stock report: fix paging order');
    const head = glance.querySelector('.ops-glance-head')!;
    const [titleRow, where] = [...head.children];
    expect(titleRow.className).toBe('ops-glance-title-row');
    expect([...titleRow.children].map((child) => child.className)).toEqual(['ops-glance-title', 'ops-glance-state', 'spacer', 'ops-close']);
    expect(where.className).toBe('ops-glance-where');
    expect(where.querySelector('.ops-glance-repo')!.textContent).toBe('inventory');
    const branch = where.querySelector('.ops-glance-branch')!;
    expect(branch.textContent).toBe('issue-142-low-stock');
    expect(branch.querySelector('svg')).not.toBeNull();
    await waitFor(() => expect(where.querySelector('.ops-glance-turn')!.textContent).toBe('Turn started 40 min ago · You: “/implement 142”'));
  });
}

test('11: the prompt stays in the header when the feed is cut, and the You box is gone from the feed', async () => {
  const cut = feedOf([item('narration', { text: 'Still on it.', at: ago(1) })], { earlierCut: true, opening: prompt });
  stubFetch({ [glanceUrl('s-1')]: [cut] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');

  await within(glance).findByText('Earlier rows not shown');
  expect(glance.querySelector('.ops-glance-turn')!.textContent).toBe('Turn started 40 min ago · You: “/implement 142”');
  expect(glance.querySelector('[data-kind="prompt"]')).toBeNull();
});

test('11: with no opening read, the header falls back to the last prompt the hook sent, with no time', async () => {
  stubFetch({ [glanceUrl('s-1')]: [feedOf([], { status: 'unreadable' })] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');

  await within(glance).findByText('No feed: the transcript couldn’t be read');
  expect(glance.querySelector('.ops-glance-turn')!.textContent).toBe('You: “/implement 142”');
});

// ----- 12 -----

test('12: the running tool row shows its clock beside the spinner, the same clock as the Now band', async () => {
  stubFetch({ [glanceUrl('s-1')]: [runningTurn] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');
  const row = (await within(glance).findByText('Run the report tests')).closest('li')!;

  expect(row.getAttribute('data-running')).toBe('true');
  const clock = row.querySelector('.ops-glance-tool-running')!;
  expect(clock.textContent).toContain('2 min 10 s');
  expect(clock.querySelector('svg')).not.toBeNull();
  expect(within(glance).getByRole('group', { name: 'Now' }).querySelector('.ops-glance-now-clock')!.textContent).toBe('2 min 10 s');
});

// ----- 14 -----

const waitingSession: SessionView = { ...working, id: 's-w', state: 'needsYou', stateSince: ago(2), doing: null, title: 'Write the tests for this branch' };
const permission: AskView = {
  id: 'a-1',
  sessionId: 's-w',
  branch: 'issue-142-low-stock',
  kind: 'permission',
  tool: 'Bash',
  text: 'dotnet test --filter Reconciliation',
  buttons: ['allow', 'deny'],
  openedAt: ago(2),
  state: 'open',
  prompt: 'Write tests',
  message: null,
  options: null,
  more: null,
};

test('14: waiting, the amber banner takes the Now band’s place and the glance is marked waiting', async () => {
  stubFetch({ [glanceUrl('s-w')]: [feedOf([prompt])] });
  render(view(boardWith([waitingSession], [permission])));

  const glance = openGlance('Write the tests for this branch');

  expect(within(glance).getByRole('group', { name: 'Waiting on you' })).toBeTruthy();
  expect(within(glance).queryByRole('group', { name: 'Now' })).toBeNull();
  expect(glance.getAttribute('data-waiting')).toBe('true');
  expect(within(glance).getByRole('button', { name: 'Open to answer' }).className).toBe('ops-glance-ask-open');
});

// ----- 15 -----

const yourTurn: SessionView = { ...working, id: 's-2', state: 'yourTurn', stateSince: ago(3), doing: null, title: 'Gift-card balance check' };
const question: AskView = { ...permission, id: 'q-1', sessionId: 's-2', kind: 'question', tool: null, text: 'Push it?', buttons: ['push'] };

test('15: a Your turn session with an Ask: the band reads “Done, your turn” with Open to answer, which opens its card', async () => {
  stubFetch({ [glanceUrl('s-2')]: [feedOf([prompt, item('reply', { text: 'Committed. Push it?', at: ago(3) })])] });
  render(view(boardWith([yourTurn], [question])));

  const glance = openGlance('Gift-card balance check');
  const band = within(glance).getByRole('group', { name: 'Now' });

  expect(band.textContent).toContain('Done, your turn');
  expect(within(glance).queryByRole('group', { name: 'Waiting on you' })).toBeNull();
  expect(glance.getAttribute('data-waiting')).toBeNull();
  fireEvent.click(within(band).getByRole('button', { name: 'Open to answer' }));
  expect(screen.queryByRole('dialog', { name: /^Glance/ })).toBeNull();
  expect(screen.getByRole('dialog', { name: /in acme\/inventory$/ })).toBeTruthy();
});

test('15: with no Ask, no button', async () => {
  stubFetch({ [glanceUrl('s-2')]: [feedOf([prompt])] });
  render(view(boardWith([yourTurn])));

  const glance = openGlance('Gift-card balance check');
  const band = within(glance).getByRole('group', { name: 'Now' });

  expect(band.textContent).toContain('Done, your turn');
  expect(within(band).queryByRole('button')).toBeNull();
});

// ----- 16 -----

test('16: can’t read: a red banner where the Now band goes, a labeled feed panel, and a retry every 15 seconds', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const urls = stubFetch({ [glanceUrl('s-1')]: [feedOf([], { status: 'unreadable' })] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');
  const banner = await within(glance).findByRole('group', { name: 'Can’t read this session' });

  expect(within(glance).queryByRole('group', { name: 'Now' })).toBeNull();
  expect(banner.textContent).toContain('Can’t read this session');
  expect(banner.textContent).toMatch(/last tried \d+ sec ago · trying every 15 sec/);
  expect(banner.textContent).toContain('Wren couldn’t open its transcript (moved or locked). Its state and tasks still come from the hook, so they stay live.');
  const panel = glance.querySelector('.ops-glance-nofeed')!;
  expect(panel.textContent).toContain('No feed: the transcript couldn’t be read');
  expect(panel.textContent).toContain('Not an empty turn. Open the session in the desktop app to see it.');
  expect(panel.querySelector('svg')).not.toBeNull();

  expect(urls).toHaveLength(1);
  await act(async () => vi.advanceTimersByTimeAsync(15_000));
  expect(urls).toHaveLength(2);
});

test('16: once the transcript reads again, the banner goes and the feed is back', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  stubFetch({ [glanceUrl('s-1')]: [feedOf([], { status: 'unreadable' }), runningTurn] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');
  await within(glance).findByRole('group', { name: 'Can’t read this session' });
  await act(async () => vi.advanceTimersByTimeAsync(15_000));

  await within(glance).findByText('Running the report tests next.');
  expect(within(glance).queryByRole('group', { name: 'Can’t read this session' })).toBeNull();
  expect(within(glance).getByRole('group', { name: 'Now' })).toBeTruthy();
});

// ----- 17 -----

test('17: coordinator rows: the label on one line, each row an icon in its state’s color, title, state and age, chevron', () => {
  const child = (id: string, title: string, state: SessionView['state']): SessionView => ({
    ...working,
    id,
    title,
    state,
    stateSince: ago(9),
    doing: null,
    parent: { id: 's-1', title: 'Low-stock report: fix paging order' },
  });
  stubFetch({ [glanceUrl('s-1')]: [feedOf([prompt])] });
  render(view(boardWith([working, child('c-1', 'Fix paging order', 'working'), child('c-2', 'Write the tests', 'needsYou'), child('c-3', 'Export CSV', 'yourTurn')])));

  const glance = openGlance('Low-stock report: fix paging order');
  const nested = glance.querySelector('.ops-glance-nested')!;

  // Round 2: the small line under the label starts with the count, no leading "·"; the side widens for full titles.
  expect(nested.querySelector('h3')!.textContent).toBe('Sessions it started3 · tap one for its glance');
  expect(glance.querySelector('.ops-glance-side')!.hasAttribute('data-nested')).toBe(true);
  const rows = [...nested.querySelectorAll('.ops-glance-nested-row')];
  expect(rows.map((row) => row.getAttribute('data-state'))).toEqual(['working', 'needsYou', 'yourTurn']);
  // Working spins; the others have a dot. Each ends with a chevron.
  expect(rows[0].firstElementChild!.tagName.toLowerCase()).toBe('svg');
  expect(rows[1].firstElementChild!.className).toBe('ops-glance-nested-dot');
  expect(rows[2].firstElementChild!.className).toBe('ops-glance-nested-dot');
  for (const row of rows) expect(row.lastElementChild!.tagName.toLowerCase()).toBe('svg');
  expect(rows[1].textContent).toBe('Write the testsNeeds you · 9 min');
});

// ----- 18 -----

for (const layout of ['normal', 'strip'] as const) {
  test(`18 (${layout}): in test mode the glance sits in the body under the TEST DATA bar, never over it`, () => {
    stubFetch({ [glanceUrl('s-1')]: [feedOf([prompt])] });
    render(view(boardWith([working]), layout, true));

    const glance = openGlance('Low-stock report: fix paging order');
    const body = glance.closest('.ops-test-body')!;

    expect(body).not.toBeNull();
    expect(body.contains(screen.getByRole('status', { name: 'Test data' }))).toBe(false);
  });
}

// ----- 19 -----

test('19: under a minute the Now band reads “Said just now”', async () => {
  stubFetch({ [glanceUrl('s-1')]: [feedOf([prompt, item('narration', { text: 'Starting.', at: secondsAgo(40) })])] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');

  expect(await within(glance).findByText('Said just now')).toBeTruthy();
});

test('19: from a minute on, “Said 4 min ago”', async () => {
  stubFetch({ [glanceUrl('s-1')]: [feedOf([prompt, item('narration', { text: 'Starting.', at: secondsAgo(4 * 60 + 20) })])] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');

  expect(await within(glance).findByText('Said 4 min ago')).toBeTruthy();
});

// ----- D1 -----

test('D1: with no usual time there is no “usually” at all', async () => {
  stubFetch({ [glanceUrl('s-1')]: [runningTurn] });
  render(view(boardWith([working])));

  const glance = openGlance('Low-stock report: fix paging order');
  const band = within(glance).getByRole('group', { name: 'Now' });

  await within(glance).findByText('Run the report tests');
  expect(band.textContent).not.toContain('usually');
  expect(band.getAttribute('data-stuck')).toBeNull();
});

test('D1: with no usual time, no new rows for the quiet time alone is stuck; the running row’s clock turns amber with it', async () => {
  const session = { ...working, doing: { tool: 'Bash', target: 'dotnet test', since: ago(12) } };
  const feed = feedOf([prompt, item('narration', { text: 'Running it.', at: ago(12) }), item('tool', { tool: 'Bash', label: 'Run it', at: ago(11), done: false })]);
  stubFetch({ [glanceUrl('s-1')]: [feed] });
  render(view(boardWith([session])));

  const glance = openGlance('Low-stock report: fix paging order');
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.getAttribute('data-stuck')).toBe('true'));
  expect(band.textContent).toContain('no new rows for 11 min');
  expect(band.textContent).not.toContain('usually');
  expect(within(glance).getByRole('region', { name: 'Feed' }).getAttribute('data-stuck')).toBe('true');
});

test('D1: a 20-second quiet time (the walk host’s) shows stuck after 20 seconds with no new rows, in seconds', async () => {
  const session = { ...working, doing: { tool: 'Bash', target: 'dotnet test', since: secondsAgo(25) } };
  const feed = feedOf([prompt, item('tool', { tool: 'Bash', label: 'Run it', at: secondsAgo(25), done: false })], { quietSeconds: 20 });
  stubFetch({ [glanceUrl('s-1')]: [feed] });
  render(view(boardWith([session]), 'strip'));

  const glance = openGlance('Low-stock report: fix paging order');
  const band = within(glance).getByRole('group', { name: 'Now' });

  await waitFor(() => expect(band.getAttribute('data-stuck')).toBe('true'));
  expect(band.textContent).toContain('no new rows for 25 sec');
});
