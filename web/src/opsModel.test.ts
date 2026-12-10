import { expect, test } from 'vitest';
import { lastPromptLine, plainText, planOps, sessionTitle, shownSessions } from './opsModel';
import type { Board, SessionState, SessionView } from './sessionBoard';

const plain: SessionView = { id: 's', branch: 'main', issue: null, state: 'working', stateSince: '2026-12-01T20:00:00.000Z', lastEventAt: '2026-12-01T20:00:00.000Z', lastKnown: false, lastPrompt: null, lastMessage: null, request: null, tasks: null, subagents: 0 };

test('a session is called by its own title, never its task step or its last prompt (#53)', () => {
  const tasks = [{ content: 'Write the test', status: 'in_progress' as const }];
  expect(sessionTitle({ ...plain, title: 'Wren Coordinator', lastPrompt: 'yes, start a new session for it', tasks })).toBe('Wren Coordinator');
  expect(sessionTitle({ ...plain, title: null, lastPrompt: 'yes, start a new session for it', tasks })).toBe('Untitled session');
  expect(sessionTitle(plain)).toBe('Untitled session');
});

test('the last line is what Mike typed; another session’s message is named, never shown raw (#53)', () => {
  expect(lastPromptLine({ ...plain, lastPrompt: 'Review the change' })).toEqual({ kind: 'you', text: 'Review the change' });
  expect(lastPromptLine({ ...plain, lastPrompt: '<cross-session-message from="local_15c3a741-c3e2" from-name="HOLD">\nDONE' })).toEqual({ kind: 'peer' });
  expect(lastPromptLine({ ...plain, lastPrompt: 'Another Claude session sent a message:\n<cross-session-message from="x">' })).toEqual({ kind: 'peer' });
  expect(lastPromptLine({ ...plain, lastPrompt: '<task-notification>\n<task-id>b1</task-id>' })).toBeNull();
  expect(lastPromptLine(plain)).toBeNull();
  // Walk item 7: the newest turn was another session's message, whatever Mike typed before it.
  expect(lastPromptLine({ ...plain, lastPrompt: 'Review the change', lastTurnPeer: true })).toEqual({ kind: 'peer' });
  expect(lastPromptLine({ ...plain, lastTurnPeer: true })).toEqual({ kind: 'peer' });
  // A side session Mike never typed to: another session's brief started it.
  expect(lastPromptLine({ ...plain, parent: { id: 'p', title: 'Wren Coordinator' } })).toEqual({ kind: 'peer' });
  expect(lastPromptLine({ ...plain, parent: { id: 'p', title: 'Wren Coordinator' }, lastPrompt: 'Yes, strip them' })).toEqual({ kind: 'you', text: 'Yes, strip them' });
});

test('within a state the session that entered it last comes first, whatever it did since; states still rank first (#60)', () => {
  // Each one's latest event runs the other way, so a tool call never reorders the cards.
  const session = (id: string, state: SessionState, minute: number): SessionView => ({
    ...plain,
    id,
    state,
    stateSince: `2026-12-01T20:0${minute}:00.000Z`,
    lastEventAt: `2026-12-01T21:0${9 - minute}:00.000Z`,
  });
  const row = {
    repo: 'r/repo',
    sessions: [session('old-working', 'working', 0), session('old-turn', 'yourTurn', 1), session('new-working', 'working', 5), session('new-turn', 'yourTurn', 3), session('mid-working', 'working', 2)],
  };

  expect(shownSessions(row, []).map((item) => item.session.id)).toEqual(['new-turn', 'old-turn', 'new-working', 'mid-working', 'old-working']);
});

test('walk item 9: markdown marks come off, their text stays', () => {
  expect(plainText('See [the spec](#local_1) and [docs](https://x.y/z).')).toBe('See the spec and docs.');
  expect(plainText('**Bold**, __also bold__, *italic*, _italic_ and `code`')).toBe('Bold, also bold, italic, italic and code');
  expect(plainText('2 * 3 * 4 and snake_case_name stay')).toBe('2 * 3 * 4 and snake_case_name stay');
  expect(plainText('List<string> and a [bracket] stay')).toBe('List<string> and a [bracket] stay');
});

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

test('a repo with only a walk on the board is neither active nor quiet: its walk line is its only sign (#49)', () => {
  const board: Board = {
    repos: [
      {
        repo: 'r/walk-only',
        sessions: [],
        asks: [],
        walks: [{ issue: 49, phase: 'Edge layout', round: 1, stage: 'decide', counts: { pass: 0, fix: 0, fail: 0, decide: 1 }, decisions: [], shots: { done: 0, of: 0 }, at: '2026-12-08T20:00:00.000Z' }],
      },
    ],
    failures: [],
    source: { status: 'ok', since: null },
  };

  expect(planOps(board)).toEqual({ active: [], quiet: [] });
});
