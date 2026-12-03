// GitHub and AWS faked on one loopback port, for the browser tests that run against the real host
// (settings-real.spec.ts). Wren is started with Wren:GitHub:ApiUrl and Wren:Aws:ServiceUrl pointing here.
// Usage: node fakeCloud.mjs <port>. Only the calls Wren's checks make are answered: on AWS, STS GetCallerIdentity
// and CodePipeline ListPipelines and GetPipeline.

import { createServer } from 'node:http';

// The one token it accepts; settings-real.spec.ts pastes the same.
const GITHUB_TOKEN = 'github_pat_11E2ETEST0123456789_abcdefghijklmnopqrstuvwxyz0Zq4M';

const port = Number(process.argv[2]);
const REPOS = ['order-export', 'inventory-sync', 'wren'];

function send(response, status, body, type = 'application/json', headers = {}) {
  response.writeHead(status, { 'Content-Type': type, ...headers });
  response.end(typeof body === 'string' || Buffer.isBuffer(body) ? body : JSON.stringify(body));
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
  if (url.pathname.endsWith('/actions/runs')) return send(response, 200, { total_count: 0, workflow_runs: [] }, 'application/json', headers);
  if (url.pathname.endsWith('/commits')) return send(response, 200, [], 'application/json', headers);
  return send(response, 404, { message: 'Not Found' });
}

// The little CBOR the AWS SDK's CodePipeline client speaks (Smithy RPC v2): text up to 255 bytes, short arrays and maps.
function text(value) {
  const bytes = Buffer.from(value, 'utf8');
  const head = bytes.length < 24 ? Buffer.from([0x60 | bytes.length]) : Buffer.from([0x78, bytes.length]);
  return Buffer.concat([head, bytes]);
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

function aws(request, response, body) {
  if (request.url?.endsWith('/operation/ListPipelines')) {
    return cbor(response, map([[text('pipelines'), array(PIPELINES.map(({ name }) => map([[text('name'), text(name)]])))]]));
  }
  if (request.url?.endsWith('/operation/GetPipeline')) {
    // The request names the pipeline in CBOR; its name shows as plain text in the body. Longest name first, so
    // e2e-deploy-production is not taken for a shorter name it contains.
    const found = [...PIPELINES].sort((a, b) => b.name.length - a.name.length).find(({ name }) => body.includes(name));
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

createServer((request, response) => {
  const url = new URL(request.url ?? '/', 'http://localhost');
  const chunks = [];
  request.on('data', (chunk) => chunks.push(chunk));
  request.on('end', () => {
    const body = Buffer.concat(chunks).toString('utf8');
    // AWS calls are POSTs (STS at the root, CodePipeline under /service); everything else is GitHub's REST API.
    if (request.method === 'POST') aws(request, response, body);
    else if (url.pathname === '/api/health') send(response, 200, { status: 'ok' });
    else github(request, response, url);
  });
}).listen(port, '127.0.0.1');
