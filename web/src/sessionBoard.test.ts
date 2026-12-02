import { expect, test } from 'vitest';
import { sortWaitingFirst, taskProgress, waitingCount, type Board, type SessionState, type SessionView } from './sessionBoard';

const session = (id: string, state: SessionState): SessionView => ({
  id,
  branch: 'main',
  issue: null,
  state,
  stateSince: '2026-12-01T21:00:00Z',
  lastEventAt: '2026-12-01T21:00:00Z',
  lastKnown: false,
  lastPrompt: null,
  lastMessage: null,
  request: null,
  tasks: null,
  subagents: 0,
});

test('Waiting counts Needs you and Your turn, not Working or Ended', () => {
  const board: Board = {
    repos: [
      { repo: 'a/b', sessions: [session('1', 'needsYou'), session('2', 'working')] },
      { repo: 'c/d', sessions: [session('3', 'yourTurn'), session('4', 'ended')] },
    ],
    failures: [],
    source: { status: 'ok', since: null },
  };

  expect(waitingCount(board)).toBe(2);
  expect(waitingCount(null)).toBe(0);
});

test('Waiting first: Needs you, Your turn, Working, Ended; repos with nothing waiting keep their order after', () => {
  const sorted = sortWaitingFirst([
    { repo: 'a', sessions: [session('a1', 'working')] },
    { repo: 'b', sessions: [session('b1', 'ended'), session('b2', 'yourTurn')] },
    { repo: 'c', sessions: [session('c1', 'working'), session('c2', 'needsYou')] },
    { repo: 'd', sessions: [session('d1', 'ended')] },
  ]);

  expect(sorted.map((row) => row.repo)).toEqual(['c', 'b', 'a', 'd']);
  expect(sorted[0].sessions.map((s) => s.id)).toEqual(['c2', 'c1']);
  expect(sorted[1].sessions.map((s) => s.id)).toEqual(['b2', 'b1']);
});

test('step counts: done of total, and the step in progress', () => {
  expect(
    taskProgress([
      { content: 'One', status: 'completed' },
      { content: 'Two', status: 'in_progress' },
      { content: 'Three', status: 'pending' },
    ]),
  ).toEqual({ done: 1, total: 3, current: 'Two' });
  expect(taskProgress([{ content: 'One', status: 'completed' }])).toEqual({ done: 1, total: 1, current: null });
  expect(taskProgress(null)).toBeNull();
  expect(taskProgress([])).toBeNull();
});
