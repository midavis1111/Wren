import { STATE_LABELS, type Board, type FailureView, type RepoRow, type SessionView } from './sessionBoard';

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
    // Within a state, the one that entered it last first (#60): steady, as a tool call never moves a card.
    .sort((a, b) => RANK[a.shown] - RANK[b.shown] || Date.parse(shownSince(b)) - Date.parse(shownSince(a)));
}

/**
 * A repo column's order with nested sessions under their parents: a child right after its parent's card, or after that
 * parent's last child already placed; a grandchild after its own parent. A child whose parent isn't in the list keeps
 * its own place. Otherwise the order given holds.
 */
export function nestedOrder(items: ShownSession[]): ShownSession[] {
  const ids = new Set(items.map((item) => item.session.id));
  const parentOf = (item: ShownSession) => {
    const id = item.session.parent?.id;
    return id && id !== item.session.id && ids.has(id) ? id : null;
  };
  const children = new Map<string, ShownSession[]>();
  for (const item of items) {
    const parent = parentOf(item);
    if (parent) children.set(parent, [...(children.get(parent) ?? []), item]);
  }
  const placed: ShownSession[] = [];
  const seen = new Set<string>();
  const place = (item: ShownSession) => {
    if (seen.has(item.session.id)) return;
    seen.add(item.session.id);
    placed.push(item);
    for (const child of children.get(item.session.id) ?? []) place(child);
  };
  for (const item of items) if (!parentOf(item)) place(item);
  // Sessions that name each other as parents: left where they were rather than dropped.
  for (const item of items) place(item);
  return placed;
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
    // A repo on the board for a walk alone (#49) has no session to show: its walk line, on the Edge, is its only sign.
    if (row.sessions.length === 0) continue;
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

/**
 * What a session is called on screen (#53): its own title, which stays put from turn to turn. Never its task step or
 * its latest prompt, which change every turn.
 */
export function sessionTitle(session: SessionView): string {
  return session.title || 'Untitled session';
}

/** A session's last line: what Mike last typed, or another session's message named as one. */
export type LastPromptLine = { kind: 'you'; text: string } | { kind: 'peer' };

/**
 * The last line under a session (#53): Mike's last prompt, or "another session's message" when that was its newest turn
 * (walk item 7). Raw system text never shows: a message saved raw before the server set those aside is named as one,
 * and any other tag the desktop app wraps a turn in shows nothing.
 */
export function lastPromptLine(session: SessionView): LastPromptLine | null {
  // The newest turn was another session's message: that is the last line, even with no prompt of Mike's at all.
  if (session.lastTurnPeer) return { kind: 'peer' };
  const prompt = session.lastPrompt?.trim();
  // A side session Mike never typed to was started by another session's brief, its only turn so far.
  if (!prompt) return session.parent ? { kind: 'peer' } : null;
  if (prompt.startsWith('<cross-session-message') || prompt.startsWith('Another Claude session sent a message:')) return { kind: 'peer' };
  if (/^<(?:task-notification|side-sessions-event|agent-message|scheduled-task|system-reminder)[\s>]/.test(prompt)) return null;
  return { kind: 'you', text: prompt };
}

/**
 * What Claude wrote, as plain text (walk item 9): a markdown link shows its text, and bold, italic and code marks come
 * off with their text kept. A lone star or underscore ("2 * 3", snake_case) and brackets with no link stay as written.
 */
export function plainText(markdown: string): string {
  return markdown
    .replace(/\[([^\]\n]+)\]\(([^)\s]+)\)/g, '$1')
    .replace(/`([^`\n]+)`/g, '$1')
    .replace(/\*\*([^*\n]+)\*\*/g, '$1')
    .replace(/__([^_\n]+)__/g, '$1')
    .replace(/(^|[\s(])\*([^*\s][^*\n]*?)\*(?=[\s.,;:!?)]|$)/g, '$1$2')
    .replace(/(^|[\s(])_([^_\s][^_\n]*?)_(?=[\s.,;:!?)]|$)/g, '$1$2');
}

/** The gap between the strip's columns, and the width of its "+N more" button. */
export const COLUMN_GAP = 14;
export const MORE_WIDTH = 72;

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
  /** The run's own page on GitHub. */
  url?: string;
  /** How many passing runs usualSeconds comes from; 0 with none. */
  usualRuns?: number;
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
  /** The pipeline's page in the AWS console. */
  url?: string;
  /** Where its Elastic Beanstalk deploy stands; absent or null for a pipeline that deploys another way, or before it starts. */
  deploy?: BeanstalkDeploy | null;
  /**
   * Not a pipeline run: Beanstalk updating the pipeline's environment by itself (a config change from the Console or
   * the EB CLI), shown on the pipeline while it runs, with no stages or commit.
   */
  configUpdate?: boolean;
}

/** Where a pipeline's Elastic Beanstalk deploy stands (#65). */
export interface BeanstalkDeploy {
  /** The Beanstalk environment, "LaurensHope-Production-2025". */
  environment: string;
  /** The step it is on, counted from 1. */
  step: number;
  /** "Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete"; "New server" on a single server. */
  stepName: string;
  /** 5, or 4 for a single-server environment. */
  steps: number;
  /** New servers healthy (#67); null when not known. */
  healthy?: number | null;
  /** How many servers served when the update started (#67); null when not known. */
  target?: number | null;
  /** Old servers shut down since step 4 started (#67); null before it. */
  shutDown?: number | null;
  /** The estimated finish (#69), ISO; null when there's too little history, or once failed or complete. */
  finishAt?: string | null;
  /** True when it failed at `step`; the old servers are still live (#71). */
  failed?: boolean;
  /** A failed deploy's first error, whole: the normal page shortens it and shows it all on hover. */
  error?: string | null;
  /** When Beanstalk logged the update starting, ISO. */
  startedAt?: string | null;
  /** When it completed or failed, ISO; null while it runs. */
  finishedAt?: string | null;
}

/**
 * Beanstalk's error as the normal page shows it (Design's board 4): the first sentence, without the "[Instance: …]" it
 * starts with or the "[ErrorCode: …]" it ends with. The whole message goes on hover.
 */
export function shortDeployError(error: string): string {
  const plain = error
    .replace(/\[(Instance|ErrorCode):[^\]]*\]/g, '')
    .replace(/\s+/g, ' ')
    .replace(/\s+([.,])/g, '$1')
    .trim();
  const end = plain.search(/[.!?](\s|$)/);
  return end < 0 ? plain : plain.slice(0, end + 1);
}

/**
 * Which servers a deploy's marks stand for (Design's boards 3 and 6), only on the two steps that work through several
 * servers: step 2's new servers (up, the next one coming, the rest waiting) and step 4's old ones (gone, or still
 * there). None on a single-server deploy, or before its counts are known.
 */
export function deployMarks(deploy: BeanstalkDeploy): ('up' | 'next' | 'waiting' | 'gone' | 'old')[] | null {
  const target = deploy.target ?? 0;
  if (deploy.failed || deploy.steps !== 5 || target < 2) return null;
  const marks = Array.from({ length: target }, (_, index) => index);
  if (deploy.step === 2 && deploy.healthy != null) {
    return marks.map((index) => (index < deploy.healthy! ? 'up' : index === deploy.healthy ? 'next' : 'waiting'));
  }
  if (deploy.step === 4 && deploy.shutDown != null) return marks.map((index) => (index < deploy.shutDown! ? 'gone' : 'old'));
  return null;
}

/** Whether a deploy has finished well: on its last step and not failed. */
export const deployComplete = (deploy: BeanstalkDeploy) => !deploy.failed && deploy.step >= deploy.steps;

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
