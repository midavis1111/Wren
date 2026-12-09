import { afterEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { ANSWER_ASK, refusedWords, type AskView } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED, type OpsFeeds } from './opsModel';

/*
 * Stacks, the pop-up and the open card (#46, boards 5 and 6), drawn as the Ops page draws them, from boards a test
 * hands in one after another as the stream would.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const now = new Date(Date.UTC(2026, 11, 7, 18, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

function ask(fields: Partial<AskView> = {}): AskView {
  return {
    id: 'ask-1',
    sessionId: 's-1',
    branch: 'issue-46',
    kind: 'permission',
    tool: 'Bash',
    text: 'dotnet test',
    buttons: ['allow', 'deny'],
    openedAt: minutesAgo(5),
    state: 'open',
    prompt: null,
    message: null,
    options: null,
    more: null,
    ...fields,
  };
}

const question = (fields: Partial<AskView> = {}) =>
  ask({ id: 'q-1', sessionId: 's-2', kind: 'question', tool: null, text: 'Shall I commit it?', buttons: ['commit'], openedAt: minutesAgo(2), ...fields });

function session(id: string, state: SessionView['state'] = 'needsYou'): SessionView {
  return {
    id,
    branch: 'issue-46',
    issue: 46,
    state,
    stateSince: now.toISOString(),
    lastEventAt: now.toISOString(),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: null,
    tasks: null,
    subagents: 0,
  };
}

/** A board with one row per repo, each with a session per Ask so its column shows. */
function boardOf(rows: Record<string, AskView[]>): Board {
  return {
    repos: Object.entries(rows).map(([repo, asks]) => ({
      repo,
      sessions: asks.length > 0 ? asks.map((entry) => session(entry.sessionId, entry.kind === 'question' ? 'yourTurn' : 'needsYou')) : [session(`${repo}-s`, 'working')],
      asks,
    })),
    failures: [],
    source: { status: 'ok', since: null },
  };
}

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

function draw(board: Board, feeds: OpsFeeds = NOT_CONNECTED, armAfterMs = 0) {
  const view = (next: Board, nextFeeds = feeds) => <OpsView board={next} now={now} layout="strip" repo={null} feeds={nextFeeds} armAfterMs={armAfterMs} />;
  const result = render(view(board));
  return { ...result, stream: (next: Board, nextFeeds = feeds) => result.rerender(view(next, nextFeeds)) };
}

const openCard = () => screen.getByRole('dialog');
const popup = () => screen.queryByRole('complementary', { name: 'New ask' });

test('a repo with two Asks shows the older in full on top, "1 of 2", and the newer as a slab behind it', () => {
  draw(boardOf({ 'acme/widgets': [question(), ask()] }));

  const column = screen.getByRole('region', { name: 'acme/widgets' });
  const cards = within(column).getAllByRole('article');
  expect(cards).toHaveLength(1);
  expect(cards[0].getAttribute('aria-label')).toBe('Needs you');
  expect(cards[0].querySelector('.ops-ask-age')!.textContent).toMatch(/^1 of 2 · /);
  expect(column.querySelector('.ops-ask-slab')).not.toBeNull();
});

test('E3: tapping the top card opens it over the board with Claude’s whole message; Send posts the reply, and the card closes', async () => {
  const calls = stubFetch(204);
  const message = 'Built the low-stock report.\n\nThe tests pass:\n- unit\n- e2e\n\nShall I commit it?';
  draw(boardOf({ 'acme/widgets': [question({ message, prompt: 'Build the report' })] }));

  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-question')!);

  const card = openCard();
  expect(card.getAttribute('aria-label')).toBe('Your turn in acme/widgets');
  // Item 8: the repo's name without its owner, as the column heads have it.
  expect(card.querySelector('.ops-open-repo')!.textContent).toBe('widgets');
  expect(within(card).getByRole('heading', { name: 'Re: Build the report' })).toBeTruthy();
  expect(within(card).getByLabelText('Claude’s message').textContent).toBe(message);
  expect(within(card).queryByRole('button', { name: /Open session/ })).toBeNull();

  fireEvent.change(within(card).getByRole('textbox', { name: 'Reply' }), { target: { value: 'Run the e2e tests first.' } });
  fireEvent.click(within(card).getByRole('button', { name: 'Send' }));

  await waitFor(() => expect(calls).toEqual([{ url: ANSWER_ASK, body: { id: 'q-1', reply: 'Run the e2e tests first.' } }]));
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
});

test('a permission ask’s open card shows its whole command, its title the tool, and no reply box', () => {
  draw(boardOf({ 'acme/widgets': [ask({ text: 'git push --force-with-lease origin issue-46' })] }));

  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const card = openCard();
  expect(within(card).getByRole('heading', { name: 'Wants to run Bash' })).toBeTruthy();
  expect(within(card).getByLabelText('Claude’s message').textContent).toBe('git push --force-with-lease origin issue-46');
  expect(within(card).queryByRole('textbox')).toBeNull();
  expect(within(card).getAllByRole('button').map((button) => button.textContent).filter((words) => words === 'Allow' || words === 'Deny')).toEqual(['Allow', 'Deny']);
});

test('a tap on a card’s own button answers it, and doesn’t open it', async () => {
  const calls = stubFetch(204);
  draw(boardOf({ 'acme/widgets': [ask()] }));

  fireEvent.click(screen.getByRole('button', { name: 'Allow' }));

  await waitFor(() => expect(calls).toHaveLength(1));
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('X and Esc each close the open card, back to the board', () => {
  draw(boardOf({ 'acme/widgets': [ask()] }));

  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Close the card' }));
  expect(screen.queryByRole('dialog')).toBeNull();

  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  fireEvent.keyDown(window, { key: 'Escape' });
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('E4: an Ask that leaves the board while its card is open (answered in the session, timed out, or answered in another window): the card stays, says it is no longer waiting, and its buttons, reply and Send stop', () => {
  const first = question({ id: 'q-1', openedAt: minutesAgo(5) });
  const second = ask({ id: 'a-2', sessionId: 's-3', openedAt: minutesAgo(1) });
  const { stream } = draw(boardOf({ 'acme/widgets': [first, second] }));
  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }));
  fireEvent.change(within(openCard()).getByRole('textbox', { name: 'Reply' }), { target: { value: 'Yes' } });

  stream(boardOf({ 'acme/widgets': [second] }));

  const card = openCard();
  expect(within(card).getByRole('status').textContent).toBe('No longer waiting here.');
  expect((within(card).getByRole('button', { name: 'Commit it' }) as HTMLButtonElement).disabled).toBe(true);
  expect((within(card).getByRole('button', { name: 'Send' }) as HTMLButtonElement).disabled).toBe(true);
  expect((within(card).getByRole('textbox', { name: 'Reply' }) as HTMLInputElement).disabled).toBe(true);
  // Next on the stack still works.
  fireEvent.click(within(card).getByRole('button', { name: /Wants to run Bash/ }));
  expect(within(openCard()).getByRole('heading', { name: 'Wants to run Bash' })).toBeTruthy();
  expect(within(openCard()).queryByRole('status')).toBeNull();
});

test.each([
  ['timedOut', 'Timed out. Answer in the session.'],
  ['answered', 'Already answered.'],
] as const)('E4: an open card whose Ask goes %s says "%s"', (state, words) => {
  const { stream } = draw(boardOf({ 'acme/widgets': [question()] }));
  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }));

  stream(boardOf({ 'acme/widgets': [question({ state, buttons: state === 'timedOut' ? [] : ['commit'] })] }));

  expect(within(openCard()).getByRole('status').textContent).toBe(words);
});

test('E4: an answer refused by the server (409) shows its words on the open card, and the card stays', async () => {
  stubFetch(409, { state: 'answered' });
  draw(boardOf({ 'acme/widgets': [ask()] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  fireEvent.click(within(openCard()).getByRole('button', { name: 'Allow' }));

  expect(await within(openCard()).findByText('Already answered.')).toBeTruthy();
  expect((within(openCard()).getByRole('button', { name: 'Allow' }) as HTMLButtonElement).disabled).toBe(true);
});

test('E11: Next on the stack opens that Ask in place; Moving lists the repo’s runs as its column does', () => {
  const feeds: OpsFeeds = {
    ...NOT_CONNECTED,
    github: {
      status: 'fresh',
      since: now.toISOString(),
      readAt: now.toISOString(),
      problem: null,
      data: {
        'acme/widgets': {
          runs: [{ workflow: 'ci.yml', branch: 'issue-46', status: 'running', step: { name: 'Run tests', number: 3, total: 5 }, startedAt: minutesAgo(2), usualSeconds: null, ranSeconds: null, failure: null }],
          passed: null,
        },
      },
    },
  };
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1', openedAt: minutesAgo(5) }), question({ id: 'q-2', prompt: 'Build the report', buttons: ['merge', 'notYet'] })] }), feeds);
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const side = within(openCard()).getByRole('complementary', { name: 'Also in this repo' });
  const line = side.querySelector('.edge-line')!;
  expect(line.getAttribute('data-state')).toBe('running');
  expect(line.querySelector('.edge-line-name')!.textContent).toBe('ci.yml');
  expect(line.querySelector('.edge-line-kind')!.textContent).toBe('Action');
  expect(line.querySelector('.edge-line-word')!.textContent).toBe('Running');
  expect(line.querySelector('.edge-line-time')!.textContent).toBe('2 min');
  fireEvent.click(within(side).getByRole('button', { name: /Wants to merge/ }));

  expect(within(openCard()).getByRole('heading', { name: 'Re: Build the report' })).toBeTruthy();
  // The next for the second is round to the first.
  expect(within(openCard()).getByRole('button', { name: /Wants to run Bash/ })).toBeTruthy();
});

test('E11: with nothing else on the stack and nothing running, it says so', () => {
  draw(boardOf({ 'acme/widgets': [ask()] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  expect(within(openCard()).getByText('Nothing else waiting.')).toBeTruthy();
  expect(within(openCard()).getByText('Nothing moving.')).toBeTruthy();
});

// E9: the pop-up's rules.
test('E9: no pop-up for the Asks already on the page’s first board', () => {
  draw(boardOf({ 'acme/widgets': [ask()] }));

  expect(popup()).toBeNull();
});

test('E9: a new Ask pops up, its column amber, and is gone after 8 seconds, still on its stack', () => {
  vi.useFakeTimers();
  const { stream } = draw(boardOf({ 'acme/widgets': [], 'acme/other': [] }));

  stream(boardOf({ 'acme/widgets': [question({ prompt: 'Build the report' })], 'acme/other': [] }));

  const shown = popup()!;
  expect(within(shown).getByText('NEW')).toBeTruthy();
  expect(within(shown).getByText('widgets · just now')).toBeTruthy();
  expect(within(shown).getByText('Re: Build the report')).toBeTruthy();
  expect(within(shown).getByText('Goes away in 8 sec; it stays on the widgets stack')).toBeTruthy();
  expect(screen.getByRole('region', { name: 'acme/widgets' }).getAttribute('data-popup')).toBe('true');
  expect(screen.getByRole('region', { name: 'acme/other' }).getAttribute('data-popup')).toBeNull();

  act(() => vi.advanceTimersByTime(7_900));
  expect(popup()).not.toBeNull();
  act(() => vi.advanceTimersByTime(200));

  expect(popup()).toBeNull();
  expect(within(screen.getByRole('region', { name: 'acme/widgets' })).getByRole('article', { name: 'Your turn' })).toBeTruthy();
  expect(screen.getByRole('region', { name: 'acme/widgets' }).getAttribute('data-popup')).toBeNull();
});

test('E9: a newer pop-up replaces the older, with its own 8 seconds', () => {
  vi.useFakeTimers();
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  const first = ask({ id: 'a-1', openedAt: minutesAgo(1) });
  stream(boardOf({ 'acme/widgets': [first] }));
  act(() => vi.advanceTimersByTime(5_000));

  stream(boardOf({ 'acme/widgets': [first, question({ id: 'q-2', openedAt: now.toISOString(), buttons: ['merge', 'notYet'] })] }));

  expect(within(popup()!).getByText('Wants to merge')).toBeTruthy();
  act(() => vi.advanceTimersByTime(5_000));
  expect(popup()).not.toBeNull();
  act(() => vi.advanceTimersByTime(3_100));
  expect(popup()).toBeNull();
});

test('E9: X closes the pop-up early, and it closes when its Ask stops being open', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Close the pop-up' }));
  expect(popup()).toBeNull();

  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' }), ask({ id: 'a-2', sessionId: 's-3', openedAt: now.toISOString() })] }));
  expect(popup()).not.toBeNull();
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  expect(popup()).toBeNull();
});

test('E9: a tap on the pop-up’s body opens its open card, and the pop-up goes', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [question({ message: 'All done.\n\nShall I commit it?' })] }));

  fireEvent.click(within(popup()!).getByRole('button', { name: /^Open (?!to allow)/ }));

  expect(popup()).toBeNull();
  expect(within(openCard()).getByLabelText('Claude’s message').textContent).toBe('All done.\n\nShall I commit it?');
});

test('E9: no pop-up while an open card is up, nor for that Ask once it closes', () => {
  const first = ask({ id: 'a-1' });
  const { stream } = draw(boardOf({ 'acme/widgets': [first] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  stream(boardOf({ 'acme/widgets': [first, question({ id: 'q-2', openedAt: now.toISOString() })] }));
  expect(popup()).toBeNull();
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Close the card' }));

  expect(popup()).toBeNull();
});

test('E2: a pop-up’s button answers its own Ask by id and key, and the pop-up goes', async () => {
  const calls = stubFetch(204);
  const { stream } = draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' }), question({ id: 'q-9', openedAt: now.toISOString() })] }));

  fireEvent.click(within(popup()!).getByRole('button', { name: 'Commit it' }));

  await waitFor(() => expect(calls).toEqual([{ url: ANSWER_ASK, body: { id: 'q-9', key: 'commit' } }]));
  await waitFor(() => expect(popup()).toBeNull());
});

test('closing the pop-up or the open card disarms every stack card for a moment, so a tap on its way lands on nothing', () => {
  vi.useFakeTimers();
  const calls = stubFetch(204);
  const waiting = ask({ id: 'a-1' });
  const { stream } = draw(boardOf({ 'acme/widgets': [], 'acme/other': [waiting] }), NOT_CONNECTED, 1_000);
  const allow = () => within(screen.getByRole('region', { name: 'acme/other' })).getByRole('button', { name: 'Allow' }) as HTMLButtonElement;
  act(() => vi.advanceTimersByTime(1_000));
  expect(allow().disabled).toBe(false);

  stream(boardOf({ 'acme/widgets': [question({ id: 'q-2', openedAt: now.toISOString() })], 'acme/other': [waiting] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Close the pop-up' }));
  expect(allow().disabled).toBe(true);
  act(() => vi.advanceTimersByTime(1_000));
  expect(allow().disabled).toBe(false);

  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }));
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Close the card' }));
  expect(allow().disabled).toBe(true);
  fireEvent.click(allow());
  expect(calls).toEqual([]);
});

test('a pop-up answer refused as its Ask leaves the board stays up with the refusal words', async () => {
  stubFetch(409, { state: 'released' });
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));

  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));
  stream(boardOf({ 'acme/widgets': [] }));

  expect(await within(popup()!).findByText(refusedWords('released'))).toBeTruthy();
});

test('a pop-up whose answer couldn’t reach Wren stays past its 8 seconds, to be tried again', async () => {
  vi.useFakeTimers();
  stubFetch(500);
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));

  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(within(popup()!).getByRole('alert').textContent).toBe('Couldn’t reach Wren. Try again.');
  act(() => vi.advanceTimersByTime(9_000));

  expect(popup()).not.toBeNull();
});

test('while an answer is on its way, Next on the stack waits, so its result lands on its own Ask', () => {
  vi.stubGlobal('fetch', vi.fn(() => new Promise(() => {})));
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' }), question({ id: 'q-2' })] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  fireEvent.click(within(openCard()).getByRole('button', { name: 'Allow' }));

  const next = within(openCard()).getByRole('complementary', { name: 'Also in this repo' }).querySelector('button')!;
  expect(next.disabled).toBe(true);
});

test('a card’s first button is the filled one', () => {
  draw(boardOf({ 'acme/widgets': [question({ buttons: ['merge', 'notYet'] })] }));

  const buttons = [...screen.getByRole('article', { name: 'Wants to merge' }).querySelectorAll<HTMLButtonElement>('.ops-ask-buttons > .ops-ask-button')];

  expect(buttons.map((button) => [button.dataset.key, button.hasAttribute('data-primary')])).toEqual([
    ['merge', true],
    ['notYet', false],
    ['reply', false],
  ]);
});

test('behind the open card the board is inert, so Tab can’t reach a card that can’t be seen', () => {
  draw(boardOf({ 'acme/widgets': [ask()] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  expect(screen.getByRole('region', { name: 'acme/widgets', hidden: true }).closest('[inert]')).not.toBeNull();
  expect(openCard().closest('[inert]')).toBeNull();
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Close the card' }));

  expect(screen.getByRole('region', { name: 'acme/widgets' }).closest('[inert]')).toBeNull();
});

test('E9: a tap on the pop-up outside its body and buttons does nothing', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));

  fireEvent.click(within(popup()!).getByText('Goes away in 8 sec; it stays on the widgets stack'));

  expect(popup()).not.toBeNull();
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('a newer Ask arriving while a pop-up’s answer is on its way doesn’t replace it; once that answer lands the pop-up goes, and the newer one waits on its stack', async () => {
  let land: (response: Response) => void = () => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((resolve) => (land = resolve))));
  const older = ask({ id: 'a-1' });
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [older] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));

  stream(boardOf({ 'acme/widgets': [older, question({ id: 'q-2', openedAt: now.toISOString() })] }));
  expect(within(popup()!).getByText('Needs you')).toBeTruthy();
  await act(async () => land(new Response(null, { status: 204 })));

  expect(popup()).toBeNull();
});

test('a pop-up whose answer fails after a newer Ask arrived mid-send still shows Couldn’t reach Wren', async () => {
  vi.useFakeTimers();
  let fail: (error: Error) => void = () => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((_, reject) => (fail = reject))));
  const older = ask({ id: 'a-1' });
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [older] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));

  stream(boardOf({ 'acme/widgets': [older, question({ id: 'q-2', openedAt: now.toISOString() })] }));
  expect(within(popup()!).getByText('Needs you')).toBeTruthy();
  await act(async () => {
    fail(new TypeError('Failed to fetch'));
    await vi.advanceTimersByTimeAsync(0);
  });

  expect(within(popup()!).getByText('Needs you')).toBeTruthy();
  expect(within(popup()!).getByRole('alert').textContent).toBe('Couldn’t reach Wren. Try again.');
});

test('a tap on the pop-up’s body while its answer is on its way doesn’t open it, so a failure stays seen', async () => {
  vi.useFakeTimers();
  let fail: (error: Error) => void = () => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((_, reject) => (fail = reject))));
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));

  fireEvent.click(within(popup()!).getByRole('button', { name: /^Open (?!to allow)/ }));
  expect(screen.queryByRole('dialog')).toBeNull();
  await act(async () => {
    fail(new TypeError('Failed to fetch'));
    await vi.advanceTimersByTimeAsync(0);
  });

  expect(within(popup()!).getByRole('alert').textContent).toBe('Couldn’t reach Wren. Try again.');
  // Once the failure shows, a tap on the body is Mike choosing to open it.
  fireEvent.click(within(popup()!).getByRole('button', { name: /^Open (?!to allow)/ }));
  expect(screen.queryByRole('dialog')).not.toBeNull();
});

test('a tap on a stack card while the pop-up’s answer is on its way doesn’t open it, so the pop-up and its failure stay', async () => {
  vi.useFakeTimers();
  let fail: (error: Error) => void = () => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((_, reject) => (fail = reject))));
  const { stream } = draw(boardOf({ 'acme/widgets': [], 'acme/gadgets': [question({ id: 'q-9', sessionId: 's-9' })] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })], 'acme/gadgets': [question({ id: 'q-9', sessionId: 's-9' })] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));

  const column = screen.getByRole('region', { name: 'acme/gadgets' });
  const tapStackCard = () => fireEvent.click(within(column).getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-question')!);
  tapStackCard();
  expect(screen.queryByRole('dialog')).toBeNull();
  await act(async () => {
    fail(new TypeError('Failed to fetch'));
    await vi.advanceTimersByTimeAsync(0);
  });

  expect(within(popup()!).getByRole('alert').textContent).toBe('Couldn’t reach Wren. Try again.');
  // Once the failure shows, the rest of the board isn't held up by it: a tap on a card opens that card.
  tapStackCard();
  expect(screen.queryByRole('dialog')).not.toBeNull();
});

test('an open card’s answer that lands after another card was opened leaves that card open', async () => {
  let land: (response: Response) => void = () => {};
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((resolve) => (land = resolve))));
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })], 'acme/other': [question({ id: 'q-2' })] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Allow' }));
  fireEvent.click(within(openCard()).getByRole('button', { name: 'Close the card' }));

  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }));
  await act(async () => land(new Response(null, { status: 204 })));

  expect(openCard().getAttribute('aria-label')).toBe('Your turn in acme/other');
});

test('a pop-up whose answer couldn’t go closes once its Ask is settled elsewhere', async () => {
  vi.useFakeTimers();
  stubFetch(500);
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(within(popup()!).getByRole('alert')).toBeTruthy();

  stream(boardOf({ 'acme/widgets': [] }));

  expect(popup()).toBeNull();
});

test('a refused pop-up goes once its words have been up 6 seconds', async () => {
  vi.useFakeTimers();
  stubFetch(409, { state: 'released' });
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })] }));
  fireEvent.click(within(popup()!).getByRole('button', { name: 'Deny' }));
  stream(boardOf({ 'acme/widgets': [] }));
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(within(popup()!).getByText(refusedWords('released'))).toBeTruthy();

  act(() => vi.advanceTimersByTime(5_900));
  expect(popup()).not.toBeNull();
  act(() => vi.advanceTimersByTime(200));

  expect(popup()).toBeNull();
});

test('after Next on the stack, Esc closes the card it now shows', () => {
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' }), question({ id: 'q-2' })] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  fireEvent.click(within(openCard()).getByRole('complementary', { name: 'Also in this repo' }).querySelector('button')!);
  expect(openCard().getAttribute('aria-label')).toBe('Your turn in acme/widgets');

  fireEvent.keyDown(window, { key: 'Escape' });

  expect(screen.queryByRole('dialog')).toBeNull();
});

test('Esc pressed in something else over the open card, such as the Jump dialog, leaves the card open', () => {
  draw(boardOf({ 'acme/widgets': [ask()] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  const elsewhere = document.createElement('input');
  document.body.appendChild(elsewhere);

  fireEvent.keyDown(elsewhere, { key: 'Escape' });

  expect(screen.queryByRole('dialog')).not.toBeNull();
  elsewhere.remove();
});

test('after Next on the stack, focus goes back to the card’s Close button', () => {
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' }), question({ id: 'q-2' })] }));
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));
  const next = within(openCard()).getByRole('complementary', { name: 'Also in this repo' }).querySelector('button')!;
  next.focus();

  fireEvent.click(next);

  expect(document.activeElement).toBe(within(openCard()).getByRole('button', { name: 'Close the card' }));
});

// The pop-up quotes three lines at most, and whether a command fits there can't be known for sure, so no permission
// ask is allowed from it: Allow's place holds Open to allow (item 5), which opens the open card with the whole command.
const CUT_OFF = 'git push --force-with-lease origin issue-46 && rm -rf ./artifacts/test-results ./artifacts/coverage ./artifacts/logs && dotnet test Wren.slnx --no-build --verbosity normal END';

test('a long permission ask’s pop-up has no Allow: Open to allow opens the open card with the whole command, and Deny stays', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1', text: CUT_OFF })] }));

  const shown = popup()!;
  expect(within(shown).queryByRole('button', { name: 'Allow' })).toBeNull();
  expect([...shown.querySelectorAll<HTMLButtonElement>('.ops-ask-buttons > button')].map((button) => button.textContent)).toEqual(['Open to allow', 'Deny']);
  fireEvent.click(within(shown).getByRole('button', { name: 'Open to allow' }));

  expect(popup()).toBeNull();
  expect(within(openCard()).getByLabelText('Claude’s message').textContent).toBe(CUT_OFF);
  expect(within(openCard()).getByRole('button', { name: 'Allow' })).toBeTruthy();
});

test('no permission ask’s pop-up offers Allow, however short, wrapped or spaced its command: Open to allow and Deny', () => {
  const texts = [
    'git status',
    'cd src\ndotnet build\ndotnet test\nrm -rf bin',
    'a\t'.repeat(20),
    `${'漢'.repeat(40)}\n${'漢'.repeat(40)}`,
    'rm -rf a rm -rf b rm -rf c rm -rf d',
  ];
  texts.forEach((text, index) => {
    const { stream, unmount } = draw(boardOf({ 'acme/widgets': [] }));
    stream(boardOf({ 'acme/widgets': [ask({ id: `a-${index}`, text })] }));

    expect([...popup()!.querySelectorAll<HTMLButtonElement>('.ops-ask-buttons > button')].map((button) => button.textContent)).toEqual(['Open to allow', 'Deny']);
    unmount();
  });
});

test('a long question’s pop-up keeps its own buttons', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [question({ id: 'q-1', text: `${'The report is built and every test passes. '.repeat(5)}Shall I commit it?` })] }));

  expect(within(popup()!).getByRole('button', { name: 'Commit it' })).toBeTruthy();
  expect(within(popup()!).queryByRole('button', { name: 'Open to allow' })).toBeNull();
});

test('E11: two queued runs of one workflow on one branch both show under Moving, each its own line', () => {
  const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
  const queued = (url: string) => ({ workflow: 'ci.yml', branch: 'issue-46', status: 'queued' as const, step: null, startedAt: minutesAgo(1), usualSeconds: null, ranSeconds: null, failure: null, url });
  const feeds: OpsFeeds = {
    ...NOT_CONNECTED,
    github: {
      status: 'fresh',
      since: now.toISOString(),
      readAt: now.toISOString(),
      problem: null,
      data: { 'acme/widgets': { runs: [queued('https://github.com/acme/widgets/actions/runs/1'), queued('https://github.com/acme/widgets/actions/runs/2')], passed: null } },
    },
  };
  draw(boardOf({ 'acme/widgets': [ask()] }), feeds);
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const side = within(openCard()).getByRole('complementary', { name: 'Also in this repo' });
  expect([...side.querySelectorAll('.edge-line[data-state="queued"] .edge-line-name')].map((name) => name.textContent)).toEqual(['ci.yml', 'ci.yml']);
  expect(errors.mock.calls.filter(([message]) => String(message).includes('same key'))).toEqual([]);
  errors.mockRestore();
});

// Moving leaves out what has finished: a run that passed a few minutes ago is on the column, not under Moving.
test('Moving leaves out a run that passed, and says nothing is moving', () => {
  const feeds: OpsFeeds = {
    ...NOT_CONNECTED,
    github: {
      status: 'fresh',
      since: now.toISOString(),
      readAt: now.toISOString(),
      problem: null,
      data: { 'acme/widgets': { runs: [], passed: null, finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: minutesAgo(3), headSha: 'abc' }] } },
    },
  };
  draw(boardOf({ 'acme/widgets': [ask()] }), feeds);
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const side = within(openCard()).getByRole('complementary', { name: 'Also in this repo' });
  expect(side.querySelector('.edge-line')).toBeNull();
  expect(within(side).getByText('Nothing moving.')).toBeTruthy();
});

// Item 9: Moving is the column's own run lines, in the column's order: failed, waiting, running, queued.
test('Moving lists the repo’s lines in the column’s order, failed and waiting with Open', () => {
  const run = (workflow: string, status: 'queued' | 'running' | 'failed', url: string) => ({
    workflow,
    branch: 'issue-46',
    status,
    step: null,
    startedAt: minutesAgo(3),
    usualSeconds: null,
    ranSeconds: status === 'failed' ? 120 : null,
    failure: null,
    url,
  });
  const feeds: OpsFeeds = {
    ...NOT_CONNECTED,
    github: {
      status: 'fresh',
      since: now.toISOString(),
      readAt: now.toISOString(),
      problem: null,
      data: {
        'acme/widgets': {
          runs: [run('e2e.yml', 'queued', 'https://github.com/r/1'), run('ci.yml', 'running', 'https://github.com/r/2'), run('lint.yml', 'failed', 'https://github.com/r/3')],
          passed: null,
        },
      },
    },
  };
  draw(boardOf({ 'acme/widgets': [ask()] }), feeds);
  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const side = within(openCard()).getByRole('complementary', { name: 'Also in this repo' });
  const lines = [...side.querySelectorAll('.edge-line')];
  expect(lines.map((line) => line.getAttribute('data-state'))).toEqual(['failed', 'running', 'queued']);
  expect(within(lines[0] as HTMLElement).getByRole('link', { name: 'Open lint.yml' }).getAttribute('href')).toBe('https://github.com/r/3');
  expect(side.querySelector('.ops-open-move')).toBeNull();
});

// Item 8: the owner only when two watched repos share a name.
test('the pop-up and the open card keep the owner when two repos share a name', () => {
  const { stream } = draw(boardOf({ 'acme/widgets': [], 'other/widgets': [] }));
  stream(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })], 'other/widgets': [] }));

  expect(within(popup()!).getByText('acme/widgets · just now')).toBeTruthy();
  expect(within(popup()!).getByText('Goes away in 8 sec; it stays on the acme/widgets stack')).toBeTruthy();
});

// Item 6: on the stack, Allow shows only beside a command shown whole, measured at the card's width.
function commandOverflows(overflows: boolean) {
  const scroll = vi.spyOn(HTMLElement.prototype, 'scrollHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.classList.contains('ops-ask-text') && overflows ? 200 : 63;
  });
  const client = vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockImplementation(() => 63);
  return () => {
    scroll.mockRestore();
    client.mockRestore();
  };
}

test('a stack card whose command fits in three lines shows it whole with Allow and Deny, and no Show all', () => {
  const restore = commandOverflows(false);
  try {
    draw(boardOf({ 'acme/widgets': [ask({ text: CUT_OFF })] }));
    const card = screen.getByRole('article', { name: 'Needs you' });

    expect([...card.querySelectorAll('.ops-ask-buttons > button')].map((button) => button.textContent)).toEqual(['Allow', 'Deny']);
    expect(within(card).queryByRole('button', { name: 'Show all' })).toBeNull();
  } finally {
    restore();
  }
});

test('a stack card whose command doesn’t fit shows three lines, Open to allow (filled) and Deny, no Allow and no Show all; Open to allow opens it whole', () => {
  const restore = commandOverflows(true);
  try {
    draw(boardOf({ 'acme/widgets': [ask({ text: CUT_OFF })] }));
    const card = screen.getByRole('article', { name: 'Needs you' });

    const buttons = [...card.querySelectorAll<HTMLButtonElement>('.ops-ask-buttons > button')];
    expect(buttons.map((button) => button.textContent)).toEqual(['Open to allow', 'Deny']);
    expect(buttons[0].hasAttribute('data-primary')).toBe(true);
    expect(card.querySelector('.ops-ask-text')!.getAttribute('data-open')).toBe('false');
    expect(within(card).queryByRole('button', { name: 'Show all' })).toBeNull();

    fireEvent.click(buttons[0]);
    expect(within(openCard()).getByLabelText('Claude’s message').textContent).toBe(CUT_OFF);
    expect(within(openCard()).getByRole('button', { name: 'Allow' })).toBeTruthy();
  } finally {
    restore();
  }
});

// Item 7: one name for a tool ask on every surface.
test('a stack card names a command tool “Wants to run”, any other tool “Wants to use”', () => {
  draw(boardOf({ 'acme/widgets': [ask({ id: 'a-1' })], 'acme/other': [ask({ id: 'a-2', sessionId: 's-9', tool: 'Edit', text: 'src/app.ts' })] }));

  expect(within(screen.getByRole('region', { name: 'acme/widgets' })).getByText('Wants to run Bash')).toBeTruthy();
  expect(within(screen.getByRole('region', { name: 'acme/other' })).getByText('Wants to use Edit')).toBeTruthy();
});
