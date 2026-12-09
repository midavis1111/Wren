import { expect, test } from 'vitest';
import { planOps } from './opsModel';
import type { Board, SessionState } from './sessionBoard';

const at = '2026-12-01T20:00:00.000Z';

/** 'failed' is a Your turn session with an undismissed failure pop-up. */
type Given = SessionState | 'failed';

function boardOf(repos: [string, Given][]): Board {
  return {
    repos: repos.map(([repo, given]) => {
      const state: SessionState = given === 'failed' ? 'yourTurn' : given;
      return {
        repo,
        sessions: [{ id: repo, branch: 'main', issue: null, state, stateSince: at, lastEventAt: at, lastKnown: false, lastPrompt: null, lastMessage: null, request: null, tasks: null, subagents: 0 }],
      };
    }),
    failures: repos
      .filter(([, given]) => given === 'failed')
      .map(([repo]) => ({ sessionId: repo, repo, branch: 'main', error: 'rate_limit', message: 'Rate limit reached.', at })),
    source: { status: 'ok', since: null },
  };
}

test('repos with a live session are active, ranked by need; the rest are quiet', () => {
  const plan = planOps(boardOf([['r/working', 'working'], ['r/ended', 'ended'], ['r/needs', 'needsYou'], ['r/failed', 'failed']]));

  expect(plan.active.map((repo) => [repo.repo, repo.need])).toEqual([
    ['r/needs', 'needsYou'],
    ['r/failed', 'failed'],
    ['r/working', 'working'],
  ]);
  expect(plan.quiet).toEqual(['r/ended']);
});
