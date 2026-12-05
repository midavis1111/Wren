import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AskStack } from './OpsAsks';
import { OpsView } from './OpsBoard';
import { ANSWER_ASK, type AskView } from './opsApi';
import { waitingCount, type Board, type SessionView } from './sessionBoard';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const now = new Date(Date.UTC(2026, 11, 4, 18, 0, 0));
const LONG_COMMAND =
  'dotnet test LaurensHope.Inventory.slnx --configuration Release --filter "FullyQualifiedName~LowStockReportTests" --logger "trx;LogFileName=low-stock.trx" --results-directory ./artifacts/test-results -- RunConfiguration.TestSessionTimeout=600000';

function ask(fields: Partial<AskView> = {}): AskView {
  return {
    id: 'ask-1',
    sessionId: 's-1',
    branch: 'issue-44',
    kind: 'permission',
    tool: 'Bash',
    text: 'dotnet test',
    buttons: ['allow', 'deny'],
    openedAt: new Date(now.getTime() - 2 * 60_000).toISOString(),
    state: 'open',
    ...fields,
  };
}

function session(fields: Partial<SessionView> & Pick<SessionView, 'id'>): SessionView {
  return {
    branch: 'issue-44',
    issue: 44,
    state: 'needsYou',
    stateSince: now.toISOString(),
    lastEventAt: now.toISOString(),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: { tool: 'Bash', detail: 'dotnet test' },
    tasks: null,
    subagents: 0,
    ...fields,
  };
}

// A fetch that answers every call with `status` and `body`, and records what it was sent.
function stubFetch(status: number, body: unknown = null) {
  const calls: { url: string; body: unknown }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init: RequestInit) => {
      calls.push({ url, body: JSON.parse(init.body as string) });
      return new Response(body === null ? null : JSON.stringify(body), { status });
    }),
  );
  return calls;
}

test('a Needs you card shows the tool and its whole command, three lines until Show all', () => {
  render(<AskStack armAfterMs={0} asks={[ask({ text: LONG_COMMAND })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Needs you' });
  expect(within(card).getByText(/Bash/)).toBeTruthy();
  const command = card.querySelector('.ops-ask-text')!;
  expect(command.textContent).toBe(LONG_COMMAND);
  expect(command.getAttribute('data-open')).toBe('false');

  const more = within(card).getByRole('button', { name: 'Show all' });
  expect(more.getAttribute('aria-expanded')).toBe('false');
  fireEvent.click(more);

  expect(command.getAttribute('data-open')).toBe('true');
  expect(within(card).getByRole('button', { name: 'Show less' }).getAttribute('aria-expanded')).toBe('true');
});

test('a short command has no Show all', () => {
  render(<AskStack armAfterMs={0} asks={[ask()]} now={now} />);

  expect(screen.queryByRole('button', { name: 'Show all' })).toBeNull();
});

test('Allow answers its own Ask by id, once, and holds both buttons while it goes', async () => {
  const calls = stubFetch(204);
  render(<AskStack armAfterMs={0} asks={[ask({ id: 'ask-1' }), ask({ id: 'ask-2', sessionId: 's-2', text: 'git push' })]} now={now} />);

  const second = screen.getAllByRole('article', { name: 'Needs you' })[1];
  fireEvent.click(within(second).getByRole('button', { name: 'Allow' }));

  expect((within(second).getByRole('button', { name: 'Allow' }) as HTMLButtonElement).disabled).toBe(true);
  expect((within(second).getByRole('button', { name: 'Deny' }) as HTMLButtonElement).disabled).toBe(true);
  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0]).toEqual({ url: ANSWER_ASK, body: { id: 'ask-2', key: 'allow' } });
});

test('Deny sends deny', async () => {
  const calls = stubFetch(204);
  render(<AskStack armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Deny' }));

  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0].body).toEqual({ id: 'ask-1', key: 'deny' });
});

test.each([
  ['answered', 'Already answered.'],
  ['released', 'Answered in the session.'],
  ['timedOut', 'Timed out. Answer in the session.'],
  ['unknown', 'No longer held. Answer in the session.'],
])('a 409 (%s) says what happened and takes the buttons away', async (state, words) => {
  stubFetch(409, { state });
  render(<AskStack armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));

  expect(await screen.findByText(words)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Allow' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Deny' })).toBeNull();
});

test('a refused card stays a moment after its Ask leaves the board, so the words are seen', async () => {
  stubFetch(409, { state: 'answered' });
  const { rerender } = render(<AskStack armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));
  await screen.findByText('Already answered.');
  rerender(<AskStack armAfterMs={0} asks={[]} now={now} />);

  expect(screen.getByText('Already answered.')).toBeTruthy();
});

test('when Wren can’t be reached, it says so and the buttons work again', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('Failed to fetch'))));
  render(<AskStack armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));

  expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'Couldn’t reach Wren. Try again.');
  expect((screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement).disabled).toBe(false);
});

test('the card sits at the top of its own repo’s column, above the sessions', () => {
  const board: Board = {
    repos: [
      { repo: 'acme/widgets', sessions: [session({ id: 's-1' })], asks: [ask()] },
      { repo: 'acme/other', sessions: [session({ id: 's-2', state: 'working', request: null })], asks: [] },
    ],
    failures: [],
    source: { status: 'ok', since: null },
  };
  render(<OpsView board={board} now={now} layout="strip" repo={null} />);

  const column = screen.getByRole('region', { name: 'acme/widgets' });
  const card = within(column).getByRole('article', { name: 'Needs you' });
  const sessions = within(column).getByRole('region', { name: 'Claude sessions' });
  expect(card.compareDocumentPosition(sessions) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(within(screen.getByRole('region', { name: 'acme/other' })).queryByRole('article', { name: 'Needs you' })).toBeNull();
});

test('the drill-down shows the repo’s Asks too', () => {
  const board: Board = {
    repos: [{ repo: 'acme/widgets', sessions: [session({ id: 's-1' })], asks: [ask()] }],
    failures: [],
    source: { status: 'ok', since: null },
  };
  render(<OpsView board={board} now={now} layout="strip" repo="acme/widgets" />);

  expect(screen.getByRole('article', { name: 'Needs you' })).toBeTruthy();
});

test('the Ops badge counts a session with an open Ask once, and an Ask whose session isn’t shown waiting too', () => {
  const board: Board = {
    repos: [
      { repo: 'acme/widgets', sessions: [session({ id: 's-1' }), session({ id: 's-2', state: 'working', request: null })], asks: [ask({ sessionId: 's-1' }), ask({ id: 'ask-2', sessionId: 's-2' })] },
    ],
    failures: [],
    source: { status: 'ok', since: null },
  };

  expect(waitingCount(board)).toBe(2);
});

test('a card’s buttons arm only after it has held its place a moment, and again after the card above it leaves', async () => {
  stubFetch(204);
  const first = ask({ id: 'ask-1' });
  const second = ask({ id: 'ask-2', sessionId: 's-2', text: 'git push --force' });
  const { rerender } = render(<AskStack armAfterMs={150} asks={[first, second]} now={now} />);
  const allowOf = (index: number) => within(screen.getAllByRole('article', { name: 'Needs you' })[index]).getByRole('button', { name: 'Allow' }) as HTMLButtonElement;

  expect(allowOf(0).disabled).toBe(true);
  await waitFor(() => expect(allowOf(0).disabled).toBe(false));
  expect(allowOf(1).disabled).toBe(false);

  // The first card leaves: the second slides into its place under Mike's finger, so it isn't live at once.
  rerender(<AskStack armAfterMs={150} asks={[second]} now={now} />);
  expect(allowOf(0).disabled).toBe(true);
  await waitFor(() => expect(allowOf(0).disabled).toBe(false));
});

test('a card that moves on screen without changing its place in the stack (a column sliding over) is disarmed until it settles', async () => {
  stubFetch(204);
  let top = 100;
  const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    () => ({ top, left: 40, bottom: top + 200, right: 640, width: 600, height: 200, x: 40, y: top, toJSON: () => ({}) }) as DOMRect,
  );
  try {
    const card = ask();
    const { rerender } = render(<AskStack armAfterMs={150} asks={[card]} now={now} />);
    const allow = () => screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement;
    await waitFor(() => expect(allow().disabled).toBe(false));

    top = 40;
    rerender(<AskStack armAfterMs={150} asks={[card]} now={new Date(now.getTime() + 1_000)} />);

    expect(allow().disabled).toBe(true);
    await waitFor(() => expect(allow().disabled).toBe(false));
  } finally {
    rect.mockRestore();
  }
});

test('a tap on a card that has moved since it armed is not sent', async () => {
  const calls = stubFetch(204);
  let top = 100;
  const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    () => ({ top, left: 40, bottom: top + 200, right: 640, width: 600, height: 200, x: 40, y: top, toJSON: () => ({}) }) as DOMRect,
  );
  try {
    render(<AskStack armAfterMs={150} asks={[ask()]} now={now} />);
    const allow = () => screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement;
    await waitFor(() => expect(allow().disabled).toBe(false));

    // It moves, and the tap lands before anything re-renders.
    top = 300;
    fireEvent.click(allow());

    expect(calls).toHaveLength(0);
    expect(allow().disabled).toBe(true);
  } finally {
    rect.mockRestore();
  }
});
