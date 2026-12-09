// GitHub and AWS faked on one loopback port, for the browser tests that run against the real host
// (settings-real.spec.ts). Wren is started with Wren:GitHub:ApiUrl and Wren:Aws:ServiceUrl pointing here.
// Usage: node fakeCloud.mjs <port>. Only the calls Wren makes are answered: on AWS, STS GetCallerIdentity, CodePipeline
// ListPipelines, GetPipeline, ListPipelineExecutions and GetPipelineState, CodeBuild BatchGetBuilds and CloudWatch Logs
// GetLogEvents.

import { createServer } from 'node:http';

// The one token it accepts; settings-real.spec.ts pastes the same.
const GITHUB_TOKEN = 'github_pat_11E2ETEST0123456789_abcdefghijklmnopqrstuvwxyz0Zq4M';

const port = Number(process.argv[2]);
const REPOS = ['order-export', 'inventory-sync', 'wren'];

function send(response, status, body, type = 'application/json', headers = {}) {
  response.writeHead(status, { 'Content-Type': type, ...headers });
  response.end(typeof body === 'string' || Buffer.isBuffer(body) ? body : JSON.stringify(body));
}

// Started when the fake started, so its "started N ago" only grows.
const wrenStarted = new Date().toISOString();
function wrenRun() {
  return {
    id: 701,
    name: 'ci',
    path: '.github/workflows/ci.yml',
    workflow_id: 7,
    head_branch: 'issue-7',
    head_sha: 'e2e7777',
    status: 'in_progress',
    conclusion: null,
    created_at: wrenStarted,
    updated_at: wrenStarted,
    run_started_at: wrenStarted,
  };
}

function github(request, response, url) {
  const known = request.headers.authorization === `Bearer ${GITHUB_TOKEN}`;
  if (!known) return send(response, 401, { message: 'Bad credentials' });
  const headers = { 'github-authentication-token-expiration': '2030-01-01 00:00:00 UTC' };
  if (url.pathname === '/user') return send(response, 200, { login: 'e2e-user' }, 'application/json', headers);
  if (url.pathname === '/user/repos') {
    // Pushed an hour ago: older repos collapse behind "+ N more" on Pick repos.
    const pushed = new Date(Date.now() - 3_600_000).toISOString();
    const repos = REPOS.map((name) => ({ name, full_name: `e2e-org/${name}`, owner: { login: 'e2e-org' }, pushed_at: pushed }));
    return send(response, 200, repos, 'application/json', headers);
  }
  // Every repo has main and production (so a new one starts with two deploy branches) and one workflow.
  if (url.pathname.endsWith('/branches')) return send(response, 200, [{ name: 'main' }, { name: 'production' }], 'application/json', headers);
  if (url.pathname.endsWith('/actions/workflows')) {
    return send(response, 200, { total_count: 1, workflows: [{ path: '.github/workflows/ci.yml', name: 'CI' }] }, 'application/json', headers);
  }
  // wren has one run going on issue-7 (ops-sources.spec.ts); every other repo has none.
  if (url.pathname.endsWith('/actions/runs')) {
    const runs = url.pathname.includes('/e2e-org/wren/') ? [wrenRun()] : [];
    return send(response, 200, { total_count: runs.length, workflow_runs: runs }, 'application/json', headers);
  }
  if (/\/actions\/runs\/\d+\/jobs$/.test(url.pathname)) {
    const steps = ['Set up job', 'Restore', 'Unit tests', 'Publish'].map((name, index) => ({
      name,
      number: index + 1,
      status: index < 2 ? 'completed' : index === 2 ? 'in_progress' : 'queued',
      conclusion: index < 2 ? 'success' : null,
    }));
    return send(response, 200, { total_count: 1, jobs: [{ name: 'build', status: 'in_progress', conclusion: null, steps }] }, 'application/json', headers);
  }
  if (/\/actions\/workflows\/\d+\/runs$/.test(url.pathname)) return send(response, 200, { total_count: 0, workflow_runs: [] }, 'application/json', headers);
  if (url.pathname.endsWith('/commits')) return send(response, 200, [], 'application/json', headers);
  return send(response, 404, { message: 'Not Found' });
}

// The little CBOR the AWS SDK's CodePipeline client speaks (Smithy RPC v2): text up to 255 bytes, short arrays and maps.
function text(value) {
  const bytes = Buffer.from(value, 'utf8');
  const head =
    bytes.length < 24
      ? Buffer.from([0x60 | bytes.length])
      : bytes.length < 256
        ? Buffer.from([0x78, bytes.length])
        : Buffer.from([0x79, bytes.length >> 8, bytes.length & 0xff]);
  return Buffer.concat([head, bytes]);
}
// A timestamp: tag 1 (seconds since 1970) on a four-byte whole number.
function time(date) {
  const seconds = Buffer.alloc(4);
  seconds.writeUInt32BE(Math.floor(date.getTime() / 1000));
  return Buffer.concat([Buffer.from([0xc1, 0x1a]), seconds]);
}
const array = (items) => Buffer.concat([Buffer.from([0x80 | items.length]), ...items]);
const map = (pairs) => Buffer.concat([Buffer.from([0xa0 | pairs.length]), ...pairs.flat()]);
const cbor = (response, answer) => send(response, 200, answer, 'application/cbor', { 'smithy-protocol': 'rpc-v2-cbor' });

// Both pipelines build order-export through a CodeStar connection: staging from main, production from production,
// with a manual approval before it deploys.
const PIPELINES = [
  { name: 'e2e-deploy-staging', branch: 'main', approval: false },
  { name: 'e2e-deploy-production', branch: 'production', approval: true },
];

function action(name, category, provider, configuration) {
  return map([
    [text('name'), text(name)],
    [text('actionTypeId'), map([[text('category'), text(category)], [text('owner'), text('AWS')], [text('provider'), text(provider)], [text('version'), text('1')]])],
    [text('configuration'), map(Object.entries(configuration).map(([key, value]) => [text(key), text(value)]))],
  ]);
}

function pipeline({ name, branch, approval }) {
  const source = action('Source', 'Source', 'CodeStarSourceConnection', { FullRepositoryId: 'e2e-org/order-export', BranchName: branch });
  const stages = [map([[text('name'), text('Source')], [text('actions'), array([source])]])];
  if (approval) stages.push(map([[text('name'), text('Approve')], [text('actions'), array([action('Approve', 'Approval', 'Manual', {})])]]));
  stages.push(map([[text('name'), text('Deploy')], [text('actions'), array([action('Deploy', 'Deploy', 'CodeDeploy', {})])]]));
  return map([[text('pipeline'), map([[text('name'), text(name)], [text('stages'), array(stages)]])]]);
}

// What the pipelines are doing (ops-sources.spec.ts): staging is deploying; production's last run failed at its
// build, whose log the AWS source reads once.
const fakeStarted = new Date();
const minutesBefore = (minutes) => new Date(fakeStarted.getTime() - minutes * 60_000);
const BUILD_ID = 'e2e-build:7d1e';
const BUILD_LOG = Array.from({ length: 25 }, (_, index) => `[Container] e2e build log line ${index + 1}`);
const EXECUTIONS = {
  'e2e-deploy-staging': { id: 'e2e-st-2', status: 'InProgress', started: minutesBefore(2), updated: fakeStarted },
  'e2e-deploy-production': { id: 'e2e-pr-7', status: 'Failed', started: minutesBefore(30), updated: minutesBefore(25) },
};
const STATES = {
  'e2e-deploy-staging': [
    { stage: 'Source', status: 'Succeeded', changed: minutesBefore(2) },
    { stage: 'Deploy', status: 'InProgress', changed: minutesBefore(1) },
  ],
  'e2e-deploy-production': [
    { stage: 'Source', status: 'Succeeded', changed: minutesBefore(30) },
    { stage: 'Approve', status: 'Succeeded', changed: minutesBefore(28) },
    { stage: 'Deploy', status: 'Failed', changed: minutesBefore(25), build: BUILD_ID, error: 'Build terminated with state: FAILED' },
  ],
};

// Longest name first, so e2e-deploy-production is not taken for a shorter name it contains.
const pipelineIn = (body) => [...PIPELINES].sort((a, b) => b.name.length - a.name.length).find(({ name }) => body.includes(name));

function executions(name) {
  const run = EXECUTIONS[name];
  const revision = map([
    [text('actionName'), text('Source')],
    [text('revisionId'), text('e2e7c0ffee1234567')],
    [text('revisionSummary'), text('{"ProviderType":"GitHub","CommitMessage":"Order export retries"}')],
  ]);
  const summary = map([
    [text('pipelineExecutionId'), text(run.id)],
    [text('status'), text(run.status)],
    [text('startTime'), time(run.started)],
    [text('lastUpdateTime'), time(run.updated)],
    [text('sourceRevisions'), array([revision])],
  ]);
  return map([[text('pipelineExecutionSummaries'), array([summary])]]);
}

function state(name) {
  const run = EXECUTIONS[name];
  const stages = STATES[name].map(({ stage, status, changed, build, error }) => {
    const latest = [
      [text('status'), text(status)],
      [text('lastStatusChange'), time(changed)],
    ];
    if (build) latest.push([text('externalExecutionId'), text(build)]);
    if (error) latest.push([text('errorDetails'), map([[text('code'), text('JobFailed')], [text('message'), text(error)]])]);
    const action = [[text('actionName'), text(stage)], [text('latestExecution'), map(latest)]];
    if (build) action.push([text('entityUrl'), text('https://console.aws.amazon.com/codebuild/home#/projects/e2e-build')]);
    return map([
      [text('stageName'), text(stage)],
      [text('latestExecution'), map([[text('pipelineExecutionId'), text(run.id)], [text('status'), text(status)]])],
      [text('actionStates'), array([map(action)])],
    ]);
  });
  return map([[text('pipelineName'), text(name)], [text('stageStates'), array(stages)]]);
}

function aws(request, response, body) {
  if (request.url?.endsWith('/operation/ListPipelineExecutions')) return cbor(response, executions(pipelineIn(body).name));
  if (request.url?.endsWith('/operation/GetPipelineState')) return cbor(response, state(pipelineIn(body).name));
  if (request.url?.endsWith('/operation/BatchGetBuilds')) {
    const build = map([
      [text('id'), text(BUILD_ID)],
      [text('logs'), map([[text('groupName'), text('/aws/codebuild/e2e-build')], [text('streamName'), text('7d1e')]])],
    ]);
    return cbor(response, map([[text('builds'), array([build])]]));
  }
  if (request.headers['x-amz-target'] === 'Logs_20140328.GetLogEvents') {
    const limit = JSON.parse(body).limit ?? 10000;
    const at = Math.floor(fakeStarted.getTime());
    const events = BUILD_LOG.slice(-limit).map((message) => ({ timestamp: at, message, ingestionTime: at }));
    return send(response, 200, { events, nextForwardToken: 'f/e2e', nextBackwardToken: 'b/e2e' }, 'application/x-amz-json-1.1');
  }
  if (request.url?.endsWith('/operation/ListPipelines')) {
    return cbor(response, map([[text('pipelines'), array(PIPELINES.map(({ name }) => map([[text('name'), text(name)]])))]]));
  }
  if (request.url?.endsWith('/operation/GetPipeline')) {
    // The request names the pipeline in CBOR; its name shows as plain text in the body.
    const found = pipelineIn(body);
    if (!found) return send(response, 400, map([[text('__type'), text('PipelineNotFoundException')]]), 'application/cbor', { 'smithy-protocol': 'rpc-v2-cbor' });
    return cbor(response, pipeline(found));
  }
  if (body.includes('Action=GetCallerIdentity')) {
    return send(
      response,
      200,
      '<GetCallerIdentityResponse xmlns="https://sts.amazonaws.com/doc/2011-06-15/"><GetCallerIdentityResult>' +
        '<Arn>arn:aws:iam::482109371156:user/wren-e2e</Arn><UserId>AIDAE2ETEST</UserId><Account>482109371156</Account>' +
        '</GetCallerIdentityResult><ResponseMetadata><RequestId>e2e</RequestId></ResponseMetadata></GetCallerIdentityResponse>',
      'text/xml',
    );
  }
  return send(response, 400, { __type: 'UnknownOperationException' }, 'application/x-amz-json-1.1');
}

// Every call Wren made, for eval 13 (#48): Wren only reads. GitHub gets its method and path; AWS (always a POST) the
// operation it names, from the RPC path, the JSON target or the query's Action, or null when it names none.
const seen = [];
// Which providers the run's own tests said they reach (POST /api/reaches?to=github|aws): a run that ran one of them
// must have seen calls to it, so eval 13 fails if it saw none.
const reaches = new Set();

function operationOf(request, body) {
  const fromPath = /\/operation\/([A-Za-z]+)$/.exec(request.url ?? '')?.[1];
  const fromTarget = request.headers['x-amz-target']?.split('.').pop();
  const fromQuery = /(?:^|&)Action=([A-Za-z]+)/.exec(body)?.[1];
  return fromPath ?? fromTarget ?? fromQuery ?? null;
}

createServer((request, response) => {
  const url = new URL(request.url ?? '/', 'http://localhost');
  const chunks = [];
  request.on('data', (chunk) => chunks.push(chunk));
  request.on('end', () => {
    const body = Buffer.concat(chunks).toString('utf8');
    // The test run's own reads of what was seen, and the health check, aren't Wren's.
    if (url.pathname === '/api/health') return send(response, 200, { status: 'ok' });
    if (url.pathname === '/api/seen') return send(response, 200, seen);
    if (url.pathname === '/api/reaches') {
      const to = url.searchParams.get('to');
      if (request.method === 'POST' && (to === 'github' || to === 'aws')) reaches.add(to);
      return send(response, 200, [...reaches]);
    }
    // AWS calls are POSTs (STS at the root, CodePipeline under /service); everything else is GitHub's REST API.
    if (request.method === 'POST') {
      seen.push({ to: 'aws', method: 'POST', operation: operationOf(request, body) });
      aws(request, response, body);
    } else {
      seen.push({ to: 'github', method: request.method, path: url.pathname });
      github(request, response, url);
    }
  });
}).listen(port, '127.0.0.1');
