import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import { feedFor, type ActionsData, type Feed, type LocalGitFolder, type LocalGitRepo, type OpsFeeds, type PipelineData, type PipelineRun } from './opsModel';
import type { Board, SessionView } from './sessionBoard';

// The path of work and the quiet repos (#33), from all three sources at once.

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const hoursAgo = (hours: number) => minutesAgo(hours * 60);

const LH = 'laurenshope/inventory';
const MW = 'midavis1111/morning-word';
const LIB = 'midavis1111/shared-lib';

function session(id: string, branch: string, state: SessionView['state'] = 'working'): SessionView {
  return {
    id,
    branch,
    issue: null,
    state,
    stateSince: minutesAgo(1),
    lastEventAt: minutesAgo(1),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: null,
    tasks: null,
    subagents: 0,
  };
}

const board = (rows: [string, SessionView[]][]): Board => ({
  repos: rows.map(([repo, sessions]) => ({ repo, sessions })),
  failures: [],
  source: { status: 'ok', since: null },
});

function folder(branch: string, overrides: Partial<LocalGitFolder> = {}): LocalGitFolder {
  return { path: `D:\\Repos\\${branch}`, branch, isMain: false, missing: false, uncommitted: 0, unpushed: 0, ahead: 0, behind: 0, mergedInto: [], ...overrides };
}

function local(repo: string, deployBranches: string[], folders: LocalGitFolder[], deploys = true): LocalGitRepo {
  return { repo, status: 'ok', since: null, problem: null, against: deployBranches[0], lastFetchAt: minutesAgo(5), mergedBranches: 0, folders, deployBranches, deploys };
}

const fresh = <T,>(data: T, status: 'fresh' | 'stale' | 'broken' = 'fresh'): Feed<T> => ({
  status,
  since: minutesAgo(30),
  readAt: minutesAgo(status === 'fresh' ? 0 : 3),
  problem: status === 'broken' ? 'GitHub can’t be reached' : null,
  data,
});

const deployed = (name: string, branch: string): PipelineRun => ({
  name,
  branch,
  status: 'succeeded',
  title: 'Bin transfer cleanup',
  commit: 'a41c9e2',
  startedAt: minutesAgo(30),
  finishedAt: minutesAgo(20),
  stageNumber: null,
  stages: [{ name: 'Source', state: 'done', seconds: null }],
  failedStage: null,
  error: null,
  logLines: null,
});

function feeds({
  git = {} as Record<string, LocalGitRepo>,
  github = {} as Record<string, ActionsData>,
  aws = {} as Record<string, PipelineData>,
  githubStatus = 'fresh' as 'fresh' | 'stale' | 'broken',
} = {}): OpsFeeds {
  return { localGit: fresh(git), github: fresh(github, githubStatus), aws: fresh(aws) };
}

function show(boardValue: Board, feedsValue: OpsFeeds, { layout = 'normal' as Layout, repo = null as string | null } = {}) {
  return render(<OpsView board={boardValue} now={now} layout={layout} repo={repo} feeds={feedsValue} />);
}

/** Each step of a branch's path, as "name: words". */
function path(branch: string): string[] {
  const row = screen.getByRole('group', { name: `Path of ${branch}` });
  return [...row.querySelectorAll('.ops-path-step')].map((step) => `${step.querySelector('.ops-path-name')?.textContent}: ${step.querySelector('.ops-stage-box')?.textContent}`);
}

const stepState = (branch: string, name: string) =>
  screen.getByRole('group', { name: `Path of ${branch}` }).querySelector(`[data-step="${name}"] .ops-stage-box`)?.getAttribute('data-state');

test('a Lauren’s Hope-shaped branch merged into staging (pipeline passed), not yet into main, shows staging done and main not reached', () => {
  show(
    board([[LH, [session('s1', 'issue-142-bins')]]]),
    feeds({
      git: { [LH]: local(LH, ['staging', 'main'], [folder('master', { isMain: true }), folder('issue-142-bins', { mergedInto: ['staging'] })]) },
      github: { [LH]: { runs: [], passed: null, finished: [{ workflow: 'ci.yml', branch: 'issue-142-bins', passed: true, at: minutesAgo(40), headSha: 'a41c9e2' }] } },
      aws: { [LH]: { pipelines: [deployed('inventory-staging', 'staging')] } },
    }),
    { repo: LH },
  );

  expect(path('issue-142-bins')).toEqual(['Claude: 1 session · working', 'Pushed: Pushed', 'Actions: Passed', 'On staging: Deployed', 'On main: Not reached']);
  expect(stepState('issue-142-bins', 'On staging')).toBe('done');
  expect(stepState('issue-142-bins', 'On main')).toBe('notReached');
});

test('a Morning Word-shaped branch on production whose production workflow is running shows that step running', () => {
  show(
    board([[MW, [session('s1', 'issue-9-psalms')]]]),
    feeds({
      git: { [MW]: local(MW, ['main', 'production'], [folder('issue-9-psalms', { mergedInto: ['main', 'production'] })]) },
      github: {
        [MW]: {
          runs: [{ workflow: 'deploy.yml', branch: 'production', status: 'running', job: 'deploy', step: { name: 'Publish', number: 3, total: 5 }, startedAt: minutesAgo(2), usualSeconds: 240, ranSeconds: null, failure: null }],
          passed: null,
          finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: minutesAgo(10), headSha: 'b2' }],
        },
      },
    }),
    { repo: MW },
  );

  expect(path('issue-9-psalms')).toEqual(['Claude: 1 session · working', 'Pushed: Pushed', 'Actions: No run', 'On main: Passed', 'On production: Running']);
  expect(stepState('issue-9-psalms', 'On production')).toBe('running');
});

test('a new branch with only uncommitted work hasn’t reached the deploy branch it was cut from', () => {
  show(
    board([[LH, [session('s1', 'issue-150-new')]]]),
    feeds({
      git: { [LH]: local(LH, ['main'], [folder('issue-150-new', { uncommitted: 3, mergedInto: ['main'] })]) },
      github: { [LH]: { runs: [], passed: null, finished: [] } },
      aws: { [LH]: { pipelines: [deployed('inventory-main', 'main')] } },
    }),
    { repo: LH },
  );

  expect(path('issue-150-new')).toEqual(['Claude: 1 session · working', 'Pushed: 3 uncommitted', 'Actions: No run', 'On main: Not reached']);
});

test('a repo a session spells in another case still gets its runs and pipelines', () => {
  const actions: ActionsData = { runs: [], passed: { count: 1, branches: ['main'] }, finished: [] };
  const pipelines: PipelineData = { pipelines: [deployed('inventory-main', 'main')] };
  const all = feeds({ github: { [LH]: actions }, aws: { [LH]: pipelines } });

  expect(feedFor(all.github, 'LaurensHope/Inventory', { runs: [], passed: null }).status).toBe('fresh');
  expect((feedFor(all.github, 'LaurensHope/Inventory', { runs: [], passed: null }) as { data: ActionsData }).data).toBe(actions);
  expect((feedFor(all.aws, 'LaurensHope/Inventory', { pipelines: [] }) as { data: PipelineData }).data).toBe(pipelines);
});

test('a never-deploys repo’s path ends at pushed, and unpushed work says so', () => {
  show(
    board([[LIB, [session('s1', 'tidy-up')]]]),
    feeds({ git: { [LIB]: local(LIB, ['main'], [folder('tidy-up', { unpushed: 2 })], false) } }),
    { repo: LIB },
  );

  expect(path('tidy-up')).toEqual(['Claude: 1 session · working', 'Pushed: 2 unpushed']);
});

test('a branch with unpushed work but no session still shows its path, and a broken GitHub says it can’t read', () => {
  show(
    board([[LH, [session('s1', 'issue-142-bins')]]]),
    feeds({
      git: { [LH]: local(LH, ['staging', 'main'], [folder('issue-142-bins'), folder('issue-150-labels', { unpushed: 1 })]) },
      githubStatus: 'broken',
    }),
    { repo: LH },
  );

  expect(path('issue-150-labels')).toEqual(['Claude: No session', 'Pushed: 1 unpushed', 'Actions: Can’t read', 'On staging: Not reached', 'On main: Not reached']);
});

test('unpushed work on Pushed is waiting on Mike: the empty ring of not reached, never the spinner or the running look', () => {
  show(
    board([[LIB, [session('s1', 'tidy-up')]]]),
    feeds({ git: { [LIB]: local(LIB, ['main'], [folder('tidy-up', { unpushed: 2 })], false) } }),
    { repo: LIB },
  );

  const box = screen.getByRole('group', { name: 'Path of tidy-up' }).querySelector('[data-step="Pushed"] .ops-stage-box')!;
  expect(box.getAttribute('data-state')).toBe('work');
  expect(box.textContent).toBe('2 unpushed');
  expect(box.querySelector('.ops-hollow')).toBeTruthy();
  expect(box.querySelector('.ops-dot')).toBeNull();
  expect(box.querySelector('.icon')).toBeNull();
});

test('a repo whose own GitHub and AWS data can’t be read, with both sources fresh, says can’t read on the steps that need them', () => {
  show(
    board([[LH, [session('s1', 'issue-142-bins')]]]),
    feeds({
      git: { [LH]: local(LH, ['staging', 'main'], [folder('issue-142-bins', { mergedInto: ['staging', 'main'] })]) },
      github: {
        [LH]: {
          runs: [],
          passed: null,
          status: 'broken',
          problem: 'Its token expired',
          finished: [
            { workflow: 'ci.yml', branch: 'issue-142-bins', passed: true, at: minutesAgo(40), headSha: 'a41c9e2' },
            { workflow: 'ci.yml', branch: 'main', passed: true, at: minutesAgo(30), headSha: 'a41c9e2' },
          ],
        },
      },
      aws: { [LH]: { pipelines: [deployed('inventory-staging', 'staging')], status: 'broken', problem: 'Its profile may not read its pipelines' } },
    }),
    { repo: LH },
  );

  // Staging is deployed by its pipeline (AWS); main by its GitHub run.
  expect(path('issue-142-bins')).toEqual(['Claude: 1 session · working', 'Pushed: Pushed', 'Actions: Can’t read', 'On staging: Can’t read', 'On main: Can’t read']);
});

test('with the whole GitHub source broken, a merged deploy branch that GitHub reports on says can’t read, not merged', () => {
  show(
    board([[LH, [session('s1', 'issue-142-bins')]]]),
    feeds({
      git: { [LH]: local(LH, ['staging', 'main'], [folder('issue-142-bins', { mergedInto: ['staging', 'main'] })]) },
      aws: { [LH]: { pipelines: [deployed('inventory-staging', 'staging')] } },
      githubStatus: 'broken',
    }),
    { repo: LH },
  );

  expect(path('issue-142-bins')).toEqual(['Claude: 1 session · working', 'Pushed: Pushed', 'Actions: Can’t read', 'On staging: Deployed', 'On main: Can’t read']);
});

test('a watched repo with nothing in the last 24 hours goes on the quiet line; one with unpushed work is busy; a new session brings it back', () => {
  const sources = feeds({
    git: {
      [LH]: local(LH, ['staging', 'main'], [folder('master', { isMain: true })]),
      [MW]: local(MW, ['main', 'production'], [folder('main', { isMain: true, unpushed: 1 })]),
    },
    github: { [LH]: { runs: [], passed: null, finished: [{ workflow: 'ci.yml', branch: 'main', passed: true, at: hoursAgo(30), headSha: 'old' }] } },
  });
  show(board([]), sources);

  const quiet = screen.getByText('1 quiet repo').closest('details')!;
  expect(within(quiet).getByRole('link', { name: LH }).getAttribute('href')).toBe(`/ops?repo=${encodeURIComponent(LH)}`);
  expect(quiet.textContent).toContain(`${LH} · nothing in 24 hours`);
  expect(within(screen.getByRole('list', { name: 'Busy without a session' })).getByRole('listitem').textContent).toBe(`${MW} · 1 unpushed`);
  cleanup();

  // A session starts in the quiet repo: it is active again, and nothing is left quiet.
  show(board([[LH, [session('s1', 'issue-142-bins')]]]), sources);
  expect(screen.getByRole('region', { name: LH })).toBeTruthy();
  expect(screen.queryByText(/quiet repos?$/)).toBeNull();
});

test('on the strip, a quiet repo gets no column or line; the empty board counts it as watched', () => {
  show(board([]), feeds({ git: { [LH]: local(LH, ['main'], [folder('main', { isMain: true })]) } }), { layout: 'strip' });

  expect(screen.queryByText('1 quiet repo')).toBeNull();
  expect(within(screen.getByRole('region', { name: 'Nothing running' })).getByText(/Wren is watching 1 repo;/)).toBeTruthy();
});
