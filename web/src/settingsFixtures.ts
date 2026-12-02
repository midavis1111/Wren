import type { AwsProfile, CandidateGroup, DeployBranch, Settings, WatchedRepo, Workflow } from './settingsModel';

/**
 * Made-up Settings, as Design's boards draw them, for tests and the walk only (the app never imports this).
 * Every time is relative to `now`, so ages match the boards ("expired 2 days ago") whatever day it runs.
 * NOW is the boards' own moment, Dec 2, 2026 at 2:12 PM CT, for tests that check exact days.
 */
export const NOW = '2026-12-02T20:12:00.000Z';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

const ago = (now: Date, ms: number) => new Date(now.getTime() - ms).toISOString();
const ahead = (now: Date, ms: number) => new Date(now.getTime() + ms).toISOString();

export const ROOTS = ['C:\\Users\\mike\\source\\repos', 'D:\\dev'];

const ciOnly = (name: string, now: Date, pushed: number, workflows = ['ci.yml', 'e2e.yml']): DeployBranch => ({
  name,
  exists: true,
  lastPushAt: ago(now, pushed),
  workflows,
  pipeline: null,
});

const deploys = (repo: string, name: string, now: Date, pushed: number, stages: number, approval: boolean): DeployBranch => ({
  name,
  exists: true,
  lastPushAt: ago(now, pushed),
  workflows: ['ci.yml'],
  pipeline: { name: `${repo}-deploy-${name}`, stages, approval },
});

const WORKFLOWS: Workflow[] = [
  { file: 'ci.yml', name: 'CI', runsOn: 'every branch' },
  { file: 'e2e.yml', name: 'E2E tests', runsOn: 'master, staging' },
  { file: 'nightly.yml', name: 'Nightly data check', runsOn: 'schedule · 2:00 AM CT' },
];

function watched(
  now: Date,
  repo: string,
  fullName: string,
  githubAccountId: string,
  awsAccountId: string | null,
  deployBranches: DeployBranch[],
  onPc = true,
): WatchedRepo {
  return {
    repo,
    fullName,
    githubAccountId,
    awsAccountId,
    workBranches: 'issue-*',
    deployBranches,
    workflows: deployBranches.some((branch) => branch.workflows.length > 0) ? WORKFLOWS : [],
    pipelinesCheckedAt: ago(now, 2 * MINUTE),
    folder: onPc ? { path: `${ROOTS[0]}\\${repo.slice(repo.lastIndexOf('/') + 1)}`, branch: 'main' } : null,
    readAt: ago(now, 2 * MINUTE),
  };
}

/** The busy home page: four accounts (two broken), eight watched repos, one not on this PC. */
export function busySettings(now: Date): Settings {
  const expiredAt = ago(now, 2 * DAY + 2 * MINUTE);
  const lastGood = ago(now, 2 * DAY + 3 * MINUTE);
  const checked = ago(now, 2 * MINUTE);

  const inventory = watched(now, 'laurens-hope-inventory', 'laurens-hope/laurens-hope-inventory', 'gh-work', 'aws-work', [
    ciOnly('master', now, 2 * HOUR),
    { ...deploys('laurens-hope-inventory-admin', 'staging', now, DAY, 4, false) },
    { ...deploys('laurens-hope-inventory-admin', 'production', now, 3 * DAY, 5, true) },
  ]);
  inventory.folder = { path: `${ROOTS[0]}\\laurens-hope-inventory`, branch: 'issue-142' };
  // The GitHub account is broken, so its branches and workflows are from the last good read.
  inventory.readAt = lastGood;

  const work = (repo: WatchedRepo) => ({ ...repo, readAt: lastGood });

  return {
    checkedAt: checked,
    accounts: [
      {
        id: 'gh-work',
        provider: 'github',
        name: 'GitHub · work',
        health: { state: 'expired', since: expiredAt },
        checkedAt: checked,
        lastGoodAt: lastGood,
        login: 'mdavis-lh',
        owner: 'laurens-hope',
        tokenLast4: 'a7Q2',
        permissions: ['contents', 'actions', 'issues', 'deployments'],
        expiresAt: expiredAt,
        repoCount: 19,
      },
      {
        id: 'gh-personal',
        provider: 'github',
        name: 'GitHub · personal',
        health: { state: 'ok' },
        checkedAt: checked,
        lastGoodAt: checked,
        login: 'midavis1111',
        owner: 'midavis1111',
        tokenLast4: '9fKc',
        permissions: ['contents', 'actions', 'issues', 'deployments'],
        expiresAt: ahead(now, 40 * DAY),
        repoCount: 8,
      },
      {
        id: 'aws-work',
        provider: 'aws',
        name: 'AWS · work',
        health: { state: 'ok' },
        checkedAt: checked,
        lastGoodAt: checked,
        profile: 'lh-ops',
        profileKind: 'sso',
        region: 'us-east-1',
        accountNumber: '482109371156',
        signedInAs: 'WrenRead',
        pipelineCount: 9,
        pipelinesOnWatched: 6,
        signInEndsAt: ahead(now, 8 * HOUR),
      },
      {
        id: 'aws-personal',
        provider: 'aws',
        name: 'AWS · personal',
        health: { state: 'failing', since: ago(now, 3 * HOUR), reason: 'signedOut' },
        checkedAt: checked,
        lastGoodAt: ago(now, 3 * HOUR + 5 * MINUTE),
        profile: 'personal',
        profileKind: 'sso',
        region: 'us-east-2',
        accountNumber: '731022084419',
        signedInAs: 'WrenRead',
        pipelineCount: 2,
        pipelinesOnWatched: 2,
        signInEndsAt: ago(now, 3 * HOUR),
      },
    ],
    watched: [
      work(
        watched(now, 'laurens-hope-site', 'laurens-hope/laurens-hope-site', 'gh-work', 'aws-work', [
          deploys('laurens-hope-site', 'master', now, 2 * HOUR, 4, false),
          deploys('laurens-hope-site', 'production', now, 2 * DAY, 5, true),
        ]),
      ),
      inventory,
      work(
        watched(now, 'laurens-hope-media-site', 'laurens-hope/laurens-hope-media-site', 'gh-work', 'aws-work', [
          ciOnly('master', now, DAY),
          deploys('laurens-hope-media-site', 'production', now, 6 * DAY, 4, true),
        ]),
      ),
      work(watched(now, 'laurens-hope-shared', 'laurens-hope/laurens-hope-shared', 'gh-work', null, [ciOnly('main', now, 4 * DAY, ['ci.yml'])])),
      work(
        watched(now, 'laurens-hope-locket', 'laurens-hope/laurens-hope-locket', 'gh-work', 'aws-work', [
          ciOnly('master', now, 3 * DAY),
          deploys('laurens-hope-locket', 'production', now, 5 * DAY, 4, true),
        ]),
      ),
      watched(now, 'midavis1111/Wren', 'midavis1111/Wren', 'gh-personal', null, [ciOnly('main', now, 20 * MINUTE, ['ci.yml'])]),
      watched(now, 'midavis1111/MorningWord', 'midavis1111/MorningWord', 'gh-personal', 'aws-personal', [
        deploys('morningword', 'main', now, 2 * HOUR, 4, false),
      ]),
      watched(now, 'midavis1111/Vermeer', 'midavis1111/Vermeer', 'gh-personal', 'aws-personal', [deploys('vermeer', 'main', now, 2 * DAY, 4, false)], false),
    ],
    onThisPc: { sessions: { hookInstalledAt: ago(now, 4 * DAY) }, roots: ROOTS },
    candidateCount: 27,
  };
}

/** Day one: the hook is sending sessions, nothing else is connected. */
export function dayOneSettings(now: Date): Settings {
  return {
    checkedAt: null,
    accounts: [],
    watched: [],
    onThisPc: { sessions: { hookInstalledAt: ago(now, 4 * DAY) }, roots: ROOTS },
    candidateCount: 0,
  };
}

/** What each account can see, for Pick repos (19 work repos, 8 personal; the older ones collapse). */
export function busyCandidates(now: Date): { groups: CandidateGroup[] } {
  const repo = (owner: string, name: string, pushed: number, onThisPc: boolean, pipelines: number, withOwner: boolean) => ({
    repo: withOwner ? `${owner}/${name}` : name,
    fullName: `${owner}/${name}`,
    pushedAt: ago(now, pushed),
    onThisPc,
    pipelines,
  });
  const work = (name: string, pushed: number, onThisPc: boolean, pipelines: number) => repo('laurens-hope', name, pushed, onThisPc, pipelines, false);
  const mine = (name: string, pushed: number, onThisPc: boolean, pipelines: number) => repo('midavis1111', name, pushed, onThisPc, pipelines, true);
  const old = (index: number) => 200 * DAY + index * 20 * DAY;

  return {
    groups: [
      {
        accountId: 'gh-work',
        owner: 'laurens-hope',
        readAt: ago(now, 2 * DAY + 3 * MINUTE),
        repos: [
          work('laurens-hope-site', 2 * HOUR, true, 2),
          work('laurens-hope-inventory', HOUR, true, 2),
          work('laurens-hope-media-site', DAY, true, 1),
          work('laurens-hope-locket', 3 * DAY, true, 1),
          work('laurens-hope-shared', 4 * DAY, true, 0),
          work('order-export-lambda', 9 * DAY, true, 1),
          work('laurens-hope-email-templates', 21 * DAY, false, 0),
          work('avatax-sync', 35 * DAY, true, 1),
          work('braintree-webhooks', 60 * DAY, false, 0),
          work('laurens-hope-admin-legacy', 150 * DAY, true, 0),
          ...['old-checkout', 'ups-rates', 'gift-cards', 'legacy-reports', 'feed-builder', 'promo-banners', 'image-resizer', 'sitemap-gen', 'review-import'].map(
            (name, index) => work(name, old(index), false, 0),
          ),
        ],
      },
      {
        accountId: 'gh-personal',
        owner: 'midavis1111',
        readAt: ago(now, 2 * MINUTE),
        repos: [
          mine('Wren', 20 * MINUTE, true, 0),
          mine('MorningWord', 2 * HOUR, true, 1),
          mine('Vermeer', 2 * DAY, false, 1),
          mine('stream-deck-plugins', 21 * DAY, true, 0),
          mine('packtracker', 60 * DAY, false, 0),
          ...['dotfiles', 'advent-of-code', 'old-blog'].map((name, index) => mine(name, old(index), false, 0)),
        ],
      },
    ],
  };
}

export const AWS_PROFILES: AwsProfile[] = [
  { name: 'lh-ops', kind: 'sso', account: '482109371156', region: 'us-east-1' },
  { name: 'personal', kind: 'sso', account: '731022084419', region: 'us-east-2' },
  { name: 'default', kind: 'keys', account: '482109371156', region: 'us-east-1' },
];
