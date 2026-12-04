import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import { NOT_CONNECTED, type OpsFeeds, type PipelineData, type PipelineRun } from './opsModel';
import type { Board, SessionView } from './sessionBoard';

// AWS pipelines lit up (#32): the Pipeline section, the slim card's pipeline line and the AWS source pill.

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
  expect(stages(first)).toEqual(['SourceDone', 'BuildDeploying, 2 min', 'DeployNot reached']);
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

test('on the strip, a slim card’s pipeline line says what is deploying, waiting or failed', () => {
  // Five repos with sessions on the strip: the quieter ones go slim.
  const names = [repo, 'a/one', 'a/two', 'a/three', 'a/four'];
  const lines = (feeds: OpsFeeds) => {
    show(feeds, { layout: 'strip', opened: null, repos: names });
    const slim = screen.getAllByRole('region').filter((region) => region.getAttribute('data-slim') && region.getAttribute('aria-label') !== null);
    const text = slim.map((region) => region.textContent ?? '').join(' | ');
    cleanup();
    return text;
  };
  const everywhere = (data: PipelineData) => Object.fromEntries(names.map((name) => [name, data]));

  expect(lines(aws({ pipelines: [staging] }, 'fresh', everywhere({ pipelines: [staging] })))).toContain('Deploying: Build, 2 of 3');
  expect(lines(aws({ pipelines: [production] }, 'fresh', everywhere({ pipelines: [production] })))).toContain('inventory-production: waiting on approval');
  expect(lines(aws({ pipelines: [failed] }, 'fresh', everywhere({ pipelines: [failed] })))).toContain('Pipeline failed at Build');
  expect(lines(aws({ pipelines: [] }, 'fresh', everywhere({ pipelines: [] })))).toContain('Nothing deploying');
});
