import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import type { Layout } from './layout';
import { NOT_CONNECTED, shortDeployError, type BeanstalkDeploy, type OpsFeeds, type PipelineRun } from './opsModel';
import type { Board, SessionView } from './sessionBoard';

// The deploy progress line (spec #62; Design's "Ops · deploy progress", boards 1 to 6): one line under a Beanstalk
// deploy's run, on the Edge strip and on the normal page.

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 10, 13, 55, 0)); // 7:55 AM CT
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();
const minutesOn = (minutes: number) => new Date(now.getTime() + minutes * 60_000).toISOString();
const repo = 'laurenshope/laurens-hope-site';
const ERROR = '[Instance: i-07eb6135f243f75e5] Command failed on instance. An unexpected error has occurred [ErrorCode: 0000000001].';

function session(id: string): SessionView {
  return {
    id,
    branch: 'issue-318',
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

const board = (repos: string[]): Board => ({
  repos: repos.map((name, index) => ({ repo: name, sessions: [session(`s${index}`)] })),
  failures: [],
  source: { status: 'ok', since: null },
});

const deploying = (deploy: BeanstalkDeploy, minutes = 27): PipelineRun => ({
  name: 'laurens-hope-site-production',
  branch: 'production',
  status: 'running',
  title: 'Fix the gift-card balance check at checkout',
  commit: 'a41c9e2',
  startedAt: minutesAgo(minutes),
  finishedAt: null,
  stageNumber: 3,
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'done', seconds: null },
    { name: 'Deploy', state: 'running', seconds: 20 * 60 },
  ],
  failedStage: null,
  error: null,
  logLines: null,
  url: 'https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/laurens-hope-site-production/view?region=us-west-2',
  deploy,
});

const production = { environment: 'LaurensHope-Production-2025', steps: 5, target: 3, startedAt: minutesAgo(25) };
const step1 = { ...production, step: 1, stepName: 'Test server', healthy: 0, finishAt: minutesOn(20) };
const step2 = { ...production, step: 2, stepName: 'Remaining servers', healthy: 1, finishAt: minutesOn(20) };
const step3 = { ...production, step: 3, stepName: 'Switching over', healthy: 3, finishAt: minutesOn(9) };
const step4 = { ...production, step: 4, stepName: 'Live and cleaning up', healthy: 3, shutDown: 2, finishAt: minutesOn(4) };
const single = { environment: 'Laurenshope-Staging-2025', steps: 4, step: 1, stepName: 'New server', healthy: 1, target: 1, finishAt: minutesOn(6) };

const failedRun: PipelineRun = {
  ...deploying({ ...production, step: 1, stepName: 'Test server', healthy: 0, failed: true, error: ERROR, finishedAt: minutesAgo(5) }),
  status: 'failed',
  startedAt: minutesAgo(25),
  finishedAt: minutesAgo(5),
  stages: [
    { name: 'Source', state: 'done', seconds: null },
    { name: 'Build', state: 'done', seconds: null },
    { name: 'Deploy', state: 'failed', seconds: null },
  ],
  failedStage: 'Deploy',
  error: 'Deployment failed. Terminating new instances and temporary Auto Scaling group.',
};

const finishedRun: PipelineRun = {
  ...deploying({ ...production, step: 5, stepName: 'Complete', healthy: 3, shutDown: 3, startedAt: minutesAgo(50), finishedAt: minutesAgo(4) }),
  status: 'succeeded',
  startedAt: minutesAgo(55),
  finishedAt: minutesAgo(3),
  stageNumber: null,
  stages: ['Source', 'Build', 'Deploy'].map((name) => ({ name, state: 'done' as const, seconds: null })),
};

function feeds(...runs: PipelineRun[]): OpsFeeds {
  return { ...NOT_CONNECTED, aws: { status: 'fresh', since: minutesAgo(60), readAt: minutesAgo(0), problem: null, data: { [repo]: { pipelines: runs } } } };
}

function show(runs: PipelineRun[], layout: Layout) {
  return render(<OpsView board={board([repo])} now={now} layout={layout} repo={layout === 'normal' ? repo : null} feeds={feeds(...runs)} />);
}

/** The Edge line for one run: its first line's words and its progress line. */
function edge(run: PipelineRun) {
  show([run], 'strip');
  const item = within(screen.getByRole('list', { name: `${repo} runs and walks` })).getByRole('listitem');
  return { item, head: item.querySelector('.edge-line-head')!, progress: item.querySelector('.deploy-line')! };
}

/** The normal page's progress line for one run, under its stage boxes. */
function normal(run: PipelineRun) {
  show([run], 'normal');
  const pipeline = screen.getByRole('region', { name: 'Pipeline' }).querySelector<HTMLElement>('.ops-pipeline')!;
  return { pipeline, progress: pipeline.querySelector('.deploy-line')! };
}

const words = (line: Element) => [...line.querySelectorAll('.deploy-line-row > *')].map((part) => part.textContent).filter(Boolean);
const marks = (line: Element) => [...line.querySelectorAll('.deploy-mark')].map((mark) => mark.getAttribute('data-mark'));

test('on the Edge, a deploying run is two lines: the run without a Deploying word, then where its deploy is', () => {
  const { item, head, progress } = edge(deploying(step2));

  expect(head.querySelector('.edge-line-name')?.textContent).toBe('laurens-hope-site-production');
  expect(head.textContent).toBe('laurens-hope-site-productionPipeline27 min');
  expect(item.querySelector('.edge-line-word')).toBeNull();
  expect(words(progress)).toEqual(['Step 2 of 5', 'Remaining servers', '1 of 3', 'done ~8:15 AM']);
  expect(marks(progress)).toEqual(['up', 'next', 'waiting']);
});

test('step 1, step 3 and a single-server deploy show only the step, no marks or count', () => {
  for (const deploy of [step1, step3, single]) {
    const { progress } = edge(deploying(deploy));
    expect(marks(progress)).toEqual([]);
    expect(progress.querySelector('.deploy-count')).toBeNull();
    cleanup();
  }
  expect(words(edge(deploying(single)).progress)).toEqual(['Step 1 of 4', 'New server', 'done ~8:01 AM']);
});

test('step 4 says Live in green, then cleaning up, the old servers emptying and how many are shut down', () => {
  const { progress } = edge(deploying(step4, 43));

  expect(progress.querySelector('.deploy-live')?.textContent).toBe('Live');
  expect(words(progress)).toEqual(['Step 4 of 5', 'Live', '· cleaning up', '2 of 3 old shut down', 'done ~7:59 AM']);
  expect(marks(progress)).toEqual(['gone', 'gone', 'old']);
});

test('with too few past deploys there is no finish time, and nothing stands in for it', () => {
  const { progress } = edge(deploying({ ...step2, finishAt: null }));
  expect(progress.querySelector('.deploy-finish')).toBeNull();
  expect(words(progress)).toEqual(['Step 2 of 5', 'Remaining servers', '1 of 3']);
});

test('the finish time sits last on a one-line row that drops it when it doesn’t fit', () => {
  const { progress } = edge(deploying(step2));
  const row = progress.querySelector('.deploy-line-row')!;
  expect(row.lastElementChild?.className).toBe('deploy-finish');
});

test('failed on the Edge: after how long on the first line, where it stopped and that the old servers are live, Open at the end; no error', () => {
  const { item, head, progress } = edge(failedRun);

  expect(head.textContent).toBe('laurens-hope-site-productionPipelineafter 20 min');
  expect(item.querySelector('.edge-line-word')).toBeNull();
  expect(words(progress)).toEqual(['Stopped at Test server', 'old servers still live']);
  expect(progress.querySelector('.deploy-error')).toBeNull();
  const open = within(item).getByRole('link', { name: 'Open laurens-hope-site-production' });
  expect(open.closest('.edge-line-progress')).toBeTruthy();
  expect(head.querySelector('.edge-open')).toBeNull();
});

test('finished on the Edge: the time it finished, then Complete and how long the deploy took', () => {
  const { head, progress } = edge(finishedRun);

  expect(head.textContent).toBe('laurens-hope-site-productionPipeline7:52 AM');
  expect(words(progress)).toEqual(['Complete', 'took 46 min']);
});

test('on the normal page the same line sits under the stage boxes', () => {
  const { pipeline, progress } = normal(deploying(step2));

  expect(progress.previousElementSibling?.className).toBe('ops-stages');
  expect(words(progress)).toEqual(['Step 2 of 5', 'Remaining servers', '1 of 3', 'done ~8:15 AM']);
  expect(marks(progress)).toEqual(['up', 'next', 'waiting']);
  expect(pipeline.querySelector('.ops-deploy-progress')).toBeNull();
});

test('walk item 10: a run with the deploy line says Deploying in its header, not "Stage 5 of 5"', () => {
  const { pipeline } = normal(deploying(step2));

  expect(pipeline.querySelector('.ops-pipeline-status')?.textContent).toBe(' · Deploying');
});

test('walk item 11: the running Deploy box reads "Running · 25 min", its word apart so a narrow box can drop it', () => {
  const { pipeline } = normal(deploying(step2));

  const box = pipeline.querySelector<HTMLElement>('.ops-stage-box[data-state="running"]')!;
  expect(box.textContent).toMatch(/^Running · \d+ min$/);
  expect(box.querySelector('.ops-stage-word')?.textContent).toBe('Running · ');
});

test('failed on the normal page: the error’s first sentence, its instance and code stripped, the whole of it on hover; no second failure line', () => {
  const { pipeline, progress } = normal(failedRun);

  expect(words(progress)).toEqual(['Stopped at Test server', 'old servers still live', '“Command failed on instance.”']);
  expect(progress.querySelector('.deploy-error')?.getAttribute('title')).toBe(ERROR);
  expect(pipeline.querySelector('.ops-run-failure')).toBeNull();
  expect(within(pipeline).queryByRole('link')).toBeNull();
});

test('finished on the normal page reads Complete and how long it took', () => {
  expect(words(normal(finishedRun).progress)).toEqual(['Complete', 'took 46 min']);
});

test('a run without a Beanstalk deploy looks as it did', () => {
  const plain = { ...deploying(step2), deploy: null };
  const { item } = edge(plain);
  expect(item.querySelector('.deploy-line')).toBeNull();
  expect(item.textContent).toBe('laurens-hope-site-production · DeployPipelineDeploying27 min');
});

test('Beanstalk’s error is cut to its first sentence, without the instance id or error code', () => {
  expect(shortDeployError(ERROR)).toBe('Command failed on instance.');
  expect(shortDeployError('Failed to deploy application.')).toBe('Failed to deploy application.');
  expect(shortDeployError('No sentence end here [ErrorCode: 12]')).toBe('No sentence end here');
});

// A config update: Beanstalk updating the environment by itself (the Console, the EB CLI), shown on its pipeline.
const configUpdate = (deploy: BeanstalkDeploy | null): PipelineRun => ({
  name: 'laurens-hope-site-production',
  branch: 'production',
  status: 'running',
  title: null,
  commit: null,
  startedAt: minutesAgo(6),
  finishedAt: null,
  stageNumber: null,
  stages: [],
  failedStage: null,
  error: null,
  logLines: null,
  url: 'https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/laurens-hope-site-production/view?region=us-west-2',
  deploy,
  configUpdate: true,
});

test('on the Edge, a config update names itself and shows its progress line', () => {
  const { head, progress } = edge(configUpdate(step2));
  expect(head.querySelector('.edge-line-name')?.textContent).toBe('laurens-hope-site-production · Config update');
  expect(head.textContent).toBe('laurens-hope-site-production · Config updatePipeline6 min');
  expect(words(progress)).toEqual(['Step 2 of 5', 'Remaining servers', '1 of 3', 'done ~8:15 AM']);
});

test('on the Edge, a config update with no steps says Updating', () => {
  const { item } = edge(configUpdate(null));
  expect(item.querySelector('.deploy-line')).toBeNull();
  expect(item.textContent).toBe('laurens-hope-site-production · Config updatePipelineUpdating6 min');
});

test('on the normal page, a config update says so in its header, with no stage boxes and its progress line', () => {
  const { pipeline, progress } = normal(configUpdate(step2));
  expect(pipeline.querySelector('.ops-pipeline-status')?.textContent).toBe(' · Config update');
  expect(pipeline.querySelector('.ops-pipeline-meta')?.textContent).toBe('production · started 6 min ago');
  expect(pipeline.querySelectorAll('.ops-stage')).toHaveLength(0);
  expect(words(progress)).toEqual(['Step 2 of 5', 'Remaining servers', '1 of 3', 'done ~8:15 AM']);
});
