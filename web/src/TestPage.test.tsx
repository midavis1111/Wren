import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { TestPage, TestView } from './TestPage';
import type { Layout } from './layout';
import type { TestState } from './testApi';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

/** A catalog as the server sends it: two Ops groups, one event that can't apply, and Work with nothing yet. */
function catalog(testMode: boolean): TestState {
  return {
    testMode,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          {
            name: 'Claude sessions',
            events: [
              { id: 'session-start', label: 'A session starts', available: true, unavailable: null },
              { id: 'session-working', label: 'A session goes Working', available: false, unavailable: 'No simulated session is waiting' },
            ],
          },
          { name: 'GitHub Actions', events: [{ id: 'run-queue', label: 'A run is queued', available: true, unavailable: null }] },
        ],
      },
      { id: 'work', name: 'Work', scenarios: [], groups: [] },
    ],
  };
}

function show(state: TestState, layout: Layout = 'normal') {
  const calls = { mode: vi.fn(), fire: vi.fn(), reset: vi.fn(), play: vi.fn(), stop: vi.fn() };
  render(
    <TestView state={state} layout={layout} onMode={calls.mode} onFire={calls.fire} onReset={calls.reset} onPlay={calls.play} onStop={calls.stop} />,
  );
  return calls;
}

const SCENARIOS: [string, string, string][] = [
  ['busy-afternoon', 'Busy afternoon', 'Four repos, one of them quiet, with seven sessions, runs and pipelines, loaded at once.'],
  ['quiet-morning', 'Quiet morning', 'Nothing running and no sessions.'],
  ['deploy-to-live', 'Deploy from branch to live', 'One branch travels its repo’s whole path, over a minute and a half.'],
  ['bad-day', 'Bad day', 'A failed run, a failed deploy, one source gone stale and one account broken, over half a minute.'],
];

/** The catalog with Ops's scenarios as the server sends them (#41); `playing` is the one under way, if any. */
function scenariosCatalog(testMode: boolean, playing: TestState['playing'] = null): TestState {
  const state = catalog(testMode);
  state.areas[0].scenarios = SCENARIOS.map(([id, label, about]) => ({ id, label, about }));
  return { ...state, playing };
}

test('the scenarios are drawn from the catalog, above the single events, and each plays by its id', () => {
  const calls = show(scenariosCatalog(true));

  const ops = screen.getByRole('region', { name: 'Ops simulations' });
  const scenarios = within(ops).getByRole('group', { name: 'Ops scenarios' });
  expect(within(scenarios).getAllByRole('listitem').map((item) => item.textContent)).toEqual(SCENARIOS.map(([, label, about]) => `${label}${about}Play`));
  // Above the single events.
  expect(scenarios.compareDocumentPosition(within(ops).getByRole('group', { name: 'Claude sessions' })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  // Work has no scenarios, so no empty panel for them.
  expect(screen.queryByRole('group', { name: 'Work scenarios' })).toBeNull();
  expect(screen.queryByRole('status')).toBeNull();

  for (const [id, label] of SCENARIOS) {
    fireEvent.click(screen.getByRole('button', { name: `Play ${label}` }));
    expect(calls.play).toHaveBeenLastCalledWith(id);
  }
  expect(calls.stop).not.toHaveBeenCalled();
});

test('the playing scenario shows how far along it is and a Stop button; the others can still be started', () => {
  const calls = show(scenariosCatalog(true, { id: 'deploy-to-live', label: 'Deploy from branch to live', step: 3, steps: 10 }));

  const playing = screen.getByRole('listitem', { current: true });
  expect(playing.textContent).toContain('Deploy from branch to live');
  expect(within(playing).getByRole('status').textContent).toBe('Playing: step 3 of 10');
  const bar = within(playing).getByRole('progressbar') as HTMLProgressElement;
  expect([bar.value, bar.max]).toEqual([3, 10]);
  expect(within(playing).queryByRole('button', { name: 'Play Deploy from branch to live' })).toBeNull();
  expect(screen.getAllByRole('status')).toHaveLength(1);

  fireEvent.click(within(playing).getByRole('button', { name: 'Stop Deploy from branch to live' }));
  expect(calls.stop).toHaveBeenCalledOnce();
  // Starting another stops this one, on the server.
  fireEvent.click(screen.getByRole('button', { name: 'Play Bad day' }));
  expect(calls.play).toHaveBeenLastCalledWith('bad-day');
});

test('while test mode is off no scenario can be started', () => {
  const calls = show(scenariosCatalog(false));

  for (const [, label] of SCENARIOS) {
    const button = screen.getByRole('button', { name: `Play ${label}` }) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    expect(button.title).toBe('Turn test mode on first');
    fireEvent.click(button);
  }
  expect(calls.play).not.toHaveBeenCalled();
});

test('the page starts and stops a scenario through the server, and reads again', async () => {
  let state = scenariosCatalog(true);
  const calls: { method: string; url: string; body?: string }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET';
      calls.push({ method, url, body: init?.body as string | undefined });
      if (method === 'POST' && url === '/api/test/scenarios') state = scenariosCatalog(true, { id: 'bad-day', label: 'Bad day', step: 1, steps: 5 });
      if (method === 'POST' && url === '/api/test/scenarios/stop') state = scenariosCatalog(true);
      return method === 'GET' ? new Response(JSON.stringify(state), { status: 200 }) : new Response(null, { status: 204 });
    }),
  );

  render(<TestPage testMode board={null} sources={null} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Play Bad day' }));

  expect((await screen.findByRole('status')).textContent).toBe('Playing: step 1 of 5');
  expect(calls).toContainEqual({ method: 'POST', url: '/api/test/scenarios', body: JSON.stringify({ id: 'bad-day' }) });

  fireEvent.click(screen.getByRole('button', { name: 'Stop Bad day' }));

  await waitFor(() => expect(screen.queryByRole('status')).toBeNull());
  expect(calls).toContainEqual({ method: 'POST', url: '/api/test/scenarios/stop', body: undefined });
});

test('the buttons are drawn from the catalog, grouped by area and source', () => {
  show(catalog(true));

  const ops = screen.getByRole('region', { name: 'Ops simulations' });
  const sessions = within(ops).getByRole('group', { name: 'Claude sessions' });
  expect(within(sessions).getAllByRole('button').map((button) => button.textContent)).toEqual(['A session starts', 'A session goes Working']);
  expect(within(within(ops).getByRole('group', { name: 'GitHub Actions' })).getByRole('button', { name: 'A run is queued' })).toBeTruthy();
  // Work has no screens yet: its group is there, saying so.
  expect(screen.getByRole('region', { name: 'Work simulations' }).textContent).toContain('Nothing to simulate in Work yet.');
});

test('an event that can’t apply right now is unavailable and says why; the rest fire by id', () => {
  const calls = show(catalog(true));

  const working = screen.getByRole('button', { name: 'A session goes Working' }) as HTMLButtonElement;
  expect(working.disabled).toBe(true);
  expect(working.title).toBe('No simulated session is waiting');

  fireEvent.click(screen.getByRole('button', { name: 'A session starts' }));
  expect(calls.fire).toHaveBeenCalledWith('session-start');
  fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
  expect(calls.reset).toHaveBeenCalledOnce();
});

/** The Claude sessions group as the server sends it (#36): `available` names the events that have a target. */
function sessionsCatalog(available: string[]): TestState {
  const events: [string, string, string][] = [
    ['session-start', 'A session starts', ''],
    ['session-start-same-branch', 'Another session starts on the same branch', 'No simulated session to start beside'],
    ['session-working', 'A session goes Working', 'No simulated session is waiting'],
    ['session-your-turn', 'A session goes Your turn', 'No simulated session is Working'],
    ['session-needs-you', 'A session Needs you (long command)', 'No simulated session is Working'],
    ['session-fails', 'A session’s turn fails (rate limit)', 'No simulated session is Working'],
    ['session-tasks', 'A session’s task list appears', 'No Working simulated session needs a task list'],
    ['session-task-advance', 'A session’s task list advances a step', 'No Working simulated session has a step left'],
    ['subagent-start', 'A subagent starts', 'No simulated session is Working'],
    ['subagent-stop', 'A subagent stops', 'No simulated session has a subagent running'],
    ['session-ends', 'A session ends', 'No simulated session is still going'],
    ['session-last-known', 'A session is restored, last known', 'No simulated session to restore'],
  ];
  return {
    testMode: true,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          {
            name: 'Claude sessions',
            events: events.map(([id, label, why]) => ({ id, label, available: available.includes(id), unavailable: available.includes(id) ? null : why })),
          },
        ],
      },
    ],
  };
}

test('the Claude sessions group draws every session event, each unavailable with its reason on an empty board', () => {
  const calls = show(sessionsCatalog(['session-start']));

  const buttons = within(screen.getByRole('group', { name: 'Claude sessions' })).getAllByRole('button') as HTMLButtonElement[];
  expect(buttons).toHaveLength(12);
  expect(buttons.filter((button) => !button.disabled).map((button) => button.textContent)).toEqual(['A session starts']);
  expect((screen.getByRole('button', { name: 'A session’s turn fails (rate limit)' }) as HTMLButtonElement).title).toBe('No simulated session is Working');
  expect((screen.getByRole('button', { name: 'A subagent stops' }) as HTMLButtonElement).title).toBe('No simulated session has a subagent running');

  // A button that can't apply fires nothing.
  fireEvent.click(screen.getByRole('button', { name: 'A session ends' }));
  expect(calls.fire).not.toHaveBeenCalled();
});

test('with a Working session its events can be fired, each by its own id', () => {
  const working = ['session-start', 'session-start-same-branch', 'session-your-turn', 'session-needs-you', 'session-fails', 'session-tasks', 'subagent-start', 'session-ends', 'session-last-known'];
  const calls = show(sessionsCatalog(working));

  for (const [name, id] of [
    ['A session Needs you (long command)', 'session-needs-you'],
    ['A session’s turn fails (rate limit)', 'session-fails'],
    ['A session’s task list appears', 'session-tasks'],
    ['A subagent starts', 'subagent-start'],
    ['Another session starts on the same branch', 'session-start-same-branch'],
    ['A session is restored, last known', 'session-last-known'],
  ]) {
    fireEvent.click(screen.getByRole('button', { name }));
    expect(calls.fire).toHaveBeenLastCalledWith(id);
  }
  // Nothing is waiting, no list to advance, no subagent to stop.
  for (const name of ['A session goes Working', 'A session’s task list advances a step', 'A subagent stops'])
    expect((screen.getByRole('button', { name }) as HTMLButtonElement).disabled).toBe(true);
});

/** The GitHub group as the server sends it (#37): `available` names the run events that have a target. */
function gitHubCatalog(available: string[]): TestState {
  const events: [string, string, string][] = [
    ['run-queued', 'A run is queued', ''],
    ['run-starts', 'A queued run starts', 'No simulated run is queued'],
    ['run-advances', 'A run moves to its next step', 'No running simulated run has a step left'],
    ['run-passes', 'A run passes', 'No simulated run is running'],
    ['run-fails', 'A run fails at its step', 'No simulated run is running'],
    ['run-cancelled', 'A run is cancelled', 'No simulated run is queued or running'],
    ['run-slow', 'A run takes far longer than usual', 'No simulated run is running'],
    ['runs-start-together', 'Several workflows start at once', ''],
  ];
  return {
    testMode: true,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          { name: 'Claude sessions', events: [{ id: 'session-start', label: 'A session starts', available: true, unavailable: null }] },
          {
            name: 'GitHub',
            events: events.map(([id, label, why]) => ({ id, label, available: available.includes(id), unavailable: available.includes(id) ? null : why })),
          },
        ],
      },
    ],
  };
}

test('the GitHub group draws every run event; with no run, only queueing and starting several can be fired', () => {
  const calls = show(gitHubCatalog(['run-queued', 'runs-start-together']));

  const buttons = within(screen.getByRole('group', { name: 'GitHub' })).getAllByRole('button') as HTMLButtonElement[];
  expect(buttons).toHaveLength(8);
  expect(buttons.filter((button) => !button.disabled).map((button) => button.textContent)).toEqual(['A run is queued', 'Several workflows start at once']);
  expect((screen.getByRole('button', { name: 'A queued run starts' }) as HTMLButtonElement).title).toBe('No simulated run is queued');
  expect((screen.getByRole('button', { name: 'A run fails at its step' }) as HTMLButtonElement).title).toBe('No simulated run is running');

  fireEvent.click(screen.getByRole('button', { name: 'A run passes' }));
  expect(calls.fire).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Several workflows start at once' }));
  expect(calls.fire).toHaveBeenLastCalledWith('runs-start-together');
});

test('with a run running its events can be fired, each by its own id', () => {
  const calls = show(gitHubCatalog(['run-queued', 'run-advances', 'run-passes', 'run-fails', 'run-cancelled', 'run-slow', 'runs-start-together']));

  for (const [name, id] of [
    ['A run moves to its next step', 'run-advances'],
    ['A run passes', 'run-passes'],
    ['A run fails at its step', 'run-fails'],
    ['A run is cancelled', 'run-cancelled'],
    ['A run takes far longer than usual', 'run-slow'],
  ]) {
    fireEvent.click(within(screen.getByRole('group', { name: 'GitHub' })).getByRole('button', { name }));
    expect(calls.fire).toHaveBeenLastCalledWith(id);
  }
  // Nothing is queued.
  expect((screen.getByRole('button', { name: 'A queued run starts' }) as HTMLButtonElement).disabled).toBe(true);
});

/** The AWS group as the server sends it (#38): `available` names the pipeline events that have a target. */
function awsCatalog(available: string[]): TestState {
  const events: [string, string, string][] = [
    ['pipeline-starts', 'A pipeline starts', 'Every simulated pipeline is running'],
    ['pipeline-advances', 'A pipeline moves to its next stage', 'No simulated pipeline has a stage left'],
    ['pipeline-waits', 'A pipeline waits on a manual approval', 'No running simulated pipeline has an approval ahead'],
    ['pipeline-fails', 'A pipeline fails at its stage', 'No simulated pipeline is running'],
    ['pipeline-succeeds', 'A pipeline succeeds', 'No simulated pipeline is running'],
    ['build-fails', 'A CodeBuild fails, with its last log lines', 'No simulated pipeline is running a build'],
  ];
  return {
    testMode: true,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          { name: 'GitHub', events: [{ id: 'run-queued', label: 'A run is queued', available: true, unavailable: null }] },
          {
            name: 'AWS',
            events: events.map(([id, label, why]) => ({ id, label, available: available.includes(id), unavailable: available.includes(id) ? null : why })),
          },
        ],
      },
    ],
  };
}

test('the AWS group draws every pipeline event; with no pipeline, only starting one can be fired', () => {
  const calls = show(awsCatalog(['pipeline-starts']));

  const buttons = within(screen.getByRole('group', { name: 'AWS' })).getAllByRole('button') as HTMLButtonElement[];
  expect(buttons).toHaveLength(6);
  expect(buttons.filter((button) => !button.disabled).map((button) => button.textContent)).toEqual(['A pipeline starts']);
  expect((screen.getByRole('button', { name: 'A pipeline waits on a manual approval' }) as HTMLButtonElement).title).toBe('No running simulated pipeline has an approval ahead');
  expect((screen.getByRole('button', { name: 'A CodeBuild fails, with its last log lines' }) as HTMLButtonElement).title).toBe('No simulated pipeline is running a build');

  fireEvent.click(screen.getByRole('button', { name: 'A pipeline succeeds' }));
  expect(calls.fire).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'A pipeline starts' }));
  expect(calls.fire).toHaveBeenLastCalledWith('pipeline-starts');
});

test('with a pipeline running its events can be fired, each by its own id', () => {
  const calls = show(awsCatalog(['pipeline-advances', 'pipeline-waits', 'pipeline-fails', 'pipeline-succeeds', 'build-fails']));

  for (const [name, id] of [
    ['A pipeline moves to its next stage', 'pipeline-advances'],
    ['A pipeline waits on a manual approval', 'pipeline-waits'],
    ['A pipeline fails at its stage', 'pipeline-fails'],
    ['A pipeline succeeds', 'pipeline-succeeds'],
    ['A CodeBuild fails, with its last log lines', 'build-fails'],
  ]) {
    fireEvent.click(within(screen.getByRole('group', { name: 'AWS' })).getByRole('button', { name }));
    expect(calls.fire).toHaveBeenLastCalledWith(id);
  }
  // Every pipeline is already running.
  const starts = screen.getByRole('button', { name: 'A pipeline starts' }) as HTMLButtonElement;
  expect(starts.disabled).toBe(true);
  expect(starts.title).toBe('Every simulated pipeline is running');
});

/** The Local git group as the server sends it (#39): `available` names the folder events that have a target. */
function localGitCatalog(available: string[]): TestState {
  const events: [string, string, string][] = [
    ['git-uncommitted', 'A folder gets uncommitted files', ''],
    ['git-unpushed', 'A folder gets unpushed commits', ''],
    ['git-ahead', 'A folder goes ahead of its deploy branch', ''],
    ['git-behind', 'A folder goes behind its deploy branch', ''],
    ['git-fetch-old', 'A folder’s last fetch becomes old', ''],
    ['git-worktree-added', 'A worktree is added', ''],
    ['git-worktree-missing', 'A worktree’s folder goes missing', 'No simulated worktree is on this PC'],
    ['git-branch-merged', 'A branch becomes merged and could be cleaned up', ''],
    ['git-clean', 'Everything in a folder is committed and pushed', 'No simulated folder has uncommitted or unpushed work'],
  ];
  return {
    testMode: true,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          { name: 'AWS', events: [{ id: 'pipeline-starts', label: 'A pipeline starts', available: true, unavailable: null }] },
          {
            name: 'Local git',
            events: events.map(([id, label, why]) => ({ id, label, available: available.includes(id), unavailable: available.includes(id) ? null : why })),
          },
        ],
      },
    ],
  };
}

const ALWAYS_LOCAL_GIT = ['git-uncommitted', 'git-unpushed', 'git-ahead', 'git-behind', 'git-fetch-old', 'git-worktree-added', 'git-branch-merged'];

test('the Local git group draws every folder event; with clean main clones only, a worktree can’t go missing and nothing can be committed', () => {
  const calls = show(localGitCatalog(ALWAYS_LOCAL_GIT));

  const buttons = within(screen.getByRole('group', { name: 'Local git' })).getAllByRole('button') as HTMLButtonElement[];
  expect(buttons).toHaveLength(9);
  expect(buttons.filter((button) => button.disabled).map((button) => button.textContent)).toEqual([
    'A worktree’s folder goes missing',
    'Everything in a folder is committed and pushed',
  ]);
  expect((screen.getByRole('button', { name: 'A worktree’s folder goes missing' }) as HTMLButtonElement).title).toBe('No simulated worktree is on this PC');
  expect((screen.getByRole('button', { name: 'Everything in a folder is committed and pushed' }) as HTMLButtonElement).title).toBe(
    'No simulated folder has uncommitted or unpushed work',
  );

  fireEvent.click(screen.getByRole('button', { name: 'Everything in a folder is committed and pushed' }));
  expect(calls.fire).not.toHaveBeenCalled();
});

test('every Local git event fires by its own id', () => {
  const calls = show(localGitCatalog([...ALWAYS_LOCAL_GIT, 'git-worktree-missing', 'git-clean']));

  for (const [name, id] of [
    ['A folder gets uncommitted files', 'git-uncommitted'],
    ['A folder gets unpushed commits', 'git-unpushed'],
    ['A folder goes ahead of its deploy branch', 'git-ahead'],
    ['A folder goes behind its deploy branch', 'git-behind'],
    ['A folder’s last fetch becomes old', 'git-fetch-old'],
    ['A worktree is added', 'git-worktree-added'],
    ['A worktree’s folder goes missing', 'git-worktree-missing'],
    ['A branch becomes merged and could be cleaned up', 'git-branch-merged'],
    ['Everything in a folder is committed and pushed', 'git-clean'],
  ]) {
    fireEvent.click(within(screen.getByRole('group', { name: 'Local git' })).getByRole('button', { name }));
    expect(calls.fire).toHaveBeenLastCalledWith(id);
  }
});

const SOURCE_EVENTS: [string, string, string][] = [
  ['source-sessions-stale', 'Sessions goes degraded (session files can’t be read)', 'Sessions is already degraded'],
  ['source-sessions-breaks', 'Sessions breaks (an event Wren can’t read)', 'Sessions is already broken'],
  ['source-sessions-recovers', 'Sessions recovers', 'Sessions is live'],
  ['source-local-git-stale', 'Local git goes stale (after two missed reads)', 'Local git has already stopped reading'],
  ['source-local-git-breaks', 'Local git breaks', 'Local git is already broken'],
  ['source-local-git-recovers', 'Local git recovers', 'Local git is live'],
  ['source-github-stale', 'GitHub goes stale (after two missed reads)', 'GitHub has already stopped reading'],
  ['source-github-breaks', 'GitHub breaks', 'GitHub is already broken'],
  ['source-github-recovers', 'GitHub recovers', 'GitHub is live'],
  ['source-aws-stale', 'AWS goes stale (after two missed reads)', 'AWS has already stopped reading'],
  ['source-aws-breaks', 'AWS breaks', 'AWS is already broken'],
  ['source-aws-recovers', 'AWS recovers', 'AWS is live'],
  ['account-github-breaks', 'A GitHub account breaks (token expired)', 'The simulated GitHub account is already broken'],
  ['account-github-recovers', 'The GitHub account recovers', 'No simulated GitHub account is broken'],
  ['account-aws-breaks', 'An AWS account breaks (profile not found)', 'The simulated AWS account is already broken'],
  ['account-aws-recovers', 'The AWS account recovers', 'No simulated AWS account is broken'],
];

/** The Sources and accounts group as the server sends it (#40): `available` says which events can apply. */
function sourcesCatalog(available: (id: string) => boolean): TestState {
  return {
    testMode: true,
    playing: null,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        scenarios: [],
        groups: [
          { name: 'Local git', events: [{ id: 'git-uncommitted', label: 'A folder gets uncommitted files', available: true, unavailable: null }] },
          {
            name: 'Sources and accounts',
            events: SOURCE_EVENTS.map(([id, label, why]) => ({ id, label, available: available(id), unavailable: available(id) ? null : why })),
          },
        ],
      },
    ],
  };
}

test('the Sources and accounts group draws every source and account event; with everything live, nothing can recover', () => {
  const calls = show(sourcesCatalog((id) => !id.endsWith('-recovers')));

  const buttons = within(screen.getByRole('group', { name: 'Sources and accounts' })).getAllByRole('button') as HTMLButtonElement[];
  expect(buttons.map((button) => button.textContent)).toEqual(SOURCE_EVENTS.map(([, label]) => label));
  expect(buttons.filter((button) => button.disabled).map((button) => button.textContent)).toEqual([
    'Sessions recovers',
    'Local git recovers',
    'GitHub recovers',
    'AWS recovers',
    'The GitHub account recovers',
    'The AWS account recovers',
  ]);
  expect((screen.getByRole('button', { name: 'GitHub recovers' }) as HTMLButtonElement).title).toBe('GitHub is live');
  expect((screen.getByRole('button', { name: 'The AWS account recovers' }) as HTMLButtonElement).title).toBe('No simulated AWS account is broken');

  fireEvent.click(screen.getByRole('button', { name: 'GitHub recovers' }));
  expect(calls.fire).not.toHaveBeenCalled();
  for (const [id, label] of SOURCE_EVENTS.filter(([id]) => !id.endsWith('-recovers'))) {
    fireEvent.click(screen.getByRole('button', { name: label }));
    expect(calls.fire).toHaveBeenLastCalledWith(id);
  }
});

test('with every source and account off, each recovers by its own id and none can go off again', () => {
  const calls = show(sourcesCatalog((id) => id.endsWith('-recovers')));

  const group = within(screen.getByRole('group', { name: 'Sources and accounts' }));
  for (const [id, label, why] of SOURCE_EVENTS) {
    const button = group.getByRole('button', { name: label }) as HTMLButtonElement;
    if (id.endsWith('-recovers')) {
      fireEvent.click(button);
      expect(calls.fire).toHaveBeenLastCalledWith(id);
    } else {
      expect(button.disabled).toBe(true);
      expect(button.title).toBe(why);
    }
  }
  expect(calls.fire).toHaveBeenCalledTimes(6);
});

test('while test mode is off the switch says so, and nothing can be fired or reset', () => {
  const calls = show(catalog(false));

  const toggle = screen.getByRole('switch', { name: 'Test mode' });
  expect(toggle.getAttribute('aria-checked')).toBe('false');
  expect(toggle.textContent).toBe('Off');
  for (const name of ['A session starts', 'A session goes Working', 'A run is queued', 'Reset']) {
    const button = screen.getByRole('button', { name }) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    expect(button.title).toBe('Turn test mode on first');
  }

  fireEvent.click(toggle);
  expect(calls.mode).toHaveBeenCalledWith(true);
});

test('while test mode is on the switch turns it off', () => {
  const calls = show(catalog(true));

  const toggle = screen.getByRole('switch', { name: 'Test mode' });
  expect(toggle.getAttribute('aria-checked')).toBe('true');
  fireEvent.click(toggle);
  expect(calls.mode).toHaveBeenCalledWith(false);
});

test('on the strip every control is a large one', () => {
  show(catalog(true), 'strip');

  expect(screen.getByRole('switch', { name: 'Test mode' }).getAttribute('data-size')).toBe('large');
  for (const button of screen.getAllByRole('button')) expect(button.getAttribute('data-size')).toBe('large');
});

test('the page reads the catalog from the server, fires through it, and reads again', async () => {
  let state = catalog(true);
  const calls: { method: string; url: string; body?: string }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET';
      calls.push({ method, url, body: init?.body as string | undefined });
      if (method === 'POST' && url === '/api/test/events') {
        state = catalog(true);
        state.areas[0].groups[0].events[1] = { id: 'session-working', label: 'A session goes Working', available: true, unavailable: null };
        return new Response(null, { status: 204 });
      }
      return new Response(JSON.stringify(state), { status: 200 });
    }),
  );

  render(<TestPage testMode board={null} sources={null} />);
  fireEvent.click(await screen.findByRole('button', { name: 'A session starts' }));

  await waitFor(() => expect((screen.getByRole('button', { name: 'A session goes Working' }) as HTMLButtonElement).disabled).toBe(false));
  expect(calls).toContainEqual({ method: 'POST', url: '/api/test/events', body: JSON.stringify({ id: 'session-start' }) });
});

test('a call the server refuses is said on the page', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (_url: string, init?: RequestInit) =>
      (init?.method ?? 'GET') === 'GET' ? new Response(JSON.stringify(catalog(true)), { status: 200 }) : new Response(null, { status: 409 }),
    ),
  );

  render(<TestPage testMode board={null} sources={null} />);
  fireEvent.click(await screen.findByRole('button', { name: 'A session starts' }));

  expect((await screen.findByRole('alert')).textContent).toContain('Wren couldn’t do that');
});
