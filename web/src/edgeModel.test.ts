import { describe, expect, test } from 'vitest';
import { COLUMN_GAP, MORE_WIDTH, type ActionsRun, type FinishedRun, type OpsFeeds, type PipelineRun } from './opsModel';
import { EDGE_MIN, breakPoints, columnNames, doingWords, edgeColumns, lastFinished, planEdge, runLines, slowRun, watchedCount } from './edgeModel';
import type { AskView, WalkView } from './opsApi';
import type { Board, SessionView } from './sessionBoard';

const now = new Date('2026-12-08T20:00:00.000Z');
const ago = (seconds: number) => new Date(now.getTime() - seconds * 1000).toISOString();

function run(overrides: Partial<ActionsRun> = {}): ActionsRun {
  return {
    workflow: 'e2e.yml',
    branch: 'main',
    status: 'running',
    job: 'Playwright',
    step: { name: 'Run tests', number: 4, total: 6 },
    startedAt: ago(120),
    usualSeconds: 360,
    usualRuns: 10,
    ranSeconds: null,
    failure: null,
    url: 'https://github.com/o/r/actions/runs/1',
    ...overrides,
  };
}

function pipeline(overrides: Partial<PipelineRun> = {}): PipelineRun {
  return {
    name: 'site-deploy-production',
    branch: 'production',
    status: 'running',
    title: null,
    commit: null,
    startedAt: ago(240),
    finishedAt: null,
    stageNumber: 2,
    stages: [
      { name: 'Source', state: 'done', seconds: null },
      { name: 'Build', state: 'running', seconds: 60 },
      { name: 'Deploy', state: 'notReached', seconds: null },
    ],
    url: 'https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/site-deploy-production/view?region=us-west-2',
    ...overrides,
  };
}

function feedsOf(repos: Record<string, { runs?: ActionsRun[]; finished?: FinishedRun[]; pipelines?: PipelineRun[] }>): OpsFeeds {
  const read = { since: ago(10), readAt: ago(5), problem: null };
  return {
    localGit: { status: 'fresh', ...read, data: Object.fromEntries(Object.keys(repos).map((repo) => [repo, { repo, status: 'ok', since: null, problem: null, against: 'main', lastFetchAt: null, mergedBranches: null, folders: [] }])) },
    github: { status: 'fresh', ...read, data: Object.fromEntries(Object.entries(repos).map(([repo, given]) => [repo, { runs: given.runs ?? [], passed: null, finished: given.finished ?? [] }])) },
    aws: { status: 'fresh', ...read, data: Object.fromEntries(Object.entries(repos).map(([repo, given]) => [repo, { pipelines: given.pipelines ?? [] }])) },
  };
}

function session(id: string, overrides: Partial<SessionView> = {}): SessionView {
  return { id, branch: 'main', issue: null, state: 'working', stateSince: ago(60), lastEventAt: ago(5), lastKnown: false, lastPrompt: 'Fix it', lastMessage: null, request: null, tasks: null, subagents: 0, ...overrides };
}

const boardOf = (rows: Record<string, SessionView[]>): Board => ({
  repos: Object.entries(rows).map(([repo, sessions]) => ({ repo, sessions, asks: [] })),
  failures: [],
  source: { status: 'ok', since: null },
});

describe('slowRun (T6)', () => {
  test('no history: not slow', () => {
    expect(slowRun(run({ usualSeconds: null, usualRuns: 0, startedAt: ago(3000) }), now)).toBeNull();
  });

  test('too few passing runs (2): not slow, however long it has run', () => {
    expect(slowRun(run({ usualRuns: 2, startedAt: ago(360 * 5) }), now)).toBeNull();
  });

  test('well over (3×) with enough history: slow, with the usual time in minutes', () => {
    expect(slowRun(run({ startedAt: ago(1080) }), now)).toEqual({ usual: 'usually 6' });
  });

  test('just over usual (1.3×): not slow', () => {
    expect(slowRun(run({ startedAt: ago(468) }), now)).toBeNull();
  });
});

describe('passed lines last 10 minutes (T7)', () => {
  const finished = (secondsAgo: number): FinishedRun => ({ workflow: 'ci.yml', branch: 'main', passed: true, at: ago(secondsAgo), headSha: 'abc' });

  test('a passed run shows at 9 min 59 sec and is gone at 10 min', () => {
    expect(runLines('o/r', feedsOf({ 'o/r': { finished: [finished(599)] } }), now).map((line) => line.word)).toEqual(['Passed']);
    expect(runLines('o/r', feedsOf({ 'o/r': { finished: [finished(600)] } }), now)).toEqual([]);
  });

  test('a deployed pipeline shows at 9 min 59 sec and is gone at 10 min', () => {
    const deployed = (secondsAgo: number) => pipeline({ status: 'succeeded', finishedAt: ago(secondsAgo), stageNumber: null });
    expect(runLines('o/r', feedsOf({ 'o/r': { pipelines: [deployed(599)] } }), now).map((line) => line.word)).toEqual(['Deployed']);
    expect(runLines('o/r', feedsOf({ 'o/r': { pipelines: [deployed(600)] } }), now)).toEqual([]);
  });
});

describe('runLines and edgeColumns (T8)', () => {
  test('lines go failed, waiting, running (slow first), queued, passed, oldest first within each, with their words and times', () => {
    const feeds = feedsOf({
      'o/r': {
        runs: [
          run({ workflow: 'ci.yml', job: 'build', startedAt: ago(120) }),
          run({ workflow: 'deploy.yml', job: null, step: null, status: 'queued', startedAt: ago(60), usualSeconds: null, usualRuns: 0 }),
          run({ workflow: 'e2e.yml', job: 'Playwright', startedAt: ago(1080) }),
          run({ workflow: 'lint.yml', job: 'lint', status: 'failed', startedAt: ago(900), ranSeconds: 240, url: 'https://github.com/o/r/actions/runs/9' }),
        ],
        finished: [
          { workflow: 'docs.yml', branch: 'main', passed: true, at: ago(120), headSha: 'a' },
          // A finished run of a workflow that is running again on the same branch: the running one stands for it.
          { workflow: 'ci.yml', branch: 'main', passed: true, at: ago(300), headSha: 'b' },
        ],
        pipelines: [
          pipeline(),
          pipeline({
            name: 'inventory-staging',
            status: 'waiting',
            startedAt: ago(3000),
            stageNumber: 3,
            stages: [
              { name: 'Source', state: 'done', seconds: null },
              { name: 'Build', state: 'done', seconds: null },
              { name: 'Approval', state: 'waiting', seconds: 38 * 60 },
            ],
            url: 'https://console/inventory-staging',
          }),
          pipeline({ name: 'old-stopped', status: 'stopped', finishedAt: ago(60) }),
          pipeline({ name: 'old-superseded', status: 'superseded', finishedAt: ago(60) }),
        ],
      },
    });

    const lines = runLines('o/r', feeds, now);

    expect(lines.map((line) => [line.kind, line.name, line.state, line.word, line.time])).toEqual([
      ['action', 'lint.yml · lint', 'failed', 'Failed', 'after 4 min'],
      ['pipeline', 'inventory-staging', 'waiting', 'Approval', '38 min'],
      ['action', 'e2e.yml · Playwright', 'slow', 'Running', '18 min · usually 6'],
      ['pipeline', 'site-deploy-production · Build', 'running', 'Deploying', '4 min'],
      ['action', 'ci.yml · build', 'running', 'Running', '2 min'],
      ['action', 'deploy.yml', 'queued', 'Queued', '1 min'],
      ['action', 'docs.yml', 'passed', 'Passed', '2 min ago'],
    ]);
    expect(lines[0].url).toBe('https://github.com/o/r/actions/runs/9');
    expect(lines[1].url).toBe('https://console/inventory-staging');
  });

  // Item 9 of the spec #42 review-3 walk: within a state, oldest first, whatever order the source gives.
  test('two queued runs of one workflow list oldest first, as the source gives them newest first', () => {
    const queued = (secondsAgo: number, id: number) => run({ workflow: 'ci.yml', job: null, step: null, status: 'queued', startedAt: ago(secondsAgo), url: `https://github.com/o/r/actions/runs/${id}` });
    const lines = runLines('o/r', feedsOf({ 'o/r': { runs: [queued(30, 2), queued(90, 1)] } }), now);

    expect(lines.map((line) => line.url)).toEqual(['https://github.com/o/r/actions/runs/1', 'https://github.com/o/r/actions/runs/2']);
  });

  test('a failed pipeline reads "after" the time it ran', () => {
    const lines = runLines('o/r', feedsOf({ 'o/r': { pipelines: [pipeline({ status: 'failed', startedAt: ago(600), finishedAt: ago(360), failedStage: 'Build' })] } }), now);
    expect(lines.map((line) => [line.state, line.word, line.time])).toEqual([['failed', 'Failed', 'after 4 min']]);
  });

  test('a repo with only a failed run gets a column; a quiet repo does not', () => {
    const feeds = feedsOf({
      'o/failing': { runs: [run({ status: 'failed', ranSeconds: 240 })] },
      'o/quiet': {},
      'o/busy': {},
    });
    const board = boardOf({ 'o/busy': [session('s1')], 'o/quiet': [session('s2', { state: 'ended' })] });

    const columns = edgeColumns(board, feeds, now);

    expect(columns.map((column) => column.repo)).toEqual(['o/busy', 'o/failing']);
    expect(columns[1].sessions).toEqual([]);
    expect(columns[1].lines.map((line) => line.state)).toEqual(['failed']);
  });

  test('a repo is matched without regard to case, so a session and a feed make one column', () => {
    const columns = edgeColumns(boardOf({ 'O/Busy': [session('s1')] }), feedsOf({ 'o/busy': { runs: [run()] } }), now);
    expect(columns).toHaveLength(1);
    expect(columns[0].lines).toHaveLength(1);
  });

  test('a repo whose only Ask has timed out keeps its column but is not put first', () => {
    const timedOut: AskView = {
      id: 'q1', sessionId: 's9', branch: 'main', kind: 'question', tool: null, text: 'Commit it?', buttons: [],
      openedAt: ago(300), state: 'timedOut', prompt: null, message: null, options: null, more: null,
    };
    const board: Board = {
      repos: [
        { repo: 'o/stale', sessions: [], asks: [timedOut] },
        { repo: 'o/needs', sessions: [session('s1', { state: 'needsYou' })], asks: [] },
      ],
      failures: [],
      source: { status: 'ok', since: null },
    };

    expect(edgeColumns(board, feedsOf({}), now).map((column) => column.repo)).toEqual(['o/needs', 'o/stale']);
  });

  test('watchedCount counts every repo any source reads, once', () => {
    expect(watchedCount(feedsOf({ 'o/a': {}, 'o/b': {} }))).toBe(2);
  });
});

describe('planEdge', () => {
  test('columns share the width equally', () => {
    expect(planEdge(4, 2400)).toEqual({ fits: 4, width: Math.floor((2400 - 3 * COLUMN_GAP) / 4) });
  });

  test('past the 420px minimum, the rest sit behind "+N more"', () => {
    const plan = planEdge(8, 2400);
    expect(plan.width).toBeGreaterThanOrEqual(EDGE_MIN);
    expect(plan.fits * plan.width! + (plan.fits - 1) * COLUMN_GAP + COLUMN_GAP + MORE_WIDTH).toBeLessThanOrEqual(2400);
    expect(plan.fits).toBeLessThan(8);
  });

  test('with no width known yet, everything shows', () => {
    expect(planEdge(3, null)).toEqual({ fits: 3, width: null });
  });
});

describe('lastFinished (board 1)', () => {
  test('the latest finished runs and deploys, newest first, at most four', () => {
    const feeds = feedsOf({
      'o/a': {
        finished: [
          { workflow: 'ci.yml', branch: 'main', passed: true, at: ago(3600), headSha: 'a' },
          { workflow: 'e2e.yml', branch: 'main', passed: false, at: ago(7200), headSha: 'b' },
        ],
        pipelines: [pipeline({ status: 'succeeded', finishedAt: ago(1800), stageNumber: null })],
      },
      'o/b': { finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: ago(60), headSha: 'c' }, { workflow: 'x.yml', branch: 'main', passed: true, at: ago(99_999), headSha: 'd' }] },
    });

    expect(lastFinished(feeds, now).map((line) => [line.name, line.word, line.time])).toEqual([
      ['ci.yml', 'Passed', '1 min ago'],
      ['site-deploy-production', 'Deployed', '30 min ago'],
      ['ci.yml', 'Passed', '1 h ago'],
      ['e2e.yml', 'Failed', '2 h ago'],
    ]);
  });

  test('times are compared as times, not text, whatever offset each source writes', () => {
    const feeds = feedsOf({
      'o/a': {
        finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: ago(120), headSha: 'a' }],
        // 19:59 UTC, a minute ago, written in Central time: as text it sorts before the 19:58Z run.
        pipelines: [pipeline({ status: 'succeeded', startedAt: '2026-12-08T13:50:00-06:00', finishedAt: '2026-12-08T13:59:00-06:00', stageNumber: null })],
      },
    });

    expect(lastFinished(feeds, now).map((line) => line.name)).toEqual(['site-deploy-production', 'ci.yml']);
  });
});

describe('a failed pipeline line', () => {
  test('with no finish time says how long since it started, not "Failed" twice', () => {
    const feeds = feedsOf({ 'o/r': { pipelines: [pipeline({ status: 'failed', startedAt: ago(300), finishedAt: null })] } });

    const [line] = runLines('o/r', feeds, now);
    expect([line.word, line.time]).toEqual(['Failed', 'after 5 min']);
  });
});

describe('doingWords', () => {
  test('a working session says what its tool is doing, Thinking between tools, Working with no hook', () => {
    expect(doingWords(session('s', { doing: { tool: 'Bash', target: 'dotnet test', since: ago(30) } }))).toBe('Running dotnet test');
    expect(doingWords(session('s', { doing: { tool: 'Edit', target: 'Reports/LowStockReport.cs', since: ago(30) } }))).toBe('Editing Reports/LowStockReport.cs');
    expect(doingWords(session('s', { doing: { tool: 'Read', target: 'Checkout/GiftCard.cs', since: ago(30) } }))).toBe('Reading Checkout/GiftCard.cs');
    expect(doingWords(session('s', { doing: { tool: 'Grep', target: null, since: ago(30) } }))).toBe('Searching');
    expect(doingWords(session('s', { doing: { tool: 'Task', target: null, since: ago(30) } }))).toBe('Running a subagent');
    expect(doingWords(session('s', { doing: { tool: 'WebFetch', target: null, since: ago(30) } }))).toBe('Using WebFetch');
    expect(doingWords(session('s', { doing: null, doingKnown: true }))).toBe('Thinking');
    expect(doingWords(session('s', { doing: null }))).toBe('Working');
    expect(doingWords(session('s', { state: 'yourTurn', doing: null, doingKnown: true }))).toBe('Your turn');
  });
});

describe('columnNames (item 7)', () => {
  test('a column is headed by the repo name alone, with the owner only where two names clash', () => {
    const names = columnNames(['laurens-hope/laurens-hope-inventory', 'midavis1111/Wren', 'midavis1111/site', 'laurens-hope/site']);
    expect([...names.entries()]).toEqual([
      ['laurens-hope/laurens-hope-inventory', 'laurens-hope-inventory'],
      ['midavis1111/Wren', 'Wren'],
      ['midavis1111/site', 'midavis1111/site'],
      ['laurens-hope/site', 'laurens-hope/site'],
    ]);
  });
});

describe('breakPoints (item 8)', () => {
  test('a run name splits after "-", ".", "/" and "_", so it wraps there before anywhere else', () => {
    expect(breakPoints('laurens-hope-site-deploy-master · Build')).toEqual(['laurens-', 'hope-', 'site-', 'deploy-', 'master · Build']);
    expect(breakPoints('e2e.yml')).toEqual(['e2e.', 'yml']);
  });
});

describe('lastFinished names each repo (item 10)', () => {
  test('each line carries its repo, without the owner', () => {
    const feeds = feedsOf({
      'o/site': { finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: ago(60), headSha: 'a' }] },
      'o/inventory': { pipelines: [pipeline({ status: 'succeeded', finishedAt: ago(120), stageNumber: null })] },
    });

    expect(lastFinished(feeds, now).map((line) => [line.name, line.repo])).toEqual([
      ['ci.yml', 'site'],
      ['site-deploy-production', 'inventory'],
    ]);
  });
});

describe('walk lines (#49)', () => {
  const walk = (overrides: Partial<WalkView> = {}): WalkView => ({
    issue: 49,
    phase: 'Edge layout',
    round: 1,
    stage: 'walking',
    counts: { pass: 0, fix: 0, fail: 0, decide: 0 },
    decisions: [],
    shots: { done: 4, of: 12 },
    at: ago(30),
    ...overrides,
  });
  const lineOf = (given: WalkView, feeds = feedsOf({ 'o/r': {} })) => runLines('o/r', feeds, now, [given]);

  test('each stage in words: "Walk · <phase> · R<round>", then where it stands', () => {
    const counts = { pass: 9, fix: 2, fail: 1, decide: 1 };
    const shown = (['walking', 'review', 'decide', 'fixing', 'signed-off'] as const).map((stage) => {
      const [line] = lineOf(walk({ stage, round: 2, counts, shots: { done: stage === 'walking' ? 4 : 13, of: 13 } }));
      return [line.kind, line.name, line.state, line.word, line.time];
    });
    expect(shown).toEqual([
      ['walk', 'Walk · Edge layout · R2', 'running', 'Taking shots', '4 of 13 shots'],
      ['walk', 'Walk · Edge layout · R2', 'running', 'Design is reviewing', '9 of 13 pass'],
      ['walk', 'Walk · Edge layout · R2', 'waiting', 'You decide', ''],
      ['walk', 'Walk · Edge layout · R2', 'running', 'Code is fixing 3', ''],
      ['walk', 'Walk · Edge layout · R2', 'passed', 'Signed off', '30 sec ago'],
    ]);
  });

  test('a review before the shot count is known counts what Design has seen', () => {
    expect(lineOf(walk({ stage: 'review', counts: { pass: 5, fix: 1, fail: 0, decide: 0 }, shots: { done: 0, of: 0 } }))[0].time).toBe('5 of 6 pass');
  });

  test('a signed-off walk shows at 9 min 59 sec and is gone at 10 min', () => {
    expect(lineOf(walk({ stage: 'signed-off', at: ago(599) }))).toHaveLength(1);
    expect(lineOf(walk({ stage: 'signed-off', at: ago(600) }))).toEqual([]);
  });

  test('a walk for a repo that isn’t watched doesn’t show, nor get a column', () => {
    const feeds = feedsOf({ 'o/watched': {} });
    expect(runLines('o/other', feeds, now, [walk()])).toEqual([]);
    const board: Board = { repos: [{ repo: 'o/other', sessions: [], asks: [], walks: [walk()] }], failures: [], source: { status: 'ok', since: null } };
    expect(edgeColumns(board, feeds, now)).toEqual([]);
  });

  test('a watched repo with only a walk gets a column, its walk among its runs in line order', () => {
    const feeds = feedsOf({ 'o/r': { runs: [run({ status: 'failed', ranSeconds: 240 }), run({ workflow: 'ci.yml' })] } });
    const board: Board = {
      repos: [{ repo: 'O/R', sessions: [], asks: [], walks: [walk({ stage: 'decide' }), walk({ phase: 'Walk line', stage: 'walking' })] }],
      failures: [],
      source: { status: 'ok', since: null },
    };

    const [column] = edgeColumns(board, feeds, now);

    expect(column.lines.map((line) => `${line.kind}:${line.word}`)).toEqual(['action:Failed', 'walk:You decide', 'action:Running', 'walk:Taking shots']);
  });
});
