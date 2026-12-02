import { expect, test } from 'vitest';
import { COLUMN_GAP, FULL_MIN, MORE_WIDTH, SLIM_WIDTH, hiddenAtStart, planOps, planStrip, type RepoActivity } from './opsModel';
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

const active = (states: Given[]): RepoActivity[] => planOps(boardOf(states.map((state, index) => [`r/${index}`, state]))).active;

test('three repos or fewer are all full, whatever they need', () => {
  const plan = planStrip(active(['working', 'working', 'working']), 2200);

  expect(plan.kinds).toEqual(['full', 'full', 'full']);
  expect(hiddenAtStart(plan)).toBe(0);
  expect(plan.fullWidth).toBe(Math.floor((2200 - 2 * COLUMN_GAP) / 3));
});

test('with four or five, repos only Working go slim beside the full ones, which share what is left', () => {
  const plan = planStrip(active(['needsYou', 'yourTurn', 'working', 'working']), 2200);

  expect(plan.kinds).toEqual(['full', 'full', 'slim', 'slim']);
  expect(plan.mode).toBe('split');
  expect(plan.fits).toBe(2);
  expect(hiddenAtStart(plan)).toBe(0);
  expect(plan.slimArea).toBe(2 * SLIM_WIDTH + COLUMN_GAP);
  expect(plan.fullWidth).toBe(Math.floor((2200 - plan.slimArea! - COLUMN_GAP - COLUMN_GAP) / 2));
});

test('six repos on a 2560px strip: three full, two slim and "+1 more"; the full columns narrow but not below the minimum', () => {
  // 2560 less the rail (88), the summary column (240) and the stage area's padding (24).
  const width = 2208;
  const plan = planStrip(active(['needsYou', 'yourTurn', 'yourTurn', 'working', 'working', 'working']), width);

  expect(plan.kinds.filter((kind) => kind === 'full')).toHaveLength(3);
  expect(plan.mode).toBe('split');
  expect(plan.fits).toBe(2);
  expect(hiddenAtStart(plan)).toBe(1);
  expect(plan.fullWidth).toBeGreaterThanOrEqual(FULL_MIN);
  expect(plan.fullWidth! * 3 + 2 * COLUMN_GAP + COLUMN_GAP + plan.slimArea! + COLUMN_GAP + MORE_WIDTH).toBeLessThanOrEqual(width);
});

// Item 21: full columns never scroll. With more of them than fit at 520px, the least urgent go slim.
test('when the full columns do not all fit, the least urgent goes slim and the full ones stay put', () => {
  const repos = active(['needsYou', 'needsYou', 'yourTurn', 'yourTurn', 'working', 'working']);
  // The 2560px strip's column area, as in the six-repos test.
  const plan = planStrip(repos, 2208);

  // Four full columns at 520px leave no room for a slim one, so the second Your turn goes slim.
  expect(plan.mode).toBe('split');
  expect(plan.kinds).toEqual(['full', 'full', 'full', 'slim', 'slim', 'slim']);
  expect(repos[3].need).toBe('yourTurn');
  expect(plan.fullWidth).toBeGreaterThanOrEqual(FULL_MIN);
  // The slim area shows the demoted Your turn and one Working; "+1 more" scrolls only that area.
  expect(plan.fits).toBe(2);
  expect(hiddenAtStart(plan)).toBe(1);
  expect(plan.fullWidth! * 3 + 2 * COLUMN_GAP + COLUMN_GAP + plan.slimArea! + COLUMN_GAP + MORE_WIDTH).toBeLessThanOrEqual(2208);
});

test('repos go slim least urgent first: Your turn, then Turn failed, then Needs you', () => {
  const repos = active(['needsYou', 'needsYou', 'failed', 'yourTurn', 'working']);
  const needs = (width: number) => {
    const plan = planStrip(repos, width);
    expect(plan.mode).toBe('split');
    return repos.filter((_, index) => plan.kinds[index] === 'full').map((repo) => repo.need);
  };

  // Each width fits one fewer full column with a slim one and "+N more" beside them.
  expect(needs(2400)).toEqual(['needsYou', 'needsYou', 'failed', 'yourTurn']);
  expect(needs(2200)).toEqual(['needsYou', 'needsYou', 'failed']);
  expect(needs(1800)).toEqual(['needsYou', 'needsYou']);
  expect(needs(1300)).toEqual(['needsYou']);
});

test('the full columns are never part of the scroll, at any width that holds one full, one slim and "+N more"', () => {
  const repos = active(['needsYou', 'failed', 'failed', 'yourTurn', 'yourTurn', 'yourTurn', 'working']);
  for (let width = FULL_MIN + COLUMN_GAP + SLIM_WIDTH + COLUMN_GAP + MORE_WIDTH; width <= 4000; width += 10) {
    const plan = planStrip(repos, width);
    expect(plan.mode).toBe('split');
    const fulls = plan.kinds.filter((kind) => kind === 'full').length;
    expect(fulls).toBeGreaterThan(0);
    // Full ones first, then slim: the most urgent repo is always the first full column.
    expect(plan.kinds.slice(0, fulls).every((kind) => kind === 'full')).toBe(true);
    expect(plan.fits).toBeGreaterThan(0);
  }
});

test('with no width known yet, everything shows', () => {
  expect(planStrip(active(['working', 'working', 'working', 'working', 'working', 'working']), null).fits).toBe(6);
});
