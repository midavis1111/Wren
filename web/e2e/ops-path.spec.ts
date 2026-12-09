import { expect, test, type Page } from '@playwright/test';
import { LAYOUTS } from './opsEvents';

// The path of work and the quiet repos (#33) in Edge, with every source faked in the page: the board stream is
// replaced before the page loads, so Local git reads fresh, GitHub broken and AWS stale, whatever the host has.

const LH = 'laurenshope/inventory';
const QUIET = 'midavis1111/shared-lib';

function minutesAgo(minutes: number) {
  return new Date(Date.now() - minutes * 60_000).toISOString();
}

function streams() {
  const session = {
    id: 'path-1',
    branch: 'issue-142-bins',
    issue: 142,
    state: 'working',
    stateSince: minutesAgo(2),
    lastEventAt: minutesAgo(1),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: null,
    tasks: null,
    subagents: 0,
  };
  const board = { repos: [{ repo: LH, sessions: [session] }], failures: [], source: { status: 'ok', since: null } };
  const folder = (branch: string, more: Record<string, unknown>) => ({
    path: `D:\\Repos\\${branch}`,
    branch,
    isMain: false,
    missing: false,
    uncommitted: 0,
    unpushed: 0,
    ahead: 0,
    behind: 0,
    mergedInto: [],
    ...more,
  });
  const local = (repo: string, deployBranches: string[], folders: unknown[]) => ({
    repo,
    status: 'ok',
    since: null,
    problem: null,
    against: deployBranches[0],
    lastFetchAt: minutesAgo(5),
    mergedBranches: 0,
    folders,
    deployBranches,
    deploys: true,
  });
  const sources = {
    localGit: {
      status: 'fresh',
      since: minutesAgo(30),
      readAt: minutesAgo(0),
      problem: null,
      data: {
        [LH]: local(LH, ['staging', 'main'], [folder('master', { isMain: true, mergedInto: ['staging', 'main'] }), folder('issue-142-bins', { mergedInto: ['staging'] })]),
        [QUIET]: local(QUIET, ['main'], [folder('main', { isMain: true, mergedInto: ['main'] })]),
      },
    },
    github: { status: 'broken', since: minutesAgo(4), readAt: minutesAgo(6), problem: 'No GitHub account can be read', data: { repos: {}, accounts: {} } },
    aws: {
      status: 'stale',
      since: minutesAgo(2),
      readAt: minutesAgo(3),
      problem: null,
      data: {
        repos: {
          [LH]: {
            repo: LH,
            accountId: 'aws-1',
            status: 'ok',
            since: null,
            problem: null,
            pipelines: [
              {
                name: 'inventory-staging',
                branch: 'staging',
                status: 'succeeded',
                title: 'Bin transfer cleanup',
                commit: 'a41c9e2',
                startedAt: minutesAgo(30),
                finishedAt: minutesAgo(20),
                stageNumber: null,
                stages: [
                  { name: 'Source', state: 'done', seconds: null },
                  { name: 'Build', state: 'done', seconds: null },
                  { name: 'Deploy', state: 'done', seconds: null },
                ],
                failedStage: null,
                error: null,
                logLines: null,
              },
            ],
          },
        },
        accounts: {},
      },
    },
  };
  return { board, sources };
}

/** Replaces the board stream with one that sends the faked board and sources once and stays open. */
async function fakeStream(page: Page, edit: (events: ReturnType<typeof streams>) => void = () => {}) {
  const events = streams();
  edit(events);
  await page.addInitScript((events) => {
    class FakeStream extends EventTarget {
      readonly url: string;
      constructor(url: string) {
        super();
        this.url = url;
        setTimeout(() => {
          this.dispatchEvent(new MessageEvent('board', { data: JSON.stringify(events.board) }));
          this.dispatchEvent(new MessageEvent('sources', { data: JSON.stringify(events.sources) }));
        }, 50);
      }
      close() {}
    }
    (window as unknown as { EventSource: unknown }).EventSource = FakeStream;
  }, events);
}

/** The words in a path step that break across two lines: none should. */
async function brokenWords(page: Page): Promise<string[]> {
  return page.locator('.ops-path .ops-stage-box > span').evaluateAll((spans) =>
    spans.flatMap((span) => {
      const text = span.firstChild;
      if (!text || text.nodeType !== Node.TEXT_NODE) return [];
      const broken: string[] = [];
      for (const match of (text.textContent ?? '').matchAll(/\S+/g)) {
        const range = document.createRange();
        range.setStart(text, match.index);
        range.setEnd(text, match.index + match[0].length);
        if (range.getClientRects().length > 1) broken.push(match[0]);
      }
      return broken;
    }),
  );
}

test('at 1440 wide with six steps, a deploying step wraps between words, never inside one', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1500 });
  await fakeStream(page, (events) => {
    events.sources.localGit.data[LH].deployBranches = ['staging', 'main', 'production'];
    Object.assign(events.sources.aws.data.repos[LH].pipelines[0], {
      status: 'running',
      finishedAt: null,
      stageNumber: 2,
      stages: [
        { name: 'Source', state: 'done', seconds: null },
        { name: 'Build', state: 'running', seconds: 120 },
        { name: 'Deploy', state: 'notReached', seconds: null },
      ],
    });
  });
  await page.goto(`/ops?repo=${encodeURIComponent(LH)}`);

  const path = page.getByRole('group', { name: 'Path of issue-142-bins' });
  await expect(path.locator('.ops-path-step')).toHaveCount(6);
  await expect(path.locator('[data-step="On staging"]')).toContainText('Deploying, 2 of 3');
  expect(await brokenWords(page)).toEqual([]);
});

for (const [layout, size] of LAYOUTS) {
  test(`${layout} layout: a branch merged into staging shows staging deployed and main not reached, with GitHub broken and AWS stale`, async ({ page }) => {
    await page.setViewportSize(size);
    await fakeStream(page);
    await page.goto(`/ops?repo=${encodeURIComponent(LH)}`);

    const path = page.getByRole('group', { name: 'Path of issue-142-bins' });
    const steps = path.locator('.ops-path-step');
    await expect(steps).toHaveCount(5);
    await expect(steps.nth(1)).toContainText('Pushed');
    await expect(steps.nth(2)).toContainText('Can’t read');
    await expect(path.locator('[data-step="On staging"] .ops-stage-box')).toHaveAttribute('data-state', 'done');
    await expect(path.locator('[data-step="On staging"]')).toContainText('Deployed');
    await expect(path.locator('[data-step="On main"] .ops-stage-box')).toHaveAttribute('data-state', 'notReached');

    if (layout === 'normal') {
      const pills = page.getByRole('list', { name: 'Sources' });
      await expect(pills).toContainText('GitHub broken');
      await expect(pills.getByRole('listitem').filter({ hasText: 'AWS' })).toHaveText(/AWS · read 3 min ago/);
    }
  });

  test(`${layout} layout: a watched repo with nothing in 24 hours sits on the quiet line (no column on the Edge)`, async ({ page }) => {
    await page.setViewportSize(size);
    await fakeStream(page);
    await page.goto('/ops');

    if (layout === 'strip') {
      // The Edge has no quiet line (#48): a quiet repo has no column, and the board still draws.
      await expect(page.getByRole('main').locator('.edge')).toBeVisible();
      await expect(page.getByRole('region', { name: QUIET })).toHaveCount(0);
      return;
    }
    const quiet = page.locator('details.ops-quiet');
    await expect(quiet.locator('summary')).toHaveText('1 quiet repo');
    await expect(quiet.getByRole('link', { name: QUIET })).toBeHidden();
    await quiet.locator('summary').click();
    await expect(quiet.getByRole('link', { name: QUIET })).toBeVisible();
    await expect(quiet).toContainText(`${QUIET} · nothing in 24 hours`);
  });
}
