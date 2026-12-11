import type { AskView, WalkView } from './opsApi';
import {
  COLUMN_GAP,
  MORE_WIDTH,
  nestedOrder,
  planOps,
  shownSessions,
  type ActionsRun,
  type BeanstalkDeploy,
  type OpsFeeds,
  type PipelineRun,
  type ShownSession,
} from './opsModel';
import { STATE_LABELS, type Board, type SessionView } from './sessionBoard';
import { formatAge, formatTime } from './time';

/**
 * The Edge board's view of Ops (#48, Design's "Ops · Edge, all states"): a column per repo with something going on,
 * its Claude sessions, then its runs and walks one line each. Watch-only: a line links to the run's own page, nothing more.
 * Pure functions, so the rules are tested without a browser.
 */

/** Where a run line stands, in the order lines show within a column. */
export type LineState = 'failed' | 'waiting' | 'slow' | 'running' | 'queued' | 'passed';

const LINE_ORDER: Record<LineState, number> = { failed: 0, waiting: 1, slow: 2, running: 3, queued: 4, passed: 5 };

/** One line on the Edge: a GitHub Actions run, a pipeline's latest run, or a walk from Workbench (#49). */
export interface RunLine {
  key: string;
  kind: 'action' | 'pipeline' | 'walk';
  /** "e2e.yml · Playwright", "site-deploy-production · Build", "inventory-staging", "Walk · Edge layout · R2". */
  name: string;
  state: LineState;
  /** "Running", "Deploying", "Queued", "Passed", "Deployed", "Failed", "Approval"; a walk's stage, "Taking shots". */
  word: string;
  /** "2 min", "18 min · usually 6", "after 4 min", "2 min ago"; a walk's "4 of 12 shots", or empty. */
  time: string;
  /** The run's or pipeline's own page; null when the server didn't send one. */
  url: string | null;
  /** A walk's issue, named on hover. */
  issue?: number;
  /** Last finished only: the repo it ran in, without the owner ("laurens-hope-site"). Columns name it in their head. */
  repo?: string;
  /** When it finished, for ordering finished lines; null while it runs. */
  finishedAt: string | null;
  /** When it started (a walk: when it last changed), so lines within a state go oldest first. */
  since?: string;
  /**
   * A pipeline's Beanstalk deploy (spec #62): the line is two lines, the run then its progress. The first has no state
   * word, since the second says where it is, and a failed run's Open moves to the end of the second.
   */
  deploy?: BeanstalkDeploy;
}

/** A passed or deployed line shows this long after it finished. */
export const PASSED_FOR_MS = 10 * 60 * 1000;

/** A run is slow only against a usual time from at least this many passing runs. */
export const SLOW_MIN_RUNS = 3;

/** ...and only at this many times its usual time or more. */
export const SLOW_TIMES = 2;

const elapsedMs = (since: string, now: Date) => now.getTime() - new Date(since).getTime();

/** A running run that is taking far longer than usual: the words that say what usual is; null when it isn't slow. */
export function slowRun(run: ActionsRun, now: Date): { usual: string } | null {
  if (run.status !== 'running' || !run.usualSeconds || (run.usualRuns ?? 0) < SLOW_MIN_RUNS) return null;
  if (elapsedMs(run.startedAt, now) < run.usualSeconds * 1000 * SLOW_TIMES) return null;
  return { usual: `usually ${Math.max(1, Math.round(run.usualSeconds / 60))}` };
}

const actionName = (workflow: string, job: string | null | undefined) => (job ? `${workflow} · ${job}` : workflow);

function actionLine(run: ActionsRun, now: Date): RunLine {
  const base = { kind: 'action' as const, key: `action:${run.url ?? `${run.workflow}:${run.branch}:${run.startedAt}`}`, name: actionName(run.workflow, run.job), url: run.url ?? null, since: run.startedAt };
  if (run.status === 'failed') {
    const ran = run.ranSeconds !== null ? `after ${formatAge(run.ranSeconds * 1000)}` : `${formatAge(elapsedMs(run.startedAt, now))} ago`;
    return { ...base, state: 'failed', word: 'Failed', time: ran, finishedAt: null };
  }
  const time = formatAge(elapsedMs(run.startedAt, now));
  if (run.status === 'queued') return { ...base, name: run.workflow, state: 'queued', word: 'Queued', time, finishedAt: null };
  const slow = slowRun(run, now);
  return { ...base, state: slow ? 'slow' : 'running', word: 'Running', time: slow ? `${time} · ${slow.usual}` : time, finishedAt: null };
}

function pipelineLine(run: PipelineRun, now: Date): RunLine | null {
  const base = {
    kind: 'pipeline' as const,
    key: `pipeline:${run.name}`,
    name: run.configUpdate ? `${run.name} · Config update` : run.name,
    url: run.url ?? null,
    since: run.startedAt,
  };
  if (run.deploy) return deployLine(base, run, run.deploy, now);
  // A config update that replaces no servers has no steps to show.
  if (run.configUpdate) return { ...base, state: 'running', word: 'Updating', time: formatAge(elapsedMs(run.startedAt, now)), finishedAt: null };
  switch (run.status) {
    case 'running': {
      const stage = run.stageNumber ? run.stages[run.stageNumber - 1]?.name : undefined;
      return { ...base, name: stage ? `${run.name} · ${stage}` : run.name, state: 'running', word: 'Deploying', time: formatAge(elapsedMs(run.startedAt, now)), finishedAt: null };
    }
    case 'waiting': {
      const waited = run.stages.find((stage) => stage.state === 'waiting')?.seconds;
      return { ...base, state: 'waiting', word: 'Approval', time: waited != null ? formatAge(waited * 1000) : formatAge(elapsedMs(run.startedAt, now)), finishedAt: null };
    }
    case 'failed': {
      const ran = `after ${formatAge(run.finishedAt ? new Date(run.finishedAt).getTime() - new Date(run.startedAt).getTime() : elapsedMs(run.startedAt, now))}`;
      return { ...base, state: 'failed', word: 'Failed', time: ran, finishedAt: run.finishedAt ?? null };
    }
    case 'succeeded':
      return run.finishedAt ? { ...base, state: 'passed', word: 'Deployed', time: `${formatAge(elapsedMs(run.finishedAt, now))} ago`, finishedAt: run.finishedAt } : null;
    default:
      // Stopped and superseded runs are history, not news.
      return null;
  }
}

/**
 * A Beanstalk deploy's run (Design's boards 1 to 3): its name alone (the stage is the progress line's to say), no state
 * word, and its time: how long it has run, "after 20 min" once failed, the clock time it finished once done.
 */
function deployLine(base: Pick<RunLine, 'kind' | 'key' | 'name' | 'url' | 'since'>, run: PipelineRun, deploy: BeanstalkDeploy, now: Date): RunLine | null {
  const line = { ...base, word: '', deploy };
  const ran = (run.finishedAt ? new Date(run.finishedAt).getTime() : now.getTime()) - new Date(run.startedAt).getTime();
  switch (run.status) {
    case 'running':
      return { ...line, state: 'running', time: formatAge(ran), finishedAt: null };
    case 'failed':
      return { ...line, state: 'failed', time: `after ${formatAge(ran)}`, finishedAt: run.finishedAt ?? null };
    case 'succeeded':
      return run.finishedAt ? { ...line, state: 'passed', time: formatTime(new Date(run.finishedAt)), finishedAt: run.finishedAt } : null;
    default:
      return null;
  }
}

const sameRepo = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

/** Whether Wren watches a repo: any source reads it. A walk for a repo it doesn't watch shows nowhere (#49). */
export function isWatched(feeds: OpsFeeds, repo: string): boolean {
  return [feeds.localGit, feeds.github, feeds.aws].some((feed) => feed.status !== 'notConnected' && Object.keys(feed.data).some((name) => sameRepo(name, repo)));
}

/** A walk's name on its line: "Walk · Edge layout · R2". */
export const walkName = (walk: WalkView) => `Walk · ${walk.phase} · R${walk.round}`;

/**
 * Where a walk stands, in words: its line state (You decide waits on Mike, amber; Signed off is done), its stage, and
 * how far along ("4 of 12 shots", "9 of 12 pass"; nothing for the rest).
 */
export function walkWords(walk: WalkView): { state: LineState; word: string; detail: string } {
  const { counts, shots } = walk;
  switch (walk.stage) {
    case 'walking':
      return { state: 'running', word: 'Taking shots', detail: `${shots.done} of ${shots.of} shots` };
    case 'review': {
      const of = shots.of > 0 ? shots.of : counts.pass + counts.fix + counts.fail + counts.decide;
      return { state: 'running', word: 'Design is reviewing', detail: `${counts.pass} of ${of} pass` };
    }
    case 'decide':
      return { state: 'waiting', word: 'You decide', detail: '' };
    case 'fixing':
      return { state: 'running', word: `Code is fixing ${counts.fix + counts.fail}`, detail: '' };
    case 'signed-off':
      return { state: 'passed', word: 'Signed off', detail: '' };
  }
}

/** A walk as an Edge line; null once it signed off 10 minutes ago. */
function walkLine(walk: WalkView, now: Date): RunLine | null {
  const { state, word, detail } = walkWords(walk);
  const base = { key: `walk:${walk.issue}:${walk.phase}`, kind: 'walk' as const, name: walkName(walk), state, word, url: null, issue: walk.issue, since: walk.at };
  if (walk.stage !== 'signed-off') return { ...base, time: detail, finishedAt: null };
  if (elapsedMs(walk.at, now) >= PASSED_FOR_MS) return null;
  return { ...base, time: `${formatAge(elapsedMs(walk.at, now))} ago`, finishedAt: walk.at };
}

function slice<T>(data: Record<string, T>, repo: string): T | undefined {
  return data[repo] ?? Object.entries(data).find(([name]) => sameRepo(name, repo))?.[1];
}

/**
 * A repo's runs and walks as Edge lines, in the order they show: failed, waiting on an approval or on Mike's decision,
 * running (slow first), queued, then what passed, deployed or signed off in the last 10 minutes; oldest first within
 * each. Walks only for a repo Wren watches.
 */
export function runLines(repo: string, feeds: OpsFeeds, now: Date, walks: WalkView[] = []): RunLine[] {
  const lines: RunLine[] = [];
  const actions = feeds.github.status === 'notConnected' ? undefined : slice(feeds.github.data, repo);
  if (actions) {
    lines.push(...actions.runs.map((run) => actionLine(run, now)));
    // A workflow running again on the same branch stands for its last finished run.
    const live = new Set(actions.runs.filter((run) => run.status !== 'failed').map((run) => `${run.workflow}\n${run.branch}`));
    for (const finished of actions.finished ?? []) {
      if (!finished.passed || live.has(`${finished.workflow}\n${finished.branch}`) || elapsedMs(finished.at, now) >= PASSED_FOR_MS) continue;
      lines.push({
        key: `passed:${finished.workflow}:${finished.branch}`,
        kind: 'action',
        name: finished.workflow,
        state: 'passed',
        word: 'Passed',
        time: `${formatAge(elapsedMs(finished.at, now))} ago`,
        url: null,
        finishedAt: finished.at,
        since: finished.at,
      });
    }
  }
  const aws = feeds.aws.status === 'notConnected' ? undefined : slice(feeds.aws.data, repo);
  for (const run of aws?.pipelines ?? []) {
    const line = pipelineLine(run, now);
    if (!line || (line.state === 'passed' && elapsedMs(line.finishedAt!, now) >= PASSED_FOR_MS)) continue;
    lines.push(line);
  }
  if (walks.length > 0 && isWatched(feeds, repo)) {
    for (const walk of walks) {
      const line = walkLine(walk, now);
      if (line) lines.push(line);
    }
  }
  // Within a state, oldest first; the sort is stable, so lines with no time keep the source's order.
  const age = (line: RunLine) => (line.since ? Date.parse(line.since) : 0);
  return lines.sort((a, b) => LINE_ORDER[a.state] - LINE_ORDER[b.state] || (a.since && b.since ? age(a) - age(b) : 0));
}

/** One Edge column: a repo with a live session, an Ask or a run line. */
export interface EdgeColumn {
  repo: string;
  /** Its live sessions, most in need first. */
  sessions: ShownSession[];
  asks: AskView[];
  lines: RunLine[];
}

const NEED_RANK = { needsYou: 0, failed: 1, yourTurn: 2, working: 3 } as const;

/**
 * The Edge's columns: every repo with a live session, an open Ask or at least one run line. Most urgent first: a repo
 * with an open Ask, then by its sessions' need, then repos with only a failed or waiting line, then the rest. Ties keep
 * the server's order, so columns don't jump around.
 */
export function edgeColumns(board: Board, feeds: OpsFeeds, now: Date): EdgeColumn[] {
  const active = planOps(board).active;
  const names: string[] = board.repos.map((row) => row.repo);
  const feedNames = [
    ...(feeds.github.status === 'notConnected' ? [] : Object.keys(feeds.github.data)),
    ...(feeds.aws.status === 'notConnected' ? [] : Object.keys(feeds.aws.data)),
  ].sort();
  for (const name of feedNames) if (!names.some((known) => sameRepo(known, name))) names.push(name);

  const ranked = names.flatMap((repo) => {
    const row = board.repos.find((candidate) => candidate.repo === repo);
    // A nested session follows its parent, as on the big board (#51).
    const sessions = row ? nestedOrder(shownSessions(row, board.failures).filter((item) => item.shown !== 'ended')) : [];
    const asks = row?.asks ?? [];
    const lines = runLines(repo, feeds, now, row?.walks ?? []);
    if (sessions.length === 0 && asks.length === 0 && lines.length === 0) return [];
    const need = active.find((activity) => activity.repo === repo)?.need;
    // Only an Ask Mike can still answer puts a repo first; a timed-out question's card can't be answered here.
    const rank = asks.some((ask) => ask.state === 'open') ? -1 : need ? NEED_RANK[need] : lines.some((line) => line.state === 'failed' || line.state === 'waiting') ? 4 : 5;
    return [{ column: { repo, sessions, asks, lines }, rank }];
  });
  return ranked.sort((a, b) => a.rank - b.rank).map(({ column }) => column);
}

/** How many repos the sources read: the count board 1 gives ("Wren is watching 6 repos"). */
export function watchedCount(feeds: OpsFeeds): number {
  const names = new Set<string>();
  for (const feed of [feeds.localGit, feeds.github, feeds.aws]) {
    if (feed.status !== 'notConnected') for (const name of Object.keys(feed.data)) names.add(name.toLowerCase());
  }
  return names.size;
}

/** How many finished lines board 1 lists. */
export const LAST_FINISHED = 4;

/** Board 1: the latest finished runs and deploys across every repo, newest first. */
export function lastFinished(feeds: OpsFeeds, now: Date): RunLine[] {
  const lines: RunLine[] = [];
  if (feeds.github.status !== 'notConnected') {
    for (const [repo, actions] of Object.entries(feeds.github.data)) {
      for (const finished of actions.finished ?? []) {
        lines.push({
          key: `finished:${repo}:${finished.workflow}:${finished.branch}`,
          kind: 'action',
          name: finished.workflow,
          repo: repoName(repo),
          state: finished.passed ? 'passed' : 'failed',
          word: finished.passed ? 'Passed' : 'Failed',
          time: `${formatAge(elapsedMs(finished.at, now))} ago`,
          url: null,
          finishedAt: finished.at,
        });
      }
    }
  }
  if (feeds.aws.status !== 'notConnected') {
    for (const [repo, data] of Object.entries(feeds.aws.data)) {
      for (const run of data.pipelines) {
        if ((run.status !== 'succeeded' && run.status !== 'failed') || !run.finishedAt) continue;
        const passed = run.status === 'succeeded';
        lines.push({
          key: `finished:${repo}:${run.name}`,
          kind: 'pipeline',
          name: run.name,
          repo: repoName(repo),
          state: passed ? 'passed' : 'failed',
          word: passed ? 'Deployed' : 'Failed',
          time: `${formatAge(elapsedMs(run.finishedAt, now))} ago`,
          url: run.url ?? null,
          finishedAt: run.finishedAt,
        });
      }
    }
  }
  return lines.sort((a, b) => Date.parse(b.finishedAt!) - Date.parse(a.finishedAt!)).slice(0, LAST_FINISHED);
}

/** A repo's name without its owner: "laurens-hope/laurens-hope-site" is "laurens-hope-site". */
const repoName = (repo: string) => repo.slice(repo.indexOf('/') + 1);

/**
 * Each column's head (item 7): the repo's name without its owner, unless two of the repos share that name, when those
 * two keep the owner. Keyed by the full owner/name.
 */
export function columnNames(repos: string[]): Map<string, string> {
  const count = new Map<string, number>();
  for (const repo of repos) count.set(repoName(repo), (count.get(repoName(repo)) ?? 0) + 1);
  return new Map(repos.map((repo) => [repo, count.get(repoName(repo))! > 1 ? repo : repoName(repo)]));
}

/** A run name in pieces, each ending at a "-", ".", "/" or "_", so it wraps there before anywhere else (item 8). */
export function breakPoints(name: string): string[] {
  return name.match(/[^-./_]*[-./_]|[^-./_]+$/g) ?? [name];
}

/** The narrowest an Edge column gets before the rest go behind "+N more". */
export const EDGE_MIN = 420;

/** How many Edge columns fit in the width, and each one's width: equal shares, down to EDGE_MIN. */
export function planEdge(count: number, width: number | null): { fits: number; width: number | null } {
  if (width === null || count === 0) return { fits: count, width: null };
  const each = Math.floor((width - COLUMN_GAP * (count - 1)) / count);
  if (each >= EDGE_MIN) return { fits: count, width: each };
  const room = width - MORE_WIDTH - COLUMN_GAP;
  const fits = Math.max(1, Math.floor((room + COLUMN_GAP) / (EDGE_MIN + COLUMN_GAP)));
  return { fits, width: Math.max(EDGE_MIN, Math.floor((room - COLUMN_GAP * (fits - 1)) / fits)) };
}

/**
 * What a session is doing now, in words: its tool while one runs ("Running dotnet test"), Thinking between tools,
 * Working when the hook doesn't send PreToolUse (so it can't tell); its state for a session that isn't working.
 */
export function doingWords(session: SessionView): string {
  if (session.state !== 'working') return STATE_LABELS[session.state];
  const doing = session.doing;
  if (!doing) return session.doingKnown ? 'Thinking' : 'Working';
  const target = doing.target;
  switch (doing.tool) {
    case 'Bash':
    case 'PowerShell':
      return target ? `Running ${target}` : 'Running a command';
    case 'Edit':
    case 'Write':
    case 'MultiEdit':
    case 'NotebookEdit':
      return target ? `Editing ${target}` : 'Editing a file';
    case 'Read':
      return target ? `Reading ${target}` : 'Reading a file';
    case 'Grep':
    case 'Glob':
      return 'Searching';
    case 'Task':
    case 'Agent':
      return 'Running a subagent';
    default:
      return `Using ${doing.tool}`;
  }
}
