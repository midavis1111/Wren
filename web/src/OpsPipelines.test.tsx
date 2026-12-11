import { afterEach, expect, test } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import { NOT_CONNECTED, type OpsFeeds, type PipelineData, type PipelineRun } from './opsModel';
import type { Board, SessionView } from './sessionBoard';

// AWS pipelines lit up (#32): the Pipeline section, the Edge's pipeline lines and the AWS source pill.

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const repo = 'laurenshope/inventory';

function session(id: string): SessionView {
  return {
    id,
    branch: 'issue-142-bins',
    issue: null,
    state: 'working',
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

const board = (repos: string[] = []): Board => ({
  repos: repos.map((name, index) => ({ repo: name, sessions: [session(`s${index}`)] })),
  failures: [],
  source: { status: 'ok', since: null },
});

const staging: PipelineRun = {
  name: 'inventory-staging',
  branch: 'staging',
  status: 'running',
  title: 'Bin transfer cleanup',
  commit: 'a41c9e2',
  startedAt: minutesAgo(3),
  finishedAt: null,
  stageNumber: 2,
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'running', seconds: 120 },
    { name: 'Deploy', state: 'notReached', seconds: null },
  ],
  failedStage: null,
  error: null,
  logLines: null,
};

const production: PipelineRun = {
  ...staging,
  name: 'inventory-production',
  branch: 'production',
  status: 'waiting',
  startedAt: minutesAgo(40),
  stageNumber: 3,
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'done', seconds: null },
    { name: 'Approval', state: 'waiting', seconds: 30 * 60 },
    { name: 'Deploy', state: 'notReached', seconds: null },
  ],
};

const failed: PipelineRun = {
  ...staging,
  status: 'failed',
  finishedAt: minutesAgo(10),
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'failed', seconds: null },
    { name: 'Deploy', state: 'notReached', seconds: null },
  ],
  failedStage: 'Build',
  error: 'Build terminated with state: FAILED',
  logLines: ['[Container] Running command dotnet test', 'Failed!  - Failed: 1, Passed: 211', '[Container] Phase complete: BUILD State: FAILED'],
};

function aws(data: PipelineData, status: 'fresh' | 'stale' | 'broken' = 'fresh', others: Record<string, PipelineData> = {}): OpsFeeds {
  return {
    ...NOT_CONNECTED,
    aws: {
      status,
      since: minutesAgo(30),
      readAt: minutesAgo(status === 'fresh' ? 0 : 2),
      problem: status === 'broken' ? 'Its AWS account can’t be read' : null,
      data: { [repo]: data, ...others },
    },
  };
}

function show(feeds: OpsFeeds, { layout = 'normal' as Layout, opened = repo as string | null, repos = [] as string[] } = {}) {
  return render(<OpsView board={board(repos)} now={now} layout={layout} repo={opened} feeds={feeds} />);
}

const pipelineSection = () => screen.getByRole('region', { name: 'Pipeline' });
const stages = (pipeline: Element) => [...pipeline.querySelectorAll('.ops-stage')].map((stage) => stage.textContent);

test('two pipelines running at once both show their stages, and the one at its approval says it is waiting', () => {
  show(aws({ pipelines: [staging, production] }));

  const [first, second] = [...pipelineSection().querySelectorAll('.ops-pipeline')];
  expect(first.textContent).toContain('inventory-staging · Stage 2 of 3');
  expect(first.textContent).toContain('staging · Bin transfer cleanup · a41c9e2 · started 3 min ago');
  expect(stages(first)).toEqual(['SourceDone', 'BuildRunning, 2 min', 'DeployNot reached']);
  expect(second.textContent).toContain('inventory-production · Waiting on approval');
  expect(stages(second)).toEqual(['SourceDone', 'BuildDone', 'ApprovalWaiting on you, 30 min', 'DeployNot reached']);
});

test('a failed pipeline shows its failed stage, its error and its build’s last log lines', () => {
  show(aws({ pipelines: [failed] }));

  const pipeline = pipelineSection().querySelector('.ops-pipeline')!;
  expect(pipeline.textContent).toContain('inventory-staging · Failed at Build');
  expect(pipeline.textContent).toContain('Build terminated with state: FAILED');
  expect(within(pipelineSection()).getByText('Last 3 lines of the build log')).toBeTruthy();
  expect(within(pipelineSection()).getByLabelText('inventory-staging build log').textContent).toBe(failed.logLines!.join('\n'));
});

test('opening a failed build’s log shows its end, where the failure is', () => {
  show(aws({ pipelines: [failed] }));

  const log = within(pipelineSection()).getByLabelText('inventory-staging build log');
  let top = 0;
  Object.defineProperty(log, 'scrollHeight', { configurable: true, value: 480 });
  Object.defineProperty(log, 'scrollTop', { configurable: true, get: () => top, set: (value: number) => (top = value) });
  const details = log.closest('details')!;
  details.open = true;
  fireEvent(details, new Event('toggle'));

  expect(top).toBe(480);
});

test('a fresh AWS source reads live, on its pill and on the section, like the other sources', () => {
  show(aws({ pipelines: [staging] }));

  expect(within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem')[3].textContent).toBe('AWS · live');
  expect(pipelineSection().querySelector('.ops-fresh')?.textContent).toBe('live');
});

test('stale, the AWS pill and section say when AWS last read, as the other sources do', () => {
  show(aws({ pipelines: [staging] }, 'stale'));

  expect(within(screen.getByRole('list', { name: 'Sources' })).getAllByRole('listitem')[3].textContent).toBe('AWS · read 2 min ago');
  expect(pipelineSection().querySelector('[data-fresh="stale"]')?.textContent).toBe('read 2 min ago');
});

test('with the whole AWS source broken, Pipeline looks broken, not stale: the red pill, the reason and when it last read, and its last runs dimmed', () => {
  show(aws({ pipelines: [staging] }, 'broken'));

  expect(pipelineSection().querySelector('.ops-cant-read')?.textContent).toBe('Can’t read');
  expect(pipelineSection().querySelector('.ops-cant-read-detail')?.textContent).toBe('Its AWS account can’t be read. Last read at 2:58 PM CT. Check the account in Settings.');
  expect(pipelineSection().querySelector('[data-fresh]')).toBeNull();
  // The last read's runs stay, only inside the dimmed block.
  expect(pipelineSection().querySelector('.ops-last-read .ops-pipeline')).toBeTruthy();
  expect(pipelineSection().querySelectorAll('.ops-pipeline')).toHaveLength(1);
});

test('a repo with no AWS account, or one that never deploys, has no Pipeline section, as Settings says, so no AWS read is claimed', () => {
  show(aws({ pipelines: [] }), { opened: 'midavis1111/morning-word' });
  expect(screen.queryByRole('region', { name: 'Pipeline' })).toBeNull();
  expect(screen.getByRole('region', { name: 'GitHub Actions' })).toBeTruthy();
  cleanup();

  const neverDeploys: OpsFeeds = {
    ...aws({ pipelines: [] }),
    localGit: {
      status: 'fresh',
      since: minutesAgo(30),
      readAt: minutesAgo(0),
      problem: null,
      data: {
        [repo]: { repo, status: 'ok', since: null, problem: null, against: 'main', lastFetchAt: null, mergedBranches: 0, folders: [], deployBranches: ['main'], deploys: false },
      },
    },
  };
  show(neverDeploys);
  expect(screen.queryByRole('region', { name: 'Pipeline' })).toBeNull();
  cleanup();

  // A repo AWS has read, with nothing running, still says so.
  show(aws({ pipelines: [] }));
  expect(pipelineSection().textContent).toContain('Nothing deploying');
});

test('a finished pipeline says when it deployed', () => {
  show(aws({ pipelines: [{ ...staging, status: 'succeeded', finishedAt: minutesAgo(4), stageNumber: null, stages: staging.stages.map((stage) => ({ ...stage, state: 'done', seconds: null })) }] }));

  expect(pipelineSection().textContent).toContain('inventory-staging · Deployed 4 min ago');
});

test('a repo AWS won’t read shows can’t read with the problem and a pointer to Settings, not its runs', () => {
  show(aws({ pipelines: [staging], status: 'broken', problem: 'Its profile may not read its pipelines' }));

  expect(within(pipelineSection()).getByText('Can’t read')).toBeTruthy();
  expect(pipelineSection().textContent).toContain('Its profile may not read its pipelines. Check the account in Settings.');
  expect(pipelineSection().querySelector('.ops-pipeline')).toBeNull();
});

test('a broken AWS source shows a red pill with its problem', () => {
  show(aws({ pipelines: [] }, 'broken'));

  const pill = within(screen.getByRole('list', { name: 'Sources' })).getByText('AWS broken').closest('li')!;
  expect(pill.getAttribute('title')).toBe('Its AWS account can’t be read');
});

const beanstalk: PipelineRun = {
  ...staging,
  startedAt: minutesAgo(30),
  stageNumber: 3,
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'done', seconds: null },
    { name: 'Deploy', state: 'running', seconds: 20 * 60 },
  ],
  deploy: { environment: 'Laurenshope-Staging-2025', step: 2, stepName: 'Remaining servers', steps: 5 },
};

test('a Beanstalk deploy shows its step under the run, in the Pipeline section and on the strip; a run without one is unchanged', () => {
  show(aws({ pipelines: [beanstalk, production] }));
  const [deploying, waiting] = [...pipelineSection().querySelectorAll('.ops-pipeline')];
  expect(deploying.querySelector('.ops-deploy-progress')?.textContent).toBe('Step 2 of 5 · Remaining servers');
  expect(waiting.querySelector('.ops-deploy-progress')).toBeNull();
  cleanup();

  show(aws({ pipelines: [beanstalk] }), { layout: 'strip', opened: null, repos: [repo] });
  const line = within(screen.getByRole('list', { name: `${repo} runs and walks` })).getByRole('listitem');
  expect(line.querySelector('.edge-line-detail')?.textContent).toBe('Step 2 of 5 · Remaining servers');
  cleanup();

  show(aws({ pipelines: [staging] }), { layout: 'strip', opened: null, repos: [repo] });
  expect(within(screen.getByRole('list', { name: `${repo} runs and walks` })).getByRole('listitem').querySelector('.edge-line-detail')).toBeNull();
});

test('on the strip, a pipeline is one line in its repo’s column: deploying with its stage, waiting on approval, or failed', () => {
  const line = (run: PipelineRun) => {
    show(aws({ pipelines: [run] }), { layout: 'strip', opened: null, repos: [repo] });
    const text = within(screen.getByRole('list', { name: `${repo} runs and walks` })).getAllByRole('listitem').map((item) => item.textContent).join(' | ');
    cleanup();
    return text;
  };

  expect(line(staging)).toBe('inventory-staging · BuildPipelineDeploying3 min');
  expect(line(production)).toBe('inventory-productionPipelineApproval30 min');
  expect(line({ ...failed, startedAt: minutesAgo(17) })).toBe('inventory-stagingPipelineFailedafter 7 min');
});
