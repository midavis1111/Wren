import { TIME_ZONE, formatClock } from './time';

/**
 * Settings, from Design's chosen boards (round 3): the accounts Ops reads with, the repos it watches, and what
 * it found on this PC. The shapes are what GET /api/settings answers (settingsApi.ts has the whole contract);
 * the rules here are pure, so they are tested without a browser.
 */

export type Provider = 'github' | 'aws';

export const PROVIDER_NAMES: Record<Provider, string> = { github: 'GitHub', aws: 'AWS' };

/** Why a failing account fails. */
export type FailingReason = 'signedOut' | 'unreachable' | 'accessDenied' | 'badToken' | 'profileNotFound';

export type Health =
  | { state: 'ok' }
  | { state: 'expiringSoon'; expiresAt: string }
  | { state: 'expired'; since: string }
  | { state: 'failing'; since: string; reason: FailingReason };

interface AccountBase {
  id: string;
  name: string;
  health: Health;
  /** ISO 8601, as are all times here. */
  checkedAt: string;
  /** The last check that passed; null if none ever has. */
  lastGoodAt: string | null;
}

/** A GitHub account: a read-only token. The token itself never leaves the server, only its last four. */
export interface GitHubAccount extends AccountBase {
  provider: 'github';
  login: string;
  owner: string;
  tokenLast4: string;
  /** What it may read: contents, actions, issues, deployments. */
  permissions: string[];
  expiresAt: string | null;
  repoCount: number;
}

/** An AWS account: a profile already on this PC (Wren keeps no keys). */
export interface AwsAccount extends AccountBase {
  provider: 'aws';
  profile: string;
  profileKind: 'sso' | 'keys';
  region: string;
  /** Twelve digits, no spaces. */
  accountNumber: string;
  signedInAs: string;
  pipelineCount: number;
  pipelinesOnWatched: number;
  /** When an SSO sign-in ends; null for access keys. */
  signInEndsAt: string | null;
}

export type Account = GitHubAccount | AwsAccount;

export interface PipelineInfo {
  name: string;
  stages: number;
  /** One of its stages waits for Mike's approval. */
  approval: boolean;
}

export interface DeployBranch {
  name: string;
  exists: boolean;
  lastPushAt: string | null;
  /** The GitHub Actions workflow files that run on it. */
  workflows: string[];
  /** The AWS pipeline that watches it; null when nothing deploys from it (CI only). */
  pipeline: PipelineInfo | null;
}

/** A pipeline the check found for a watched repo. */
export interface FoundPipeline extends PipelineInfo {
  /** The branch its source action builds. */
  branch: string;
  /** Mike left it out: it binds to no deploy branch, and stays out across checks. */
  leftOut: boolean;
}

export interface PipelineCheckFailure {
  reason: FailingReason;
  /** The AWS action that failed, "codepipeline:GetPipeline"; null when none was reached. */
  action: string | null;
  at: string;
}

export interface Workflow {
  file: string;
  name: string;
  /** "every branch", "master, staging", "schedule · 2:00 AM CT". */
  runsOn: string;
}

export interface WatchedRepo {
  /** As Ops names it. */
  repo: string;
  /** owner/name on GitHub. */
  fullName: string;
  githubAccountId: string;
  awsAccountId: string | null;
  /** Mike set its AWS account, or chose None: with none, Wren doesn't look for its pipelines. Absent: false. */
  awsChosen?: boolean;
  /** The pattern work branches match, "issue-*". */
  workBranches: string;
  /** In order: work moves left to right. */
  deployBranches: DeployBranch[];
  workflows: Workflow[];
  /** Its workflows were listed and there are none ("no CI"); false until they have been listed. */
  noCi?: boolean;
  /** When the last pipeline check that passed ran. */
  pipelinesCheckedAt: string | null;
  /** Every pipeline whose source is this repo, left out ones included; each binds to the deploy branch it builds. */
  pipelines?: FoundPipeline[];
  /** The last pipeline check failed: the pipelines above are from the last one that passed. Null when it passed. */
  pipelineCheckFailed?: PipelineCheckFailure | null;
  /** Its GitHub account no longer lists it (or is gone): flagged "can't be read", not dropped. */
  cantRead?: boolean;
  /** Where it is on this PC; null when Wren didn't find it. */
  folder: { path: string; branch: string } | null;
  /** Its other folders on this PC: worktrees of the main clone. */
  worktrees?: { path: string; branch: string }[];
  /** The folders Mike cleared, which Wren never matches again. */
  clearedFolders?: string[];
  readAt: string | null;
}

export interface Settings {
  checkedAt: string | null;
  accounts: Account[];
  watched: WatchedRepo[];
  onThisPc: { sessions: { hookInstalledAt: string | null }; roots: string[] };
  /** How many repos the accounts can see, watched or not. */
  candidateCount: number;
}

/** What GET /api/settings means by 404 today: nothing is connected (the server side isn't built yet). */
export const EMPTY_SETTINGS: Settings = {
  checkedAt: null,
  accounts: [],
  watched: [],
  onThisPc: { sessions: { hookInstalledAt: null }, roots: [] },
  candidateCount: 0,
};

/** A repo an account can see, on the Pick repos page. */
export interface Candidate {
  repo: string;
  fullName: string;
  pushedAt: string;
  onThisPc: boolean;
  pipelines: number;
  /** Already a watched repo. */
  watched?: boolean;
}

export interface CandidateGroup {
  accountId: string;
  owner: string;
  readAt: string | null;
  repos: Candidate[];
}

export interface AwsProfile {
  name: string;
  kind: 'sso' | 'keys';
  account: string;
  region: string;
}

/** A check that runs on the server and is polled: adding an account, or replacing its token or profile. */
export type CheckStep = { text: string; state: 'done' | 'running' | 'pending' };

export type GitHubFailure =
  | { kind: 'badToken' }
  | { kind: 'expired'; endedAt: string }
  | { kind: 'missingPermissions'; missing: string[] }
  | { kind: 'canWrite'; write: string[] }
  | { kind: 'unreachable' };

export type AwsFailure =
  | { kind: 'noProfiles' }
  /** The chosen profile isn't in the AWS config on this PC (#23). */
  | { kind: 'profileNotFound'; profile: string }
  | { kind: 'signedOut'; profile: string; since: string }
  | { kind: 'accessDenied'; action: string }
  | { kind: 'noPipelines'; region: string; other?: { region: string; count: number } }
  | { kind: 'unreachable' };

export type CheckFailure = GitHubFailure | AwsFailure;

export type CheckResult =
  | { state: 'running'; steps: CheckStep[] }
  | { state: 'ok'; account: Account }
  | { state: 'failed'; failure: CheckFailure };

// ---------- Words and times ----------

const DAY_MS = 86_400_000;

/** Expiring soon: within this many days, as the boards draw it (Design, Settings walk round 1). */
export const EXPIRING_DAYS = 7;

/** Settings' ages: "12 sec", "5 min", "3 h", "2 days" (under two weeks), "3 weeks" (under nine), "2 months". */
export function formatLongAge(milliseconds: number): string {
  const seconds = Math.max(0, Math.floor(milliseconds / 1000));
  if (seconds < 60) return `${seconds} sec`;
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h`;
  const days = Math.floor(hours / 24);
  if (days < 14) return days === 1 ? '1 day' : `${days} days`;
  const weeks = Math.floor(days / 7);
  if (weeks < 9) return `${weeks} weeks`;
  const months = Math.max(2, Math.floor(days / 30));
  return `${months} months`;
}

/** How long ago an ISO time was, as formatLongAge: "2 days". */
export function ageOf(iso: string, now: Date): string {
  return formatLongAge(now.getTime() - new Date(iso).getTime());
}

/** How long until an ISO time: "in 88 days" reads `in ${untilOf(...)}`. */
export function untilOf(iso: string, now: Date): string {
  return formatLongAge(new Date(iso).getTime() - now.getTime());
}

const yearOf = new Intl.DateTimeFormat('en-US', { year: 'numeric', timeZone: TIME_ZONE });
const monthDay = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', timeZone: TIME_ZONE });
const monthDayYear = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric', timeZone: TIME_ZONE });

/** A day in Central: "Nov 30", with the year when it isn't this year: "Feb 28, 2027". */
export function formatDay(iso: string, now: Date): string {
  const date = new Date(iso);
  return yearOf.format(date) === yearOf.format(now) ? monthDay.format(date) : monthDayYear.format(date);
}

/** A day and clock time in Central: "Nov 30, 2:10 PM CT". */
export function formatDayTime(iso: string, now: Date): string {
  return `${formatDay(iso, now)}, ${formatClock(new Date(iso))}`;
}

/** "4821 0937 1156". */
export function formatAccountNumber(digits: string): string {
  return digits.replace(/(\d{4})(?=\d)/g, '$1 ');
}

/** A pasted token, never shown whole: its first 16 and last 4 characters. */
export function maskToken(token: string): string {
  return `${token.slice(0, 16)}…••••••••…${token.slice(-4)}`;
}

const NAME_WORDS = ['work', 'personal'];

/**
 * The new account's Name field starts empty, with this as its placeholder: "GitHub · work", else
 * "GitHub · personal"; never a name already in use, so with both taken there is none.
 */
export function accountNamePlaceholder(provider: Provider, accounts: Account[]): string {
  const used = new Set(accounts.map((account) => account.name));
  const prefix = PROVIDER_NAMES[provider];
  const word = NAME_WORDS.find((candidate) => !used.has(`${prefix} · ${candidate}`));
  return word ? `${prefix} · ${word}` : '';
}

/**
 * The name the server gives an account added with Name left empty, from what its check found:
 * "GitHub · mdavis-lh", or "AWS · " and the profile. If that is in use, the owner or region goes after
 * it ("GitHub · mdavis-lh in laurens-hope", "AWS · lh-prod in us-east-2"); never a number.
 */
export function nameFromCheck(found: { provider: 'github'; login: string; owner: string } | { provider: 'aws'; profile: string; region: string }, accounts: Account[]): string {
  const used = new Set(accounts.map((account) => account.name));
  const base = found.provider === 'github' ? `GitHub · ${found.login}` : `AWS · ${found.profile}`;
  if (!used.has(base)) return base;
  return `${base} in ${found.provider === 'github' ? found.owner : found.region}`;
}

/** "midavis1111/MorningWord" reads "MorningWord". */
export function shortRepo(repo: string): string {
  return repo.slice(repo.lastIndexOf('/') + 1);
}

/** "a, b and c". */
export function joinAnd(items: string[]): string {
  if (items.length <= 1) return items.join('');
  return `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}`;
}

/** "MorningWord’s and Vermeer’s". */
export function possessives(repos: string[]): string {
  return joinAnd(repos.map((repo) => `${shortRepo(repo)}’s`));
}

export const plural = (count: number, one: string, many = `${one}s`) => `${count} ${count === 1 ? one : many}`;

// ---------- Accounts and repos ----------

export type AccountState = 'ok' | 'expiringSoon' | 'expired' | 'failing';

/** Expired or failing: Ops can't read with it. */
export function isBroken(account: Account): boolean {
  return account.health.state === 'expired' || account.health.state === 'failing';
}

/** When an account's token runs out, for an expiring one. */
export function expiresAt(account: Account): string | null {
  if (account.health.state === 'expiringSoon') return account.health.expiresAt;
  return account.provider === 'github' ? account.expiresAt : null;
}

/** The server's health, with an OK GitHub token that ends within EXPIRING_DAYS read as expiring soon. */
export function accountState(account: Account, now: Date): AccountState {
  if (account.health.state !== 'ok') return account.health.state;
  const ends = expiresAt(account);
  if (ends && new Date(ends).getTime() - now.getTime() < EXPIRING_DAYS * DAY_MS) return 'expiringSoon';
  return 'ok';
}

/**
 * An OK GitHub token whose end has passed since its last check is expired, from its end: the server only says
 * so at the next check, and until then it would read as expiring soon, "in 0 sec".
 */
export function markExpired(settings: Settings, now: Date): Settings {
  const ended = (account: Account) =>
    account.provider === 'github' && account.health.state === 'ok' && account.expiresAt !== null && new Date(account.expiresAt).getTime() <= now.getTime();
  if (!settings.accounts.some(ended)) return settings;
  return {
    ...settings,
    accounts: settings.accounts.map((account): Account =>
      ended(account) && account.provider === 'github' ? { ...account, health: { state: 'expired', since: account.expiresAt! } } : account,
    ),
  };
}

/** Since when a broken account has been broken. */
export function brokenSince(account: Account): string | null {
  return account.health.state === 'expired' || account.health.state === 'failing' ? account.health.since : null;
}

/** The watched repos an account feeds. */
export function watchedOn(account: Account, settings: Settings): WatchedRepo[] {
  return settings.watched.filter((repo) => (account.provider === 'github' ? repo.githubAccountId : repo.awsAccountId) === account.id);
}

export function findAccount(settings: Settings, id: string | null | undefined): Account | undefined {
  return id ? settings.accounts.find((account) => account.id === id) : undefined;
}

/** How many pipelines a repo has: its deploy branches with one. */
export function pipelineCount(repo: WatchedRepo): number {
  return repo.deployBranches.filter((branch) => branch.pipeline !== null).length;
}

/** The pipelines a broken AWS account leaves unread: those on its watched repos. */
export function pipelinesCantRead(account: Account, settings: Settings): number {
  return watchedOn(account, settings).reduce((sum, repo) => sum + pipelineCount(repo), 0);
}

export type RepoStatus = 'cantRead' | 'notOnPc' | 'pipelineCantRead' | 'ok';

export const REPO_STATUS_LABELS: Record<RepoStatus, string> = {
  cantRead: 'Can’t be read',
  notOnPc: 'Not on this PC',
  pipelineCantRead: 'Pipeline can’t be read',
  ok: 'OK',
};

/** What a watched repo shows, most serious first: its GitHub account broken, not on this PC, its AWS account broken. */
export function repoStatus(repo: WatchedRepo, settings: Settings): RepoStatus {
  const github = findAccount(settings, repo.githubAccountId);
  if (repo.cantRead || (github && isBroken(github))) return 'cantRead';
  if (repo.folder === null) return 'notOnPc';
  const aws = findAccount(settings, repo.awsAccountId);
  if (aws && isBroken(aws) && pipelineCount(repo) > 0) return 'pipelineCantRead';
  return 'ok';
}

export type Problem =
  | { kind: 'broken'; account: Account }
  | { kind: 'expiring'; account: Account }
  | { kind: 'notOnPc'; repo: WatchedRepo };

/** "3 things need you": broken accounts first, then expiring soon, then watched repos not on this PC. */
export function problems(settings: Settings, now: Date): Problem[] {
  const broken = settings.accounts.filter(isBroken).map((account): Problem => ({ kind: 'broken', account }));
  const expiring = settings.accounts
    .filter((account) => accountState(account, now) === 'expiringSoon')
    .map((account): Problem => ({ kind: 'expiring', account }));
  const notOnPc = settings.watched.filter((repo) => repo.folder === null).map((repo): Problem => ({ kind: 'notOnPc', repo }));
  return [...broken, ...expiring, ...notOnPc];
}

/** Day one: nothing connected yet, so the home page is the three steps. */
export function settingsView(settings: Settings): 'dayOne' | 'busy' {
  return settings.accounts.length === 0 && settings.watched.length === 0 ? 'dayOne' : 'busy';
}

/** What a broken account is, in a few words: "expired", "signed out". */
export function brokenWord(account: Account): string {
  const health = account.health;
  if (health.state === 'expired') return account.provider === 'aws' ? 'signed out' : 'expired';
  if (health.state !== 'failing') return 'fine';
  return { signedOut: 'signed out', unreachable: 'not answering', accessDenied: 'access denied', badToken: 'token not accepted', profileNotFound: 'profile not found' }[health.reason];
}

/** The command that signs an AWS profile in again. */
export function signInCommand(profile: string): string {
  return `aws sso login --profile ${profile}`;
}

// ---------- How Ops points to Settings ----------

export interface OpsPill {
  accountId: string;
  provider: Provider;
  text: string;
}

/** What a repo card says in place of a section it can't read. */
export interface OpsCantRead {
  status: string;
  detail: string;
}

export interface OpsPointer {
  /** One red pill per broken account, in place of its provider's source pill. */
  pills: OpsPill[];
  /** The line under the summary bar, for the first broken account. */
  line: { accountId: string; text: string } | null;
  /** By repo (as Ops names it): what its GitHub Actions and Pipeline sections say instead. */
  repos: Map<string, { github?: OpsCantRead; aws?: OpsCantRead }>;
}

function cantRead(account: Account, now: Date): OpsCantRead {
  const word = brokenWord(account);
  if (account.provider === 'github') {
    const status = account.health.state === 'expired' ? 'Can’t read · token expired' : `Can’t read · ${word}`;
    const last = account.lastGoodAt ? `Last read ${formatDayTime(account.lastGoodAt, now)}. ` : '';
    const action =
      account.health.state === 'failing' && account.health.reason === 'unreachable' ? 'Wren keeps trying.' : `Replace the ${account.name} token in Settings.`;
    return { status, detail: `${last}${action}` };
  }
  const signedOut = account.health.state === 'expired' || (account.health.state === 'failing' && account.health.reason === 'signedOut');
  return {
    status: `Can’t read · ${word}`,
    detail: signedOut ? `Run ${signInCommand(account.profile)}, or open Settings.` : 'Open Settings to check it.',
  };
}

/** How Ops points to Settings while an account is broken; empty when every account is fine. */
export function opsPointer(settings: Settings, now: Date): OpsPointer {
  const broken = settings.accounts.filter(isBroken);
  const pills = broken.map((account) => ({ accountId: account.id, provider: account.provider, text: `${account.name} ${brokenWord(account)}` }));

  const repos: OpsPointer['repos'] = new Map();
  for (const account of broken) {
    for (const repo of watchedOn(account, settings)) {
      const entry = repos.get(repo.repo) ?? {};
      entry[account.provider] = cantRead(account, now);
      repos.set(repo.repo, entry);
    }
  }

  const first = broken[0];
  let line: OpsPointer['line'] = null;
  if (first) {
    const since = brokenSince(first)!;
    const count = watchedOn(first, settings).length;
    const what = first.provider === 'github' ? 'GitHub work' : 'pipelines';
    const repoWords = count === 1 ? '1 repo has' : `${count} repos have`;
    line = {
      accountId: first.id,
      text: `${repoWords} no ${what} since ${formatDay(since, now)}: ${first.name} ${brokenWord(first)} ${ageOf(since, now)} ago.`,
    };
  }
  return { pills, line, repos };
}

// ---------- Addresses ----------

export const SETTINGS_HREF = '/settings';

export function accountHref(id: string): string {
  return `/settings?account=${encodeURIComponent(id)}`;
}

export function pickHref(): string {
  return '/settings?pick';
}

export function repoSettingsHref(repo: string): string {
  return `/settings?repo=${encodeURIComponent(repo)}`;
}

export type SettingsRoute = { page: 'home' } | { page: 'account'; id: string } | { page: 'pick' } | { page: 'repo'; repo: string };

/** Which Settings page the query asks for. */
export function settingsRoute(search: string): SettingsRoute {
  const query = new URLSearchParams(search);
  const account = query.get('account');
  if (account) return { page: 'account', id: account };
  if (query.has('pick')) return { page: 'pick' };
  const repo = query.get('repo');
  if (repo) return { page: 'repo', repo };
  return { page: 'home' };
}

// ---------- Lists ----------

/** Moves the item at `index` one place by `delta` (-1 up or left, 1 down or right); unchanged at either end. */
export function moveItem<T>(items: T[], index: number, delta: -1 | 1): T[] {
  const target = index + delta;
  if (target < 0 || target >= items.length) return items;
  const next = [...items];
  [next[index], next[target]] = [next[target], next[index]];
  return next;
}

/** Repos pushed over six months ago collapse behind "+ N more". */
export const OLD_AFTER_DAYS = 183;

/** Most recently pushed first, split into those pushed in the last six months and the rest. */
export function splitByAge<T extends { pushedAt: string }>(repos: T[], now: Date): { recent: T[]; older: T[] } {
  const sorted = [...repos].sort((a, b) => b.pushedAt.localeCompare(a.pushedAt));
  const cutoff = now.getTime() - OLD_AFTER_DAYS * DAY_MS;
  return {
    recent: sorted.filter((repo) => new Date(repo.pushedAt).getTime() >= cutoff),
    older: sorted.filter((repo) => new Date(repo.pushedAt).getTime() < cutoff),
  };
}
