import { STATE_LABELS, taskProgress, type Board, type FailureView, type RepoRow, type SessionView } from './sessionBoard';

/**
 * The Ops dashboard's view of the board, from Design's chosen "grouped by repo" boards: which repos have
 * something happening, in what order, and how the strip lays them out. Pure functions, so the rules are tested
 * without a browser.
 */

/** What a session shows as: its state, or Turn failed while its failure pop-up is up. */
export type ShownState = 'needsYou' | 'failed' | 'yourTurn' | 'working' | 'ended';

/** What a repo needs most, in the order Ops ranks repos: Needs you, then Turn failed, then Your turn, then Working. */
export type Need = Exclude<ShownState, 'ended'>;

const RANK: Record<ShownState, number> = { needsYou: 0, failed: 1, yourTurn: 2, working: 3, ended: 4 };

export const SHOWN_LABELS: Record<ShownState, string> = { ...STATE_LABELS, failed: 'Turn failed' };

export interface ShownSession {
  session: SessionView;
  shown: ShownState;
  /** The undismissed failure, for a Turn failed session. */
  failure: FailureView | null;
}

/** One piece of work: a branch, its GitHub issue and, when the issue names one, its Airtable ticket. */
export interface WorkItem {
  branch: string;
  issue: number | null;
  airtable: AirtableLink | null;
}

/** An Airtable ticket, read from the top of the issue or from the parent issue it links to. */
export interface AirtableLink {
  /** The record id as the issue gives it. */
  id: string;
  url: string;
  /** The parent issue it came from, when it wasn't on the issue itself. */
  fromParent: number | null;
}

export interface RepoActivity {
  repo: string;
  need: Need;
  /** The session that sets the repo's need: the longest waiting of its kind. */
  lead: ShownSession;
  /** Needs you first, then Turn failed, Your turn, Working, Ended. */
  sessions: ShownSession[];
  /** Each branch with a live session, in session order. */
  work: WorkItem[];
}

export interface OpsPlan {
  /** Repos with something happening, ranked by need. */
  active: RepoActivity[];
  /** Repos on the board with nothing live: they collapse to one Quiet line. */
  quiet: string[];
}

export function shownSessions(row: RepoRow, failures: FailureView[]): ShownSession[] {
  return row.sessions
    .map((session) => {
      const failure = failures.find((candidate) => candidate.sessionId === session.id) ?? null;
      // A failed turn leaves the session at Your turn; a new prompt or ask moves it on, pop-up or not.
      const shown: ShownState = failure && session.state === 'yourTurn' ? 'failed' : session.state;
      return { session, shown, failure: shown === 'failed' ? failure : null };
    })
    .sort((a, b) => RANK[a.shown] - RANK[b.shown]);
}

/** When a session entered what it shows: the failure's time for Turn failed. */
export function shownSince(item: ShownSession): string {
  return item.failure?.at ?? item.session.stateSince;
}

/** Which repos are active, and their order. Ties keep the server's order (by name), so columns don't jump around. */
export function planOps(board: Board): OpsPlan {
  const active: RepoActivity[] = [];
  const quiet: string[] = [];

  for (const row of board.repos) {
    const sessions = shownSessions(row, board.failures);
    const live = sessions.filter((item) => item.shown !== 'ended');
    if (live.length === 0) {
      quiet.push(row.repo);
      continue;
    }
    const need = live[0].shown as Need;
    // The longest waiting of the lead kind sets the time shown on the repo.
    const lead = live.filter((item) => item.shown === need).sort((a, b) => shownSince(a).localeCompare(shownSince(b)))[0];
    active.push({ repo: row.repo, need, lead, sessions, work: workItems(live) });
  }

  active.sort((a, b) => RANK[a.need] - RANK[b.need]);
  return { active, quiet };
}

function workItems(live: ShownSession[]): WorkItem[] {
  const seen = new Map<string, WorkItem>();
  for (const { session } of live) {
    if (!seen.has(session.branch)) seen.set(session.branch, { branch: session.branch, issue: session.issue, airtable: null });
  }
  return [...seen.values()];
}

/** How many sessions show Turn failed, across every repo. */
export function failedTurns(board: Board): number {
  return board.repos.reduce((sum, row) => sum + shownSessions(row, board.failures).filter((item) => item.shown === 'failed').length, 0);
}

export function issueUrl(repo: string, issue: number): string {
  return `https://github.com/${repo}/issues/${issue}`;
}

/** The drill-down's address: /ops?repo=owner%2Fname. */
export function repoHref(repo: string): string {
  return `/ops?repo=${encodeURIComponent(repo)}`;
}

/** What a session is called on screen: the step it's on, else what it was last asked, else its branch. */
export function sessionTitle(session: SessionView): string {
  return taskProgress(session.tasks)?.current ?? session.lastPrompt ?? (session.branch || 'detached');
}

// The strip: up to three repos get full columns; with more, repos that are only Working go slim. Full columns
// stay put and narrow (to FULL_MIN) to make room for slim ones beside them; the slim columns that don't fit sit
// in their own area behind a "+N more" button, which scrolls only that area. When the full columns don't all
// fit at FULL_MIN, the least urgent of them go slim too, keeping their state badge.
export const FULL_MIN = 520;
export const SLIM_WIDTH = 250;
export const COLUMN_GAP = 14;
export const MORE_WIDTH = 72;

export interface StripPlan {
  /** One per active repo, in rank order (full ones first: slim ones are only Working, or the least urgent). */
  kinds: ('full' | 'slim')[];
  /**
   * split: the full columns are fixed and only the slim area scrolls; fits counts the slim columns in view.
   * row: everything is one scrolling row (only when the width isn't known yet, or is too narrow for one full
   * column with a slim one beside it); fits counts the columns in view.
   */
  mode: 'split' | 'row';
  fits: number;
  /** Each full column's width in px, filling what's left; null when the width isn't known. */
  fullWidth: number | null;
  /** split only: the slim area's width in px. */
  slimArea: number | null;
}

/** How many columns are past what's in view at the start, behind "+N more". */
export function hiddenAtStart(plan: StripPlan): number {
  const slims = plan.kinds.filter((kind) => kind === 'slim').length;
  return plan.mode === 'split' ? slims - plan.fits : plan.kinds.length - plan.fits;
}

export function planStrip(active: RepoActivity[], width: number | null): StripPlan {
  // Repos that would like a full column: all of them up to three, else every one that isn't only Working. Ranked
  // by need, so they come first.
  const wantFull = active.filter((repo) => active.length <= 3 || repo.need !== 'working').length;
  const kindsFor = (fullCount: number) => active.map((_, index): 'full' | 'slim' => (index < fullCount ? 'full' : 'slim'));
  if (width === null || active.length === 0) return { kinds: kindsFor(wantFull), mode: 'row', fits: active.length, fullWidth: null, slimArea: null };

  // Full columns never scroll. When they don't all fit at FULL_MIN with at least one slim column beside them,
  // the least urgent go slim (Your turn, then Turn failed, then Needs you), until they do.
  for (let fullCount = wantFull; fullCount > 0; fullCount -= 1) {
    const plan = planSplit(kindsFor(fullCount), fullCount, width);
    if (plan) return plan;
  }
  return planRow(kindsFor(wantFull), width);
}

/** The full columns fixed at the left, the slim ones in their own area beside them; null if that doesn't fit. */
function planSplit(kinds: ('full' | 'slim')[], fullCount: number, width: number): StripPlan | null {
  const slimCount = kinds.length - fullCount;
  const span = (count: number, each: number) => (count === 0 ? 0 : count * each + COLUMN_GAP * (count - 1));
  const fullsAtMin = span(fullCount, FULL_MIN);
  if (fullsAtMin > width) return null;

  // Room beside the full columns at their narrowest.
  const room = width - fullsAtMin - (slimCount > 0 ? COLUMN_GAP : 0);
  let shown = slimCount;
  let button = 0;
  if (span(slimCount, SLIM_WIDTH) > room) {
    button = MORE_WIDTH + COLUMN_GAP;
    shown = Math.max(0, Math.floor((room - button + COLUMN_GAP) / (SLIM_WIDTH + COLUMN_GAP)));
  }
  if (slimCount > 0 && shown === 0) return null;

  const slimArea = span(shown, SLIM_WIDTH);
  const left = width - slimArea - (slimArea > 0 ? COLUMN_GAP : 0) - button - COLUMN_GAP * (fullCount - 1);
  return { kinds, mode: 'split', fits: shown, fullWidth: Math.max(FULL_MIN, Math.floor(left / fullCount)), slimArea };
}

/** Everything in one scrolling row, what doesn't fit off the right edge. */
function planRow(kinds: ('full' | 'slim')[], width: number): StripPlan {
  const widthOf = (kind: 'full' | 'slim') => (kind === 'full' ? FULL_MIN : SLIM_WIDTH);
  const used = (count: number) => kinds.slice(0, count).reduce((sum, kind) => sum + widthOf(kind), 0) + COLUMN_GAP * (count - 1);

  let fits = kinds.length;
  if (used(fits) > width) {
    // Room for the button too, once anything is off the edge.
    const room = width - MORE_WIDTH - COLUMN_GAP;
    fits = 1;
    while (fits < kinds.length && used(fits + 1) <= room) fits += 1;
  }

  const shownKinds = kinds.slice(0, fits);
  const fullCount = shownKinds.filter((kind) => kind === 'full').length;
  const reserve = fits < kinds.length ? MORE_WIDTH + COLUMN_GAP : 0;
  const slimTotal = shownKinds.filter((kind) => kind === 'slim').length * SLIM_WIDTH;
  const fullWidth = fullCount === 0 ? FULL_MIN : Math.max(FULL_MIN, Math.floor((width - reserve - slimTotal - COLUMN_GAP * (fits - 1)) / fullCount));
  return { kinds, mode: 'row', fits, fullWidth, slimArea: null };
}

/**
 * How far a polled source can be trusted, as the server decides it: fresh while its last good read is within two of
 * its own read intervals (20 sec for Local git, 30 sec for GitHub and AWS), stale after that.
 */
export type SourceState = 'fresh' | 'stale' | 'broken';

/**
 * A source Ops reads, other than Claude sessions: as the server sends it on the board stream, or Not connected
 * until it has read once. What it shows is from its last good read, whatever its state.
 */
export type Feed<T> =
  | { status: 'notConnected' }
  | {
      status: SourceState;
      /** When it entered its state, ISO 8601. */
      since: string;
      /** Its last good read; null when it has never read well. */
      readAt: string | null;
      /** Why it is broken; null otherwise. */
      problem: string | null;
      data: T;
    };

export function isStale(feed: Feed<unknown>): boolean {
  return feed.status === 'stale';
}

/** One folder of a watched repo, as Local git last read it. */
export interface LocalGitFolder {
  path: string;
  /** A short commit id when detached; empty for a missing folder. */
  branch: string;
  /** The main clone, not a worktree. */
  isMain: boolean;
  /** The folder is gone or won't read. */
  missing: boolean;
  uncommitted: number;
  /** Commits on no branch of origin, as last fetched. */
  unpushed: number;
  /** Against origin's first deploy branch as last fetched; null when never fetched. */
  ahead: number | null;
  behind: number | null;
  /** The deploy branches, as last fetched, that already have every commit on its branch; absent when not read. */
  mergedInto?: string[] | null;
  /** The folder isn't there any more: a deleted worktree, which is normal. A missing folder that isn't gone won't read. */
  gone?: boolean;
}

/** A watched repo's folders on this PC. */
export interface LocalGitRepo {
  repo: string;
  /** broken: a folder is there but won't read. A folder that is gone doesn't break it. */
  status: 'ok' | 'broken' | 'notOnPc';
  /** When it went broken. */
  since: string | null;
  /** What is broken, in a few words. */
  problem: string | null;
  /** The deploy branch ahead and behind count against. */
  against: string;
  /** When Mike last fetched; null when never. Wren never fetches. */
  lastFetchAt: string | null;
  /** Merged branches that could be cleaned up; null when unknown. */
  mergedBranches: number | null;
  folders: LocalGitFolder[];
  /** Its deploy branches in order: the path of work's steps. */
  deployBranches?: string[];
  /** A pipeline is bound to a deploy branch, or it has workflows; false means it never deploys. */
  deploys?: boolean;
}

/** Every polled source, as the board stream's `sources` event carries it; null until a source has read once. */
export interface Sources {
  localGit: Connected<Record<string, LocalGitRepo>> | null;
  github?: Connected<GitHubSource> | null;
  aws?: Connected<AwsSource> | null;
}

type Connected<T> = Exclude<Feed<T>, { status: 'notConnected' }>;

/** The feeds Ops shows, from the stream's sources; those not built or not read yet are Not connected yet. */
export function feedsFrom(sources: Sources | null): OpsFeeds {
  const github = sources?.github;
  const aws = sources?.aws;
  return {
    localGit: sources?.localGit ?? { status: 'notConnected' },
    github: github ? { ...github, data: github.data.repos } : { status: 'notConnected' },
    aws: aws ? { ...aws, data: aws.data.repos } : { status: 'notConnected' },
  };
}

/** The accounts the stream says are broken, sorted, as one key: Settings is read again when it changes. */
export function brokenAccountsKey(sources: Sources | null): string {
  const accounts = { ...(sources?.github?.data.accounts ?? {}), ...(sources?.aws?.data.accounts ?? {}) };
  return Object.entries(accounts)
    .filter(([, read]) => read.status === 'broken')
    .map(([id]) => id)
    .sort()
    .join(',');
}

export interface ActionsRun {
  workflow: string;
  branch: string;
  status: 'failed' | 'running' | 'queued';
  /** The job it is on, or failed in; null before one starts. */
  job?: string | null;
  /** The step it is on, or failed at. */
  step: { name: string; number: number; total: number } | null;
  /** ISO 8601: started, or queued. */
  startedAt: string;
  /** How long this workflow usually takes, in seconds; null with no history. */
  usualSeconds: number | null;
  /** How long a failed run ran, in seconds. */
  ranSeconds: number | null;
  /** The failure message, for a failed run. */
  failure: string | null;
}

/** The latest finished run of a workflow on a branch that matters. */
export interface FinishedRun {
  workflow: string;
  branch: string;
  passed: boolean;
  /** When it finished, ISO 8601. */
  at: string;
  headSha: string;
}

export interface ActionsData {
  /** Every queued or running run, then the latest failed ones on branches that matter. */
  runs: ActionsRun[];
  /** The latest finished runs that passed on branches that matter, summed up in one line. */
  passed: { count: number; branches: string[] } | null;
  /** Broken when its account, or the repo, can't be read; ok (or absent) otherwise. */
  status?: 'ok' | 'broken';
  problem?: string | null;
  /** The latest finished run of each workflow on each branch that matters. */
  finished?: FinishedRun[];
}

/** One GitHub account as the GitHub source last read with it. */
export interface AccountRead {
  status: SourceState;
  since: string;
  readAt: string | null;
  problem: string | null;
}

/** What the GitHub source sends: each watched repo's runs, and each account's state. */
export interface GitHubSource {
  repos: Record<string, ActionsData>;
  accounts: Record<string, AccountRead>;
}

export interface PipelineStage {
  /** The stage's name in the pipeline. */
  name: string;
  state: 'done' | 'running' | 'waiting' | 'failed' | 'notStarted' | 'notReached';
  /** How long it took, or has been in this state, in seconds. */
  seconds: number | null;
}

export interface PipelineRun {
  name: string;
  /** The deploy branch it is bound to. */
  branch?: string;
  /** running, waiting (on an approval), failed, succeeded, stopped or superseded. */
  status?: 'running' | 'waiting' | 'failed' | 'succeeded' | 'stopped' | 'superseded';
  /** The change it's deploying, its commit, and when it started; null when AWS doesn't say. */
  title: string | null;
  commit: string | null;
  startedAt: string;
  /** When it ended; null while it runs. */
  finishedAt?: string | null;
  /** The stage it is on, or failed at, counted from 1. */
  stageNumber?: number | null;
  /** Every stage, in order. */
  stages: PipelineStage[];
  failedStage?: string | null;
  /** The failed action's message. */
  error?: string | null;
  /** A failed build's last log lines. */
  logLines?: string[] | null;
}

/** A watched repo's bound pipelines, as the AWS source read them. */
export interface PipelineData {
  pipelines: PipelineRun[];
  /** Broken when its AWS account can't be read; ok (or absent) otherwise. */
  status?: 'ok' | 'broken';
  problem?: string | null;
}

/** What the AWS source sends: each watched repo's pipelines, and each account's state. */
export interface AwsSource {
  repos: Record<string, PipelineData>;
  accounts: Record<string, AccountRead>;
}

/** The empty pipeline data for a repo the AWS source knows nothing about. */
export const NO_PIPELINES: PipelineData = { pipelines: [] };

/** The sources Ops shows beside Claude sessions; one not built or not read yet reads Not connected yet. */
export interface OpsFeeds {
  localGit: Feed<Record<string, LocalGitRepo>>;
  github: Feed<Record<string, ActionsData>>;
  aws: Feed<Record<string, PipelineData>>;
}

export const NOT_CONNECTED: OpsFeeds = {
  localGit: { status: 'notConnected' },
  github: { status: 'notConnected' },
  aws: { status: 'notConnected' },
};

/**
 * A repo's slice of a connected feed; repos the feed knows nothing about get the empty value. Matched without
 * regard to case: a session and Settings may spell the repo differently.
 */
export function feedFor<T>(feed: Feed<Record<string, T>>, repo: string, empty: T): Feed<T> {
  if (feed.status === 'notConnected') return feed;
  const found = feed.data[repo] ?? Object.entries(feed.data).find(([name]) => name.toLowerCase() === repo.toLowerCase())?.[1];
  return { ...feed, data: found ?? empty };
}

/**
 * A repo has no pipeline at all: Local git says it never deploys, or AWS has read and has no entry for it (the AWS
 * source reads only repos with an AWS account and a pipeline bound to one of their deploy branches). A repo with an
 * AWS entry but no runs has a pipeline bound that hasn't run: it keeps its section, saying nothing is deploying.
 */
export function hasNoPipelines(feeds: OpsFeeds, repo: string): boolean {
  const local = localGitFor(feeds, repo);
  if (local && local.status !== 'notConnected' && local.data.deploys === false) return true;
  const aws = feeds.aws;
  return aws.status !== 'notConnected' && !Object.keys(aws.data).some((name) => name.toLowerCase() === repo.toLowerCase());
}

/** A repo's Local git, or null when Local git isn't connected or hasn't read it (it isn't watched). */
export function localGitFor(feeds: OpsFeeds, repo: string): Feed<LocalGitRepo> | null {
  const feed = feeds.localGit;
  if (feed.status === 'notConnected') return feed;
  const found = Object.entries(feed.data).find(([name]) => name.toLowerCase() === repo.toLowerCase())?.[1];
  return found ? { ...feed, data: found } : null;
}
