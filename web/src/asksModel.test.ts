import { expect, test } from 'vitest';
import { askLabel, askTitle, nextOnStack, openAskCount, stackOf, toolWords } from './asksModel';
import type { AskView } from './opsApi';
import type { Board, SessionView } from './sessionBoard';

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
    openedAt: minutesAgo(2),
    state: 'open',
    prompt: null,
    message: null,
    options: null,
    more: null,
    ...fields,
  };
}

const question = (fields: Partial<AskView> = {}) => ask({ kind: 'question', tool: null, text: 'Commit it?', buttons: ['commit'], ...fields });

function session(id: string, state: SessionView['state']): SessionView {
  return {
    id,
    branch: 'main',
    issue: null,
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

// E5: stack order.
test('a stack is its open Asks oldest first, then its timed-out questions behind them', () => {
  const newer = ask({ id: 'newer', openedAt: minutesAgo(1) });
  const older = ask({ id: 'older', openedAt: minutesAgo(5) });
  const timedOut = question({ id: 'timed-out', openedAt: minutesAgo(9), state: 'timedOut', buttons: [] });

  expect(stackOf([newer, timedOut, older]).map((entry) => entry.id)).toEqual(['older', 'newer', 'timed-out']);
});

test('the next on the stack is the second oldest open Ask, then round to the first; none when it is alone', () => {
  const first = ask({ id: 'first', openedAt: minutesAgo(5) });
  const second = ask({ id: 'second', openedAt: minutesAgo(3) });
  const third = question({ id: 'third', openedAt: minutesAgo(1) });
  const timedOut = question({ id: 'timed-out', state: 'timedOut', buttons: [] });
  const stack = [third, timedOut, second, first];

  expect(nextOnStack(stack, 'first')?.id).toBe('second');
  expect(nextOnStack(stack, 'second')?.id).toBe('third');
  expect(nextOnStack(stack, 'third')?.id).toBe('first');
  expect(nextOnStack([first, timedOut], 'first')).toBeNull();
  // An Ask that has left the board: the stack's top.
  expect(nextOnStack([second, first], 'gone')?.id).toBe('first');
});

// E8: labels.
test.each([
  [question({ buttons: ['merge', 'notYet'] }), 'Wants to merge', 'amber'],
  [question({ buttons: ['push', 'notYet'] }), 'Wants to push', 'amber'],
  [question({ buttons: ['commit'] }), 'Your turn', 'white'],
  [question({ buttons: ['yes', 'notYet'] }), 'Your turn', 'white'],
  [question({ buttons: [], state: 'timedOut' }), 'Your turn', 'white'],
  [ask(), 'Needs you', 'amber'],
] as const)('label of %#: %s in %s', (entry, words, tone) => {
  expect(askLabel(entry)).toEqual({ words, tone });
});

test('the title is Re: the prompt; with no prompt, the branch; on a permission ask, what its tool wants', () => {
  expect(askTitle(question({ prompt: 'Fix the low-stock report' }))).toBe('Re: Fix the low-stock report');
  expect(askTitle(question({ prompt: null, branch: 'issue-46' }))).toBe('issue-46');
  expect(askTitle(question({ prompt: null, branch: '' }))).toBe('detached');
  expect(askTitle(ask({ tool: 'PowerShell', prompt: 'Run it' }))).toBe('Wants to run PowerShell');
  expect(askTitle(ask({ tool: null }))).toBe('Wants to use a tool');
  expect(askTitle(ask({ tool: 'Edit' }))).toBe('Wants to use Edit');
});

// E10: the badge.
test('the badge counts open Asks across every repo: not a timed-out question, not a waiting session with no Ask', () => {
  const board: Board = {
    repos: [
      { repo: 'acme/one', sessions: [session('s-1', 'needsYou'), session('s-2', 'yourTurn')], asks: [ask({ id: 'a' }), question({ id: 'b' }), question({ id: 'c', state: 'timedOut', buttons: [] })] },
      { repo: 'acme/two', sessions: [session('s-3', 'yourTurn')], asks: [ask({ id: 'd' })] },
      { repo: 'acme/three', sessions: [session('s-4', 'needsYou')] },
    ],
    failures: [],
    source: { status: 'ok', since: null },
  };

  expect(openAskCount(board)).toBe(3);
  expect(openAskCount({ ...board, repos: [{ repo: 'acme/three', sessions: [session('s-4', 'needsYou')] }] })).toBe(0);
  expect(openAskCount(null)).toBe(0);
});

// Item 7: one name for a tool ask on every surface.
test('a command tool is “Wants to run”, any other tool “Wants to use”', () => {
  expect(toolWords('Bash')).toBe('Wants to run Bash');
  expect(toolWords('PowerShell')).toBe('Wants to run PowerShell');
  expect(toolWords('Edit')).toBe('Wants to use Edit');
  expect(toolWords('mcp__github__create_issue')).toBe('Wants to use mcp__github__create_issue');
  expect(toolWords(null)).toBe('Wants to use a tool');
});
