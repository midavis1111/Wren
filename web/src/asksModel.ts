import { isWatched, walkName, walkWords } from './edgeModel';
import type { AskView, WalkView } from './opsApi';
import type { Board } from './sessionBoard';
import { NO_PIPELINES, feedFor, type OpsFeeds } from './opsModel';

/**
 * The rules for stacks, the pop-up and the open card (#46, boards 5 and 6): which Ask is on top, what each one is
 * called, how many wait, and what else moves in its repo.
 */

/** How a card is headed, and in what color: amber for a permission, a merge or a push, white for any other question. */
export interface AskLabel {
  words: 'Needs you' | 'Wants to merge' | 'Wants to push' | 'Your turn';
  tone: 'amber' | 'white';
}

/** A repo's Asks as a stack: its open Asks oldest first, so nothing waits forever behind newer ones; then its timed-out questions. */
export function stackOf(asks: AskView[]): AskView[] {
  const byAge = (a: AskView, b: AskView) => Date.parse(a.openedAt) - Date.parse(b.openedAt);
  return [...asks.filter((ask) => ask.state === 'open').sort(byAge), ...asks.filter((ask) => ask.state !== 'open').sort(byAge)];
}

/**
 * The open Ask after this one on its stack, round to the top when it is the last; null when no other is open. An Ask
 * no longer on the stack gets the stack's top.
 */
export function nextOnStack(asks: AskView[], id: string): AskView | null {
  const open = stackOf(asks).filter((ask) => ask.state === 'open');
  const at = open.findIndex((ask) => ask.id === id);
  if (at === -1) return open[0] ?? null;
  return open.length > 1 ? open[(at + 1) % open.length] : null;
}

/** The label is read from the Ask's buttons: a merge or push question is named for it, in amber. */
export function askLabel(ask: AskView): AskLabel {
  if (ask.kind === 'permission') return { words: 'Needs you', tone: 'amber' };
  if (ask.buttons.includes('merge')) return { words: 'Wants to merge', tone: 'amber' };
  if (ask.buttons.includes('push')) return { words: 'Wants to push', tone: 'amber' };
  return { words: 'Your turn', tone: 'white' };
}

/** The pop-up's and open card's title: what the tool wants to run, else Re: the session's prompt, else its branch. */
export function askTitle(ask: AskView): string {
  if (ask.kind === 'permission') return `Wants to run ${ask.tool ?? 'a tool'}`;
  if (ask.prompt !== null) return `Re: ${ask.prompt}`;
  return ask.branch || 'detached';
}

/** The rail badge: open Asks across every repo. A timed-out question can't be answered here, so it doesn't count. */
export function openAskCount(board: Board | null): number {
  return board?.repos.reduce((sum, row) => sum + (row.asks ?? []).filter((ask) => ask.state === 'open').length, 0) ?? 0;
}

/** One line of the open card's Moving: an Actions run, a pipeline or a walk. */
export interface MovingLine {
  kind: 'run' | 'pipeline' | 'walk';
  state: 'running' | 'queued' | 'waiting' | 'failed';
  name: string;
  words: string;
  /** The run's or pipeline's own page, when the feed gives one: what tells two lines alike apart. */
  url?: string;
}

/**
 * What moves in a repo, for the open card: its Actions runs (queued, running, and the latest failed), its pipelines
 * that are deploying, waiting on an approval or failed, and its walks not yet signed off (#49), when Wren watches it.
 */
export function movingFor(feeds: OpsFeeds, repo: string, walks: WalkView[] = []): MovingLine[] {
  const github = feedFor(feeds.github, repo, { runs: [], passed: null });
  const aws = feedFor(feeds.aws, repo, NO_PIPELINES);
  const runs: MovingLine[] =
    github.status === 'notConnected'
      ? []
      : github.data.runs.map((run) => ({
          kind: 'run',
          state: run.status,
          name: run.workflow,
          words: `${run.branch} · ${
            run.status === 'queued' ? 'Queued' : run.status === 'running' ? `Running${run.step ? `: ${run.step.name}` : ''}` : `Failed${run.step ? ` at ${run.step.name}` : ''}`
          }`,
          url: run.url,
        }));
  const pipelines: MovingLine[] = [];
  if (aws.status !== 'notConnected') {
    for (const pipeline of aws.data.pipelines) {
      const running = pipeline.status === 'running' || (!pipeline.status && pipeline.stages.some((stage) => stage.state === 'running'));
      if (running) {
        const stage = pipeline.stages.find((candidate) => candidate.state === 'running');
        const where = pipeline.stageNumber ? `, ${pipeline.stageNumber} of ${pipeline.stages.length}` : '';
        pipelines.push({ kind: 'pipeline', state: 'running', name: pipeline.name, words: `Deploying: ${stage?.name ?? 'a stage'}${where}`, url: pipeline.url });
      } else if (pipeline.status === 'waiting') {
        pipelines.push({ kind: 'pipeline', state: 'waiting', name: pipeline.name, words: 'Waiting on approval', url: pipeline.url });
      } else if (pipeline.status === 'failed') {
        pipelines.push({ kind: 'pipeline', state: 'failed', name: pipeline.name, words: `Failed at ${pipeline.failedStage ?? 'a stage'}`, url: pipeline.url });
      }
    }
  }
  const walking: MovingLine[] = isWatched(feeds, repo)
    ? walks
        .filter((walk) => walk.stage !== 'signed-off')
        .map((walk) => {
          const { state, word, detail } = walkWords(walk);
          return { kind: 'walk', state: state === 'waiting' ? 'waiting' : 'running', name: walkName(walk), words: detail ? `${word}, ${detail}` : word };
        })
    : [];
  return [...runs, ...pipelines, ...walking];
}
