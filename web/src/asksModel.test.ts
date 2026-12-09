import { expect, test } from 'vitest';
import { askLabel, askTitle, movingFor, nextOnStack, openAskCount, stackOf } from './asksModel';
import type { AskView, WalkView } from './opsApi';
import type { Board, SessionView } from './sessionBoard';
import { NOT_CONNECTED, type ActionsRun, type OpsFeeds, type PipelineRun } from './opsModel';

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

test('the title is Re: the prompt; with no prompt, the branch; on a permission ask, Wants to run its tool', () => {
  expect(askTitle(question({ prompt: 'Fix the low-stock report' }))).toBe('Re: Fix the low-stock report');
  expect(askTitle(question({ prompt: null, branch: 'issue-46' }))).toBe('issue-46');
  expect(askTitle(question({ prompt: null, branch: '' }))).toBe('detached');
  expect(askTitle(ask({ tool: 'PowerShell', prompt: 'Run it' }))).toBe('Wants to run PowerShell');
  expect(askTitle(ask({ tool: null }))).toBe('Wants to run a tool');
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

// E11: Moving.
function feeds(runs: ActionsRun[], pipelines: PipelineRun[]): OpsFeeds {
  const fresh = { status: 'fresh' as const, since: now.toISOString(), readAt: now.toISOString(), problem: null };
  return {
    ...NOT_CONNECTED,
    github: { ...fresh, data: { 'acme/one': { runs, passed: null } } },
    aws: { ...fresh, data: { 'acme/one': { pipelines } } },
  };
}

const run = (fields: Partial<ActionsRun>): ActionsRun => ({
  workflow: 'ci.yml',
  branch: 'issue-46',
  status: 'running',
  step: null,
  startedAt: minutesAgo(3),
  usualSeconds: null,
  ranSeconds: null,
  failure: null,
  ...fields,
});

const pipeline = (fields: Partial<PipelineRun>): PipelineRun => ({
  name: 'one-deploy-main',
  status: 'running',
  title: null,
  commit: null,
  startedAt: minutesAgo(4),
  stageNumber: 2,
  stages: [
    { name: 'Source', state: 'done', seconds: 10 },
    { name: 'Build', state: 'running', seconds: 60 },
    { name: 'Deploy', state: 'notReached', seconds: null },
  ],
  ...fields,
});

test('Moving lists the repo’s Actions runs and its live pipelines, one line each', () => {
  const lines = movingFor(
    feeds(
      [run({ step: { name: 'Run tests', number: 3, total: 5 } }), run({ workflow: 'e2e.yml', status: 'queued' }), run({ workflow: 'lint.yml', status: 'failed', step: { name: 'Lint', number: 2, total: 2 } })],
      [
        pipeline({}),
        pipeline({ name: 'one-deploy-prod', status: 'waiting', stageNumber: 3 }),
        pipeline({ name: 'one-deploy-old', status: 'succeeded' }),
        pipeline({ name: 'one-deploy-test', status: 'failed', failedStage: 'Build' }),
      ],
    ),
    'acme/one',
  );

  expect(lines).toEqual([
    { kind: 'run', state: 'running', name: 'ci.yml', words: 'issue-46 · Running: Run tests' },
    { kind: 'run', state: 'queued', name: 'e2e.yml', words: 'issue-46 · Queued' },
    { kind: 'run', state: 'failed', name: 'lint.yml', words: 'issue-46 · Failed at Lint' },
    { kind: 'pipeline', state: 'running', name: 'one-deploy-main', words: 'Deploying: Build, 2 of 3' },
    { kind: 'pipeline', state: 'waiting', name: 'one-deploy-prod', words: 'Waiting on approval' },
    { kind: 'pipeline', state: 'failed', name: 'one-deploy-test', words: 'Failed at Build' },
  ]);
});

test('Moving is empty when nothing runs, or a source isn’t connected', () => {
  expect(movingFor(feeds([], [pipeline({ status: 'succeeded' })]), 'acme/one')).toEqual([]);
  expect(movingFor(NOT_CONNECTED, 'acme/one')).toEqual([]);
  expect(movingFor(feeds([run({})], []), 'acme/other')).toEqual([]);
});

test('Moving lists the repo’s walks that aren’t signed off, deciding as waiting; none for a repo that isn’t watched', () => {
  const walk = (stage: WalkView['stage'], phase: string): WalkView => ({
    issue: 49,
    phase,
    round: 2,
    stage,
    counts: { pass: 9, fix: 2, fail: 1, decide: 1 },
    decisions: [],
    shots: { done: 4, of: 13 },
    at: minutesAgo(1),
  });

  const walks = [walk('walking', 'Edge layout'), walk('decide', 'Walk line'), walk('signed-off', 'Rail')];
  const lines = movingFor(feeds([], []), 'acme/one', walks);

  expect(lines).toEqual([
    { kind: 'walk', state: 'running', name: 'Walk · Edge layout · R2', words: 'Taking shots, 4 of 13 shots' },
    { kind: 'walk', state: 'waiting', name: 'Walk · Walk line · R2', words: 'You decide' },
  ]);
  expect(movingFor(NOT_CONNECTED, 'acme/one', walks)).toEqual([]);
});
