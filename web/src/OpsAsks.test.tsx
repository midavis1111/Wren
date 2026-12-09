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
    prompt: null,
    message: null,
    options: null,
    more: null,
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

// Whether a permission card's command overflows its three lines, as the browser would measure it.
function commandOverflows(overflows: boolean) {
  const scroll = vi.spyOn(HTMLElement.prototype, 'scrollHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.classList.contains('ops-ask-text') && overflows && this.getAttribute('data-open') === 'false' ? 200 : 63;
  });
  const client = vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockImplementation(() => 63);
  return () => {
    scroll.mockRestore();
    client.mockRestore();
  };
}

test('a Needs you card names the tool “Wants to run Bash” and shows a command that fits whole, with Allow and Deny', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask({ text: LONG_COMMAND })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Needs you' });
  expect(within(card).getByText('Wants to run Bash')).toBeTruthy();
  expect(card.querySelector('.ops-ask-text')!.textContent).toBe(LONG_COMMAND);
  expect(within(card).queryByRole('button', { name: 'Show all' })).toBeNull();
  expect(within(card).getAllByRole('button').map((button) => button.textContent)).toEqual(['Allow', 'Deny']);
});

test('away from Ops, a command that doesn’t fit is three lines with Show all, and Allow only shows once it is open', () => {
  const restore = commandOverflows(true);
  try {
    render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask({ text: LONG_COMMAND })]} now={now} />);
    const card = screen.getByRole('article', { name: 'Needs you' });
    const command = card.querySelector('.ops-ask-text')!;
    expect(command.getAttribute('data-open')).toBe('false');
    expect(within(card).queryByRole('button', { name: 'Allow' })).toBeNull();
    expect(within(card).getByRole('button', { name: 'Deny' })).toBeTruthy();

    const more = within(card).getByRole('button', { name: 'Show all' });
    expect(more.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(more);

    expect(command.getAttribute('data-open')).toBe('true');
    expect(within(card).getByRole('button', { name: 'Show less' }).getAttribute('aria-expanded')).toBe('true');
    expect(within(card).getAllByRole('button', { name: /Allow|Deny/ }).map((button) => button.textContent)).toEqual(['Allow', 'Deny']);
  } finally {
    restore();
  }
});

test('a short command has no Show all', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask()]} now={now} />);

  expect(screen.queryByRole('button', { name: 'Show all' })).toBeNull();
});

test('Allow answers its own Ask by id (the oldest, on top), once, and holds both buttons while it goes', async () => {
  const calls = stubFetch(204);
  const older = new Date(now.getTime() - 9 * 60_000).toISOString();
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask({ id: 'ask-1' }), ask({ id: 'ask-2', sessionId: 's-2', text: 'git push', openedAt: older })]} now={now} />);

  const top = screen.getByRole('article', { name: 'Needs you' });
  expect(within(top).getByText('git push')).toBeTruthy();
  fireEvent.click(within(top).getByRole('button', { name: 'Allow' }));

  expect((within(top).getByRole('button', { name: 'Allow' }) as HTMLButtonElement).disabled).toBe(true);
  expect((within(top).getByRole('button', { name: 'Deny' }) as HTMLButtonElement).disabled).toBe(true);
  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0]).toEqual({ url: ANSWER_ASK, body: { id: 'ask-2', key: 'allow' } });
});

test('Deny sends deny', async () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask()]} now={now} />);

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
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));

  expect(await screen.findByText(words)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Allow' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Deny' })).toBeNull();
});

test('a refused card stays a moment after its Ask leaves the board, so the words are seen', async () => {
  stubFetch(409, { state: 'answered' });
  const { rerender } = render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));
  await screen.findByText('Already answered.');
  rerender(<AskStack repo="acme/widgets" armAfterMs={0} asks={[]} now={now} />);

  expect(screen.getByText('Already answered.')).toBeTruthy();
});

test('when Wren can’t be reached, it says so and the buttons work again', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('Failed to fetch'))));
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask()]} now={now} />);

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
  const { rerender } = render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[first, second]} now={now} />);
  const allow = () => screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement;

  expect(allow().disabled).toBe(true);
  await waitFor(() => expect(allow().disabled).toBe(false));

  // The top card leaves: the next slides into its place under Mike's finger, so it isn't live at once.
  rerender(<AskStack repo="acme/widgets" armAfterMs={150} asks={[second]} now={now} />);
  expect(screen.getByText('git push --force')).toBeTruthy();
  expect(allow().disabled).toBe(true);
  await waitFor(() => expect(allow().disabled).toBe(false));
});

test('a card that moves on screen without changing its place in the stack (a column sliding over) is disarmed until it settles', async () => {
  stubFetch(204);
  let top = 100;
  const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    () => ({ top, left: 40, bottom: top + 200, right: 640, width: 600, height: 200, x: 40, y: top, toJSON: () => ({}) }) as DOMRect,
  );
  try {
    const card = ask();
    const { rerender } = render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[card]} now={now} />);
    const allow = () => screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement;
    await waitFor(() => expect(allow().disabled).toBe(false));

    top = 40;
    rerender(<AskStack repo="acme/widgets" armAfterMs={150} asks={[card]} now={new Date(now.getTime() + 1_000)} />);

    expect(allow().disabled).toBe(true);
    await waitFor(() => expect(allow().disabled).toBe(false));
  } finally {
    rect.mockRestore();
  }
});

function question(fields: Partial<AskView> = {}): AskView {
  return ask({ id: 'q-1', kind: 'question', tool: null, text: 'Shall I commit it?', buttons: ['commit'], ...fields });
}

test('a merge question’s card is headed Wants to merge, quotes its question, with its buttons and Reply…', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ text: 'Merge it into main?', buttons: ['merge', 'notYet'] })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Wants to merge' });
  expect(within(card).getByText('Wants to merge')).toBeTruthy();
  expect(card.getAttribute('data-tone')).toBe('amber');
  expect(within(card).getByText('issue-44')).toBeTruthy();
  const quoted = card.querySelector('.ops-ask-question')!;
  expect(quoted.textContent).toBe('Merge it into main?');
  expect(quoted.getAttribute('data-open')).toBe('true');
  expect(within(card).queryByText(/Wants to use/)).toBeNull();
  expect(within(card).getAllByRole('button').map((button) => button.textContent)).toEqual(['Merge', 'Not yet', 'Reply…']);
});

test('a Your turn card shows its whole last paragraph, three lines until Show all, as a Needs you card does', () => {
  const paragraph = 'Plan: rebase and force-push,\nthen delete the old branch,\nthen tidy the tags.\nGo ahead?';
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ text: paragraph, buttons: ['yes', 'notYet'] })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Your turn' });
  const quoted = card.querySelector('.ops-ask-question')!;
  expect(quoted.textContent).toBe(paragraph);
  expect(quoted.getAttribute('data-open')).toBe('false');
  const more = within(card).getByRole('button', { name: 'Show all' });
  expect(more.getAttribute('aria-controls')).toBe(quoted.id);
  fireEvent.click(more);

  expect(quoted.getAttribute('data-open')).toBe('true');
  expect(within(card).getByRole('button', { name: 'Show less' }).getAttribute('aria-expanded')).toBe('true');
});

test('a Your turn card says what it answers: Re: the session’s last prompt, under its header', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ prompt: 'Fix the low-stock report' })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Your turn' });
  const re = card.querySelector('.ops-ask-prompt')!;
  expect(re.textContent).toBe('Re: Fix the low-stock report');
  expect(card.querySelector('.ops-ask-head')!.nextElementSibling).toBe(re);
});

test('a Your turn card with no prompt seen has no Re: line', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ prompt: null })]} now={now} />);

  expect(screen.getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-prompt')).toBeNull();
});

test.each([
  [['commit'], ['Commit it']],
  [['push', 'notYet'], ['Push', 'Not yet']],
  [['yes', 'notYet'], ['Yes', 'Not yet']],
] as const)('a question with %j shows %j', (keys, labels) => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ buttons: [...keys] })]} now={now} />);

  for (const label of labels) expect(screen.getByRole('button', { name: label })).toBeTruthy();
});

test('Commit it answers its own question by id', async () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[ask(), question({ id: 'q-7', openedAt: new Date(now.getTime() - 9 * 60_000).toISOString() })]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Commit it' }));

  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0]).toEqual({ url: ANSWER_ASK, body: { id: 'q-7', key: 'commit' } });
});

test('Reply… turns into a one-line box whose Send posts the words as typed', async () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  const box = screen.getByRole('textbox', { name: 'Reply' }) as HTMLInputElement;
  expect(box.tagName).toBe('INPUT');
  expect(box.maxLength).toBe(500);
  const send = screen.getByRole('button', { name: 'Send' }) as HTMLButtonElement;
  expect(send.disabled).toBe(true);

  fireEvent.change(box, { target: { value: 'Run the e2e tests first, then commit.' } });
  expect(send.disabled).toBe(false);
  fireEvent.click(send);

  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0]).toEqual({ url: ANSWER_ASK, body: { id: 'q-1', reply: 'Run the e2e tests first, then commit.' } });
});

test('Enter in the reply box sends it, and Escape closes it unsent', async () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.keyDown(screen.getByRole('textbox', { name: 'Reply' }), { key: 'Escape' });
  expect(screen.queryByRole('textbox', { name: 'Reply' })).toBeNull();
  expect(calls).toHaveLength(0);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  const box = screen.getByRole('textbox', { name: 'Reply' });
  fireEvent.change(box, { target: { value: 'Not yet' } });
  fireEvent.submit(box.closest('form')!);

  await waitFor(() => expect(calls).toHaveLength(1));
  expect(calls[0].body).toEqual({ id: 'q-1', reply: 'Not yet' });
});

test('a reply of only spaces can’t be sent', () => {
  stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.change(screen.getByRole('textbox', { name: 'Reply' }), { target: { value: '   ' } });

  expect((screen.getByRole('button', { name: 'Send' }) as HTMLButtonElement).disabled).toBe(true);
});

test('Send waits for the card to arm, like the buttons', async () => {
  stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.change(screen.getByRole('textbox', { name: 'Reply' }), { target: { value: 'Yes' } });
  const send = screen.getByRole('button', { name: 'Send' }) as HTMLButtonElement;

  expect(send.disabled).toBe(true);
  await waitFor(() => expect(send.disabled).toBe(false));
});

test('E6: a timed-out question says Answer in the session, with no buttons and no Reply…', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ state: 'timedOut', buttons: [] })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Your turn' });
  expect(within(card).getByText('Answer in the session')).toBeTruthy();
  expect(within(card).getByText('Shall I commit it?')).toBeTruthy();
  expect(within(card).queryAllByRole('button')).toHaveLength(0);
  expect(within(card).queryByRole('textbox')).toBeNull();
});

test('a refused reply says what happened and takes the box away', async () => {
  stubFetch(409, { state: 'released' });
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.change(screen.getByRole('textbox', { name: 'Reply' }), { target: { value: 'Yes' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));

  expect(await screen.findByText('Answered in the session.')).toBeTruthy();
  expect(screen.queryByRole('textbox', { name: 'Reply' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Commit it' })).toBeNull();
});

test('a reply that can’t reach Wren keeps its words, says so, and can be sent again', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('Failed to fetch'))));
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question()]} now={now} />);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.change(screen.getByRole('textbox', { name: 'Reply' }), { target: { value: 'Yes, and push.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));

  expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'Couldn’t reach Wren. Try again.');
  expect((screen.getByRole('textbox', { name: 'Reply' }) as HTMLInputElement).value).toBe('Yes, and push.');
  expect((screen.getByRole('button', { name: 'Send' }) as HTMLButtonElement).disabled).toBe(false);
});

test('a tap on a card that has moved since it armed is not sent', async () => {
  const calls = stubFetch(204);
  let top = 100;
  const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(
    () => ({ top, left: 40, bottom: top + 200, right: 640, width: 600, height: 200, x: 40, y: top, toJSON: () => ({}) }) as DOMRect,
  );
  try {
    render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[ask()]} now={now} />);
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

// A layout where the card itself never moves, but its buttons row sits lower while the text above it is open.
function rowDropsWhileOpen() {
  return vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    const at = (top: number, height: number) => ({ top, left: 40, bottom: top + height, right: 640, width: 600, height, x: 40, y: top, toJSON: () => ({}) }) as DOMRect;
    if (this.classList.contains('ops-ask-buttons')) {
      const open = this.closest('.ops-ask')?.querySelector('[data-open]')?.getAttribute('data-open') === 'true';
      return at(open ? 400 : 200, 56);
    }
    return at(100, 300);
  });
}

test('the buttons row moving inside a card that stays put disarms it until it settles', async () => {
  stubFetch(204);
  let rowTop = 200;
  const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    const top = this.classList.contains('ops-ask-buttons') ? rowTop : 100;
    return { top, left: 40, bottom: top + 56, right: 640, width: 600, height: 56, x: 40, y: top, toJSON: () => ({}) } as DOMRect;
  });
  try {
    const card = ask();
    const { rerender } = render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[card]} now={now} />);
    const allow = () => screen.getByRole('button', { name: 'Allow' }) as HTMLButtonElement;
    await waitFor(() => expect(allow().disabled).toBe(false));

    rowTop = 260;
    rerender(<AskStack repo="acme/widgets" armAfterMs={150} asks={[card]} now={new Date(now.getTime() + 1_000)} />);

    expect(allow().disabled).toBe(true);
    await waitFor(() => expect(allow().disabled).toBe(false));
  } finally {
    rect.mockRestore();
  }
});

test('Show less then Commit it at once posts nothing: the row jumped under the finger, and it arms again after the delay', async () => {
  const calls = stubFetch(204);
  const rect = rowDropsWhileOpen();
  try {
    const paragraph = `${'The report is built and every test passes. '.repeat(5)}Shall I commit it?`;
    render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[question({ text: paragraph })]} now={now} />);
    const allow = () => screen.getByRole('button', { name: 'Commit it' }) as HTMLButtonElement;
    await waitFor(() => expect(allow().disabled).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: 'Show all' }));
    await waitFor(() => expect(allow().disabled).toBe(false));

    fireEvent.click(screen.getByRole('button', { name: 'Show less' }));
    fireEvent.click(allow());

    expect(calls).toHaveLength(0);
    await waitFor(() => expect(allow().disabled).toBe(false));
    fireEvent.click(allow());
    await waitFor(() => expect(calls).toHaveLength(1));
  } finally {
    rect.mockRestore();
  }
});

test('a tap on Reply… then Commit it before the card arms again posts nothing; after the delay it works', async () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={150} asks={[question()]} now={now} />);
  const commit = () => screen.getByRole('button', { name: 'Commit it' }) as HTMLButtonElement;
  await waitFor(() => expect(commit().disabled).toBe(false));

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  fireEvent.click(commit());

  expect(calls).toHaveLength(0);
  await waitFor(() => expect(commit().disabled).toBe(false));
  fireEvent.click(commit());
  await waitFor(() => expect(calls).toEqual([{ url: ANSWER_ASK, body: { id: 'q-1', key: 'commit' } }]));
});

test('while replying, Reply…’s slot holds Cancel, so nothing in the row moves; Cancel closes the box as Escape does', () => {
  const calls = stubFetch(204);
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[question({ buttons: ['merge', 'notYet'] })]} now={now} />);
  const row = () => [...screen.getByRole('article').querySelectorAll<HTMLButtonElement>('.ops-ask-buttons > .ops-ask-button')].map((button) => button.textContent);

  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  expect(row()).toEqual(['Merge', 'Not yet', 'Cancel']);
  fireEvent.change(screen.getByRole('textbox', { name: 'Reply' }), { target: { value: 'half typed' } });

  fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

  expect(screen.queryByRole('textbox', { name: 'Reply' })).toBeNull();
  expect(row()).toEqual(['Merge', 'Not yet', 'Reply…']);
  expect(calls).toHaveLength(0);
  fireEvent.click(screen.getByRole('button', { name: 'Reply…' }));
  expect((screen.getByRole('textbox', { name: 'Reply' }) as HTMLInputElement).value).toBe('');
});
