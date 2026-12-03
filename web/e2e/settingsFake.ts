import type { Page, Request, Route } from '@playwright/test';
import { AWS_PROFILES, busyCandidates, busySettings, dayOneSettings } from '../src/settingsFixtures';
import { nameFromCheck, type Account, type AwsFailure, type CandidateGroup, type CheckResult, type CheckStep, type GitHubFailure, type Settings, type WatchedRepo } from '../src/settingsModel';

/**
 * An in-memory /api/settings for the browser tests and the walk, through Playwright's page.route: the server
 * side (#22 to #26) isn't built, so the real server answers 404. Nothing here reaches the server; the fake
 * keeps its own state per page, starting from Design's board data, every time relative to now.
 */

/** What the next check (adding an account, replacing a token or profile) ends in. */
export type CheckScript = 'ok' | GitHubFailure | AwsFailure;

export interface FakeOptions {
  /** busy: the boards' four accounts and eight repos; dayOne: nothing connected; notBuilt: 404, as today. */
  scenario?: 'busy' | 'dayOne' | 'notBuilt';
  /** How many polls a check answers "running" before it ends (default 2). */
  runningPolls?: number;
  /** Checks never end: for shooting the checking state. */
  holdChecks?: boolean;
}

export interface SettingsFake {
  readonly state: Settings;
  /** How the next GitHub and AWS checks end; ok unless set. */
  next: { github: CheckScript; aws: CheckScript };
  /** Every call the page made, "METHOD /path" with its JSON body. */
  readonly calls: { call: string; body: unknown }[];
}

const GITHUB_STEPS = (owner: string) => ['GitHub answered · mdavis-lh', 'The token is read-only', `Reading what it can see in ${owner}…`, 'Checking when it expires'];
const AWS_STEPS = (account: string, region: string) => [`Signed in as WrenRead in account ${account.replace(/(\d{4})(?=\d)/g, '$1 ')}`, `Listing pipelines in ${region}…`];

interface RunningCheck {
  provider: 'github' | 'aws';
  steps: string[];
  polls: number;
  script: CheckScript;
  /** Applied when the check passes: adds or updates the account, and returns it. */
  apply: () => Account;
}

export async function fakeSettings(page: Page, options: FakeOptions = {}): Promise<SettingsFake> {
  const startedAt = new Date();
  const scenario = options.scenario ?? 'busy';
  const runningPolls = options.runningPolls ?? 2;
  const state: Settings = scenario === 'busy' ? busySettings(startedAt) : dayOneSettings(startedAt);
  const candidates = busyCandidates(startedAt);
  const checks = new Map<string, RunningCheck>();
  let nextId = 1;
  const fake: SettingsFake = { state, next: { github: 'ok', aws: 'ok' }, calls: [] };

  const iso = (offset = 0) => new Date(Date.now() + offset).toISOString();
  const findAccount = (id: string) => state.accounts.find((account) => account.id === id);

  function startCheck(provider: 'github' | 'aws', steps: string[], apply: () => Account): { checkId: string } {
    const checkId = `check-${nextId++}`;
    checks.set(checkId, { provider, steps, polls: 0, script: fake.next[provider], apply });
    return { checkId };
  }

  function answerCheck(check: RunningCheck): CheckResult {
    check.polls += 1;
    if (options.holdChecks || check.polls <= runningPolls) {
      // The steps move on one per poll; the one being worked on is running, the rest wait.
      const current = Math.min(check.steps.length - 1, check.polls);
      const steps: CheckStep[] = check.steps.map((text, index) => ({ text, state: index < current ? 'done' : index === current ? 'running' : 'pending' }));
      return { state: 'running', steps };
    }
    if (check.script === 'ok') return { state: 'ok', account: check.apply() };
    return { state: 'failed', failure: check.script };
  }

  function githubAccount(name: string, token: string, id = `gh-${nextId++}`): Account {
    return {
      id,
      provider: 'github',
      name,
      health: { state: 'ok' },
      checkedAt: iso(),
      lastGoodAt: iso(),
      login: 'mdavis-lh',
      owner: 'laurens-hope',
      tokenLast4: token.slice(-4),
      permissions: ['contents', 'actions', 'issues', 'deployments'],
      expiresAt: iso(88 * 86_400_000),
      repoCount: 19,
    };
  }

  function awsAccount(name: string, profile: string, region: string, id = `aws-${nextId++}`): Account {
    const found = AWS_PROFILES.find((candidate) => candidate.name === profile) ?? AWS_PROFILES[0];
    return {
      id,
      provider: 'aws',
      name,
      health: { state: 'ok' },
      checkedAt: iso(),
      lastGoodAt: iso(),
      profile,
      profileKind: found.kind,
      region,
      accountNumber: found.account,
      signedInAs: 'WrenRead',
      pipelineCount: 9,
      pipelinesOnWatched: 5,
      signInEndsAt: found.kind === 'sso' ? iso(8 * 3_600_000) : null,
    };
  }

  /** Replaces an account in place, keeping its id. */
  function put(account: Account): Account {
    const index = state.accounts.findIndex((candidate) => candidate.id === account.id);
    if (index >= 0) state.accounts[index] = account;
    else state.accounts.push(account);
    return account;
  }

  /** Each GitHub account sees the board's repos for its owner (or the work list, for a new one). */
  function candidateGroups(): { groups: CandidateGroup[] } {
    const groups = state.accounts
      .filter((account) => account.provider === 'github')
      .map((account) => {
        const owner = account.provider === 'github' ? account.owner : '';
        const source = candidates.groups.find((group) => group.owner === owner) ?? candidates.groups[0];
        return { ...source, accountId: account.id };
      });
    return { groups };
  }

  function watchFromCandidate(fullName: string): WatchedRepo | null {
    for (const group of candidateGroups().groups) {
      const candidate = group.repos.find((repo) => repo.fullName === fullName);
      if (!candidate) continue;
      const aws = state.accounts.find((account) => account.provider === 'aws');
      return {
        repo: candidate.repo,
        fullName,
        githubAccountId: group.accountId,
        awsAccountId: candidate.pipelines > 0 && aws ? aws.id : null,
        workBranches: 'issue-*',
        deployBranches: [{ name: 'main', exists: true, lastPushAt: candidate.pushedAt, workflows: ['ci.yml'], pipeline: null }],
        workflows: [{ file: 'ci.yml', name: 'CI', runsOn: 'every branch' }],
        noCi: false,
        pipelinesCheckedAt: iso(),
        folder: candidate.onThisPc ? { path: `${state.onThisPc.roots[0]}\\${candidate.repo.slice(candidate.repo.lastIndexOf('/') + 1)}`, branch: 'main' } : null,
        readAt: iso(),
      };
    }
    return null;
  }

  async function handle(route: Route, request: Request) {
    const url = new URL(request.url());
    const segments = url.pathname.replace(/^\/api\/settings\/?/, '').split('/').filter(Boolean).map(decodeURIComponent);
    const method = request.method();
    const body = request.postData() ? request.postDataJSON() : undefined;
    fake.calls.push({ call: `${method} /${segments.join('/')}${url.search}`, body });

    const json = (value: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) });
    const done = () => route.fulfill({ status: 204 });
    const [first, second, third] = segments;

    if (scenario === 'notBuilt') return route.fulfill({ status: 404 });

    if (method === 'GET' && segments.length === 0) return json(state);
    if (method === 'GET' && first === 'aws' && second === 'profiles') return json(fake.next.aws !== 'ok' && fake.next.aws.kind === 'noProfiles' ? [] : AWS_PROFILES);
    if (method === 'GET' && first === 'repos' && second === 'candidates') return json(candidateGroups());
    if (method === 'GET' && first === 'checks' && second) {
      const check = checks.get(second);
      return check ? json(answerCheck(check)) : route.fulfill({ status: 404 });
    }
    if (method === 'POST' && segments.length === 1 && first === 'check') {
      state.checkedAt = iso();
      return done();
    }

    if (first === 'accounts') {
      if (method === 'POST' && second === 'github') {
        const { name, token } = body as { name: string; token: string };
        return json(
          startCheck('github', GITHUB_STEPS('laurens-hope'), () => {
            const account = githubAccount(name, token);
            // Name left empty: named from what the check found, as the server will.
            if (!name.trim()) account.name = nameFromCheck({ provider: 'github', login: 'mdavis-lh', owner: 'laurens-hope' }, state.accounts);
            return put(account);
          }),
          202,
        );
      }
      if (method === 'POST' && second === 'aws' && !third) {
        const { name, profile, region } = body as { name: string; profile: string; region: string };
        const account = AWS_PROFILES.find((candidate) => candidate.name === profile)?.account ?? '000000000000';
        return json(
          startCheck('aws', AWS_STEPS(account, region), () =>
            put(awsAccount(name.trim() ? name : nameFromCheck({ provider: 'aws', profile, region }, state.accounts), profile, region)),
          ),
          202,
        );
      }
      const account = second ? findAccount(second) : undefined;
      if (!account) return route.fulfill({ status: 404 });
      if (method === 'PUT' && third === 'token') {
        const { token } = body as { token: string };
        const owner = account.provider === 'github' ? account.owner : '';
        return json(startCheck('github', GITHUB_STEPS(owner), () => put({ ...githubAccount(account.name, token, account.id), ...(account.provider === 'github' ? { login: account.login, owner, repoCount: account.repoCount } : {}) })), 202);
      }
      if (method === 'PUT' && third === 'aws') {
        const { profile, region } = body as { profile: string; region: string };
        const number = AWS_PROFILES.find((candidate) => candidate.name === profile)?.account ?? '000000000000';
        return json(startCheck('aws', AWS_STEPS(number, region), () => put(awsAccount(account.name, profile, region, account.id))), 202);
      }
      if (method === 'POST' && third === 'check') {
        account.checkedAt = iso();
        return done();
      }
      if (method === 'PUT' && !third) {
        account.name = (body as { name: string }).name;
        return done();
      }
      if (method === 'DELETE' && !third) {
        const unwatch = url.searchParams.get('unwatch') === 'true';
        const broken = state.watched
          .filter((repo) => (account.provider === 'github' ? repo.githubAccountId : repo.awsAccountId) === account.id)
          .map((repo) => repo.fullName);
        state.accounts = state.accounts.filter((candidate) => candidate.id !== account.id);
        if (account.provider === 'github' && unwatch) state.watched = state.watched.filter((repo) => repo.githubAccountId !== account.id);
        if (account.provider === 'aws') {
          if (unwatch) state.watched = state.watched.filter((repo) => repo.awsAccountId !== account.id);
          else for (const repo of state.watched) if (repo.awsAccountId === account.id) repo.awsAccountId = null;
        }
        return json({ broken });
      }
    }

    if (first === 'watched') {
      if (method === 'PUT' && !second) {
        const wanted = (body as { repos: string[] }).repos;
        const kept = state.watched.filter((repo) => wanted.includes(repo.fullName));
        const added = wanted.filter((fullName) => !kept.some((repo) => repo.fullName === fullName)).map(watchFromCandidate).filter((repo) => repo !== null);
        state.watched = [...kept, ...added];
        return done();
      }
      const repo = state.watched.find((candidate) => candidate.fullName === second);
      if (!repo) return route.fulfill({ status: 404 });
      if (method === 'PUT' && third === 'branches') {
        const names = (body as { branches: string[] }).branches;
        repo.deployBranches = names.map(
          (name) => repo.deployBranches.find((branch) => branch.name === name) ?? { name, exists: true, lastPushAt: null, workflows: [], pipeline: null },
        );
        return done();
      }
      if (method === 'PUT' && third === 'left-out') {
        const names = (body as { pipelines: string[] }).pipelines;
        repo.pipelines = (repo.pipelines ?? []).map((pipeline) => ({ ...pipeline, leftOut: names.includes(pipeline.name) }));
        for (const branch of repo.deployBranches) if (branch.pipeline && names.includes(branch.pipeline.name)) branch.pipeline = null;
        return done();
      }
      if (method === 'PUT' && third === 'aws') {
        const awsAccountId = (body as { awsAccountId: string | null }).awsAccountId;
        // As the host does: another account (or none) drops the old one's pipelines; a real one is then checked.
        if (awsAccountId !== repo.awsAccountId) {
          repo.pipelines = [];
          repo.pipelineCheckFailed = null;
          repo.pipelinesCheckedAt = null;
          for (const branch of repo.deployBranches) branch.pipeline = null;
        }
        repo.awsAccountId = awsAccountId;
        repo.awsChosen = true;
        return done();
      }
      if (method === 'DELETE' && !third) {
        state.watched = state.watched.filter((candidate) => candidate !== repo);
        return done();
      }
      if (method === 'POST' && third === 'folders' && segments[3] === 'clear') {
        const path = (body as { path: string }).path;
        repo.clearedFolders = [...(repo.clearedFolders ?? []), path];
        if (repo.folder?.path === path) repo.folder = repo.worktrees?.shift() ?? null;
        else repo.worktrees = repo.worktrees?.filter((tree) => tree.path !== path);
        return done();
      }
      if (method === 'POST' && third === 'check') {
        repo.readAt = iso();
        return done();
      }
    }

    if (method === 'POST' && first === 'folders' && second === 'look-again') return done();

    return route.fulfill({ status: 404 });
  }

  await page.route(/\/api\/settings(\/|\?|$)/, handle);
  return fake;
}
