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
 * A source Ops reads, other than Claude sessions. Not connected until it is built; then live while fresh, and
 * stale once its last read is older than it should be.
 */
export type Feed<T> = { status: 'notConnected' } | { status: 'connected'; readAt: string; data: T };

/** GitHub is polled about once a minute; AWS the same. A read older than this is stale. */
export const STALE_AFTER_MS = 3 * 60_000;

export function isStale(feed: Feed<unknown>, now: Date): boolean {
  return feed.status === 'connected' && now.getTime() - new Date(feed.readAt).getTime() > STALE_AFTER_MS;
}

export interface ActionsRun {
  workflow: string;
  branch: string;
  status: 'failed' | 'running' | 'queued';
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

export interface ActionsData {
  runs: ActionsRun[];
  /** Recent runs that passed, summed up in one line. */
  passed: { count: number; branch: string } | null;
}

export type StageName = 'Source' | 'Build' | 'Staging' | 'Approval' | 'Production';
export const STAGES: StageName[] = ['Source', 'Build', 'Staging', 'Approval', 'Production'];

export interface PipelineStage {
  name: StageName;
  state: 'done' | 'running' | 'waiting' | 'failed' | 'notStarted' | 'notReached';
  /** How long it took, or has been in this state, in seconds. */
  seconds: number | null;
}

export interface PipelineRun {
  name: string;
  /** The change it's deploying, its commit, and when it started. */
  title: string;
  commit: string;
  startedAt: string;
  stages: PipelineStage[];
}

/** The sources Ops shows beside Claude sessions. None is built yet, so each reads Not connected yet. */
export interface OpsFeeds {
  localGit: Feed<never>;
  github: Feed<Record<string, ActionsData>>;
  aws: Feed<Record<string, PipelineRun[]>>;
}

export const NOT_CONNECTED: OpsFeeds = {
  localGit: { status: 'notConnected' },
  github: { status: 'notConnected' },
  aws: { status: 'notConnected' },
};

/** A repo's slice of a connected feed; repos the feed knows nothing about get the empty value. */
export function feedFor<T>(feed: Feed<Record<string, T>>, repo: string, empty: T): Feed<T> {
  return feed.status === 'notConnected' ? feed : { status: 'connected', readAt: feed.readAt, data: feed.data[repo] ?? empty };
}
