import { afterEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { AskStack } from './OpsAsks';
import { OpsView } from './OpsBoard';
import type { AskView } from './opsApi';
import type { Board, SessionView } from './sessionBoard';

/*
 * AskUserQuestion on Ops (#52): Claude's question shown as a question, with its options as text and "Answer in the
 * session" where buttons would be; never the tool's input as JSON, and never Allow, Deny or Open to allow.
 */

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

const now = new Date(Date.UTC(2026, 11, 9, 18, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const QUESTION = 'Report placement\nThe low-stock report can go on the dashboard as its own panel, or as a column on the inventory table. Which should it be?';

function asked(fields: Partial<AskView> = {}): AskView {
  return {
    id: 'ask-q',
    sessionId: 's-1',
    branch: 'issue-52',
    kind: 'permission',
    tool: 'AskUserQuestion',
    text: QUESTION,
    buttons: [],
    openedAt: minutesAgo(2),
    state: 'open',
    prompt: 'Build the low-stock report',
    message: null,
    options: ['Own panel', 'Table column', 'Both'],
    more: '+1 more question',
    ...fields,
  };
}

function session(fields: Partial<SessionView> & Pick<SessionView, 'id'>): SessionView {
  return {
    branch: 'issue-52',
    issue: 52,
    state: 'needsYou',
    stateSince: now.toISOString(),
    lastEventAt: now.toISOString(),
    lastKnown: false,
    lastPrompt: 'Build the low-stock report',
    lastMessage: null,
    request: { tool: 'AskUserQuestion', detail: QUESTION },
    tasks: null,
    subagents: 0,
    ...fields,
  };
}

function boardOf(asks: AskView[]): Board {
  return { repos: [{ repo: 'acme/widgets', sessions: [session({ id: 's-1' })], asks }], failures: [], source: { status: 'ok', since: null } };
}

const NO_ANSWER_BUTTONS = /^(Allow|Deny|Open to allow)$/;

// Whatever a card shows for the question: its words, folded or whole, its options as text, and how many more.
function expectQuestion(scope: HTMLElement, open: 'true' | 'false') {
  const words = scope.querySelector('.ops-asked-text')!;
  expect(words.textContent).toBe(QUESTION);
  expect(words.getAttribute('data-open')).toBe(open);
  expect(within(scope).getByRole('list', { name: 'Options' }).textContent).toBe('Own panelTable columnBoth');
  expect(within(scope).queryAllByRole('button', { name: 'Own panel' })).toHaveLength(0);
  expect(within(scope).getByText('+1 more question')).toBeTruthy();
  expect(within(scope).getByText('Answer in the session')).toBeTruthy();
  expect(within(scope).queryAllByRole('button', { name: NO_ANSWER_BUTTONS })).toHaveLength(0);
  expect(scope.textContent).not.toContain('{');
}

test('10: a stack card shows its label, the question folded to two lines, its options as text and “Answer in the session”, with no answer buttons', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[asked()]} now={now} />);

  const card = screen.getByRole('article', { name: 'Needs you' });
  expectQuestion(card, 'false');
  expect(card.textContent).not.toContain('AskUserQuestion');
});

test('10: away from Ops, a long question opens in place with Show all', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[asked()]} now={now} />);

  const card = screen.getByRole('article', { name: 'Needs you' });
  fireEvent.click(within(card).getByRole('button', { name: 'Show all' }));

  expect(card.querySelector('.ops-asked-text')!.getAttribute('data-open')).toBe('true');
});

test('10: a question with one line, no options and no more still says to answer in the session', () => {
  render(<AskStack repo="acme/widgets" armAfterMs={0} asks={[asked({ text: 'Claude has a question', options: [], more: null })]} now={now} />);

  const card = screen.getByRole('article', { name: 'Needs you' });
  expect(card.querySelector('.ops-asked-text')!.textContent).toBe('Claude has a question');
  expect(within(card).queryByRole('list', { name: 'Options' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'Show all' })).toBeNull();
  expect(within(card).getByText('Answer in the session')).toBeTruthy();
});

test('11: the pop-up shows the same, folded, titled for the session’s prompt', () => {
  vi.useFakeTimers();
  const view = (board: Board) => <OpsView board={board} now={now} layout="strip" repo={null} armAfterMs={0} />;
  const { rerender } = render(view(boardOf([])));

  act(() => rerender(view(boardOf([asked()]))));

  const popup = screen.getByRole('complementary', { name: 'New ask' });
  expectQuestion(popup, 'false');
  expect(within(popup).getByText('Re: Build the low-stock report')).toBeTruthy();
});

test('11: the open card shows the whole question, its options and “Answer in the session”, with no reply box', () => {
  render(<OpsView board={boardOf([asked()])} now={now} layout="strip" repo={null} armAfterMs={0} />);

  fireEvent.click(screen.getByRole('article', { name: 'Needs you' }));

  const card = screen.getByRole('dialog');
  expectQuestion(card, 'true');
  expect(within(card).getByRole('heading', { name: 'Re: Build the low-stock report' })).toBeTruthy();
  expect(within(card).queryByRole('textbox')).toBeNull();
});

for (const layout of ['normal', 'strip'] as const) {
  test(`12: ${layout}: the session card's request block shows the question folded to two lines, never JSON`, () => {
    render(<OpsView board={boardOf([])} now={now} layout={layout} repo={null} />);

    // The Edge's session box, or the board's session row with its detail line.
    const item = document.querySelector<HTMLElement>(layout === 'strip' ? '.edge-session' : '.ops-session')!;
    const block = item.querySelector('.ops-request')!;
    expect(block.textContent).toBe(QUESTION);
    expect(block.getAttribute('data-kind')).toBe('question');
    expect(block.querySelector('.ops-request-words')).not.toBeNull();
    if (layout === 'normal') expect(item.querySelector('.ops-session-detail')!.textContent).toBe('Has a question');
  });
}
