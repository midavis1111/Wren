import type { Board } from './sessionBoard';
import { planOps, type ActionsData, type Feed, type LocalGitRepo, type OpsFeeds, type PipelineData, type PipelineRun } from './opsModel';

/**
 * The path of work and the dashboard's busy and quiet repos (#33), from every source at once: Local git, GitHub and
 * AWS. Pure functions, so the rules are tested without a browser.
 */

/** One step of a piece of work's path, as a stage box draws it. */
export interface PathStep {
  name: string;
  /** work: uncommitted or unpushed work waiting on Mike, drawn as not reached (the empty ring) with ink text, never as running. */
  state: 'done' | 'running' | 'waiting' | 'work' | 'failed' | 'notStarted' | 'notReached' | 'notConnected';
  words: string;
}

const DAY_MS = 24 * 60 * 60 * 1000;

/** A repo's entry in a source's data, matched without regard to case (sessions and Settings may spell it differently). */
function entry<T>(data: Record<string, T>, repo: string): T | undefined {
  return data[repo] ?? Object.entries(data).find(([name]) => name.toLowerCase() === repo.toLowerCase())?.[1];
}

function read<T>(feed: Feed<Record<string, T>>, repo: string): { feed: 'notConnected' | 'broken' | 'read'; data: T | undefined } {
  if (feed.status === 'notConnected') return { feed: 'notConnected', data: undefined };
  if (feed.status === 'broken') return { feed: 'broken', data: undefined };
  return { feed: 'read', data: entry(feed.data, repo) };
}

const CANT_READ: Omit<PathStep, 'name'> = { state: 'notConnected', words: 'Can’t read' };
const NOT_CONNECTED: Omit<PathStep, 'name'> = { state: 'notConnected', words: 'Not connected yet' };

/** The GitHub run on a branch, as a step: running, failed or passed, from the run list and then the finished runs. */
function runStep(actions: ActionsData | undefined, branch: string): Omit<PathStep, 'name'> | null {
  const live = actions?.runs.find((run) => run.branch === branch);
  if (live) return live.status === 'failed' ? { state: 'failed', words: 'Failed' } : { state: 'running', words: live.status === 'queued' ? 'Queued' : 'Running' };
  const finished = (actions?.finished ?? []).filter((run) => run.branch === branch).sort((a, b) => b.at.localeCompare(a.at));
  if (finished.length === 0) return null;
  return finished.some((run) => !run.passed) ? { state: 'failed', words: 'Failed' } : { state: 'done', words: 'Passed' };
}

/** The bound pipeline's latest run, as a step. */
function pipelineStep(run: PipelineRun): Omit<PathStep, 'name'> {
  switch (run.status) {
    case 'running':
      return { state: 'running', words: run.stageNumber ? `Deploying, ${run.stageNumber} of ${run.stages.length}` : 'Deploying' };
    case 'waiting':
      return { state: 'waiting', words: 'Waiting on approval' };
    case 'failed':
      return { state: 'failed', words: run.failedStage ? `Failed at ${run.failedStage}` : 'Failed' };
    case 'succeeded':
      return { state: 'done', words: 'Deployed' };
    default:
      return { state: 'notStarted', words: 'Stopped' };
  }
}

/**
 * A branch's path after Claude: pushed, its own CI run, then one step per deploy branch, each done once the branch's
 * commits are on it and what runs there (its bound pipeline, else its GitHub run) has passed. A repo that never
 * deploys ends at pushed.
 */
export function pathOfWork(feeds: OpsFeeds, repo: string, branch: string): PathStep[] {
  const git = read<LocalGitRepo>(feeds.localGit, repo);
  const github = read<ActionsData>(feeds.github, repo);
  const local = git.data;
  // A source can't be read for this repo when the whole source is broken, or only this repo's account is.
  const githubBroken = github.feed === 'broken' || github.data?.status === 'broken';
  // The pipelines from AWS's last read, kept while it is broken, say which deploy branches depend on AWS.
  const awsLast = feeds.aws.status === 'notConnected' ? undefined : entry(feeds.aws.data, repo);
  const awsBroken = feeds.aws.status === 'broken' || awsLast?.status === 'broken';
  const folder = local?.folders.find((candidate) => candidate.branch === branch && !candidate.missing);

  const pushed: PathStep =
    git.feed === 'notConnected'
      ? { name: 'Pushed', ...NOT_CONNECTED }
      : git.feed === 'broken'
        ? { name: 'Pushed', ...CANT_READ }
        : !folder
          ? { name: 'Pushed', state: 'notStarted', words: 'Not on this PC' }
          : folder.unpushed > 0
            ? { name: 'Pushed', state: 'work', words: `${folder.unpushed} unpushed` }
            : folder.uncommitted > 0
              ? { name: 'Pushed', state: 'work', words: `${folder.uncommitted} uncommitted` }
              : { name: 'Pushed', state: 'done', words: 'Pushed' };
  if (local && local.deploys === false) return [pushed];

  const deployBranches = local?.deployBranches ?? [];
  const steps: PathStep[] = [pushed];
  if (!deployBranches.includes(branch)) {
    const own = github.feed === 'notConnected' ? NOT_CONNECTED : githubBroken ? CANT_READ : (runStep(github.data, branch) ?? { state: 'notStarted' as const, words: 'No run' });
    steps.push({ name: 'Actions', ...own });
  }

  for (const target of deployBranches) {
    // Uncommitted work is on no branch yet: a new branch with no commits of its own is level with the deploy
    // branch it was cut from, but its work hasn't reached it.
    const merged = target === branch || (!!folder && folder.uncommitted === 0 && (folder.mergedInto ?? []).includes(target));
    if (!folder && target !== branch) {
      steps.push({ name: `On ${target}`, state: 'notStarted', words: 'Can’t tell' });
      continue;
    }
    if (!merged) {
      steps.push({ name: `On ${target}`, state: 'notReached', words: 'Not reached' });
      continue;
    }
    const pipeline = awsLast?.pipelines.find((run) => run.branch === target);
    if (pipeline) {
      steps.push({ name: `On ${target}`, ...(awsBroken ? CANT_READ : pipelineStep(pipeline)) });
      continue;
    }
    // No pipeline on it: its GitHub run says how it went, or that it merged with nothing run.
    if (githubBroken) {
      steps.push({ name: `On ${target}`, ...CANT_READ });
      continue;
    }
    const run = runStep(github.data, target);
    steps.push({ name: `On ${target}`, ...(run ?? { state: 'done', words: 'Merged' }) });
  }
  return steps;
}

/** Branches with work in play but no live session: unpushed work on this PC, or a GitHub run in the last day. Deploy branches aren't work. */
export function branchesInPlay(feeds: OpsFeeds, repo: string, now: Date, withSessions: Set<string>): string[] {
  const local = read<LocalGitRepo>(feeds.localGit, repo).data;
  const actions = read<ActionsData>(feeds.github, repo).data;
  const deploy = new Set(local?.deployBranches ?? []);
  const found: string[] = [];
  const add = (branch: string) => {
    if (branch && !deploy.has(branch) && !withSessions.has(branch) && !found.includes(branch)) found.push(branch);
  };
  for (const folder of local?.folders ?? []) if (!folder.missing && folder.unpushed > 0) add(folder.branch);
  for (const run of actions?.runs ?? []) if (now.getTime() - new Date(run.startedAt).getTime() < DAY_MS) add(run.branch);
  for (const run of actions?.finished ?? []) if (now.getTime() - new Date(run.at).getTime() < DAY_MS) add(run.branch);
  return found;
}

/** Why a repo with no live session is still busy: local work, or CI or a deploy in the last day. Empty when it is quiet. */
export function busyReasons(feeds: OpsFeeds, repo: string, now: Date): string[] {
  const within = (at: string | null | undefined) => !!at && now.getTime() - new Date(at).getTime() < DAY_MS;
  const reasons: string[] = [];
  const local = read<LocalGitRepo>(feeds.localGit, repo).data;
  const uncommitted = (local?.folders ?? []).reduce((sum, folder) => sum + folder.uncommitted, 0);
  const unpushed = Math.max(0, ...(local?.folders ?? []).map((folder) => folder.unpushed));
  if (uncommitted > 0) reasons.push(`${uncommitted} uncommitted`);
  if (unpushed > 0) reasons.push(`${unpushed} unpushed`);

  const actions = read<ActionsData>(feeds.github, repo).data;
  if (actions?.runs.some((run) => run.status !== 'failed')) reasons.push('CI running');
  else if (actions?.runs.some((run) => run.status === 'failed' && within(run.startedAt))) reasons.push('CI failed');
  else if (actions?.finished?.some((run) => within(run.at))) reasons.push('CI ran');

  const pipelines = read<PipelineData>(feeds.aws, repo).data?.pipelines ?? [];
  if (pipelines.some((run) => run.status === 'running')) reasons.push('deploying');
  else if (pipelines.some((run) => run.status === 'waiting')) reasons.push('waiting on approval');
  else if (pipelines.some((run) => run.status === 'failed' && within(run.finishedAt ?? run.startedAt))) reasons.push('deploy failed');
  else if (pipelines.some((run) => run.status === 'succeeded' && within(run.finishedAt))) reasons.push('deployed');
  return reasons;
}

export interface WatchedPlan {
  /** Repos with no live session but work, CI or a deploy in the last day, with why. */
  busy: { repo: string; reasons: string[] }[];
  /** Everything else, on the one "N quiet repos" line, with what it says about each. */
  quiet: { repo: string; words: string }[];
}

/**
 * Every repo not active on the board (no live session), from the board and every source's watched repos: busy if it
 * has local work, or CI or a deploy in the last 24 hours; quiet otherwise.
 */
export function planWatched(board: Board, feeds: OpsFeeds, now: Date): WatchedPlan {
  const plan = planOps(board);
  const active = new Set(plan.active.map((activity) => activity.repo.toLowerCase()));
  const names: string[] = [...plan.quiet];
  for (const feed of [feeds.localGit, feeds.github, feeds.aws] as Feed<Record<string, unknown>>[]) {
    if (feed.status === 'notConnected') continue;
    for (const name of Object.keys(feed.data)) if (!names.some((known) => known.toLowerCase() === name.toLowerCase())) names.push(name);
  }

  const busy: WatchedPlan['busy'] = [];
  const quiet: WatchedPlan['quiet'] = [];
  for (const repo of names) {
    if (active.has(repo.toLowerCase())) continue;
    const reasons = busyReasons(feeds, repo, now);
    if (reasons.length > 0) busy.push({ repo, reasons });
    else quiet.push({ repo, words: plan.quiet.includes(repo) ? 'no live sessions' : 'nothing in 24 hours' });
  }
  const byName = (a: { repo: string }, b: { repo: string }) => a.repo.localeCompare(b.repo);
  return { busy: busy.sort(byName), quiet: quiet.sort(byName) };
}
