import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { OpsView } from './OpsBoard';
import { ANSWER_ASK, type AskView, type DiffFiles, type DiffLines } from './opsApi';
import type { Board } from './sessionBoard';
import { NOT_CONNECTED } from './opsModel';

/*
 * Show the diff on the open card (#47): the card's middle swaps to the session's changed files, a tap on one shows its
 * lines with ‹ Files to go back, and the Ask's buttons and reply box stay in view and working throughout.
 */

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const now = new Date(Date.UTC(2026, 11, 7, 18, 0, 0));

const question: AskView = {
  id: 'q-1',
  sessionId: 's-2',
  branch: 'issue-47',
  kind: 'question',
  tool: null,
  text: 'Shall I commit it?',
  buttons: ['commit'],
  openedAt: new Date(now.getTime() - 120_000).toISOString(),
  state: 'open',
  prompt: 'Build the report',
  message: 'Built it.\n\nShall I commit it?',
  options: null,
  more: null,
};

const board: Board = {
  repos: [
    {
      repo: 'acme/widgets',
      sessions: [
        {
          id: 's-2',
          branch: 'issue-47',
          issue: 47,
          state: 'yourTurn',
          stateSince: now.toISOString(),
          lastEventAt: now.toISOString(),
          lastKnown: false,
          lastPrompt: null,
          lastMessage: null,
          request: null,
          tasks: null,
          subagents: 0,
        },
      ],
      asks: [question],
    },
  ],
  failures: [],
  source: { status: 'ok', since: null },
};

const files: DiffFiles = {
  status: 'ok',
  files: [
    { path: 'src/Report.cs', added: 6, removed: 3, untracked: false, binary: false },
    { path: 'src/Query.cs', added: 4, removed: 0, untracked: true, binary: false },
  ],
  tooBig: false,
};

const lines: DiffLines = { path: 'src/Report.cs', lines: ['@@ -1,3 +1,3 @@', ' one', '-two', '+TWO'], tooBig: false, binary: false };

/** Answers each URL from the table; anything else is a 404. Records every request. */
function stubFetch(routes: Record<string, { status: number; body?: unknown }>) {
  const calls: { url: string; method: string; body: unknown }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method ?? 'GET', body: init?.body ? JSON.parse(init.body as string) : null });
      const route = routes[url] ?? { status: 404 };
      return new Response(route.body === undefined ? null : JSON.stringify(route.body), { status: route.status });
    }),
  );
  return calls;
}

function openTheCard() {
  render(<OpsView board={board} now={now} layout="strip" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);
  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-question')!);
  return screen.getByRole('dialog');
}

const DIFF = '/api/ops/diff?session=s-2';
const FILE = '/api/ops/diff/file?session=s-2&path=src%2FReport.cs';

test('Show the diff swaps the card’s middle for the files, each with its path, green +n and red −n', async () => {
  const calls = stubFetch({ [DIFF]: { status: 200, body: files } });
  const card = openTheCard();

  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));

  const list = await within(card).findByRole('list', { name: 'Changed files' });
  expect(within(card).queryByLabelText('Claude’s message')).toBeNull();
  const rows = within(list).getAllByRole('button');
  expect(rows.map((row) => row.querySelector('.ops-diff-path')!.textContent)).toEqual(['src/Report.cs', 'src/Query.cs']);
  expect(rows[0].querySelector('.ops-diff-added')!.textContent).toBe('+6');
  expect(rows[0].querySelector('.ops-diff-removed')!.textContent).toBe('−3');
  expect(rows[1].textContent).toContain('new');
  // Asked by session id, never a folder.
  expect(calls.map((call) => call.url)).toEqual([DIFF]);
  expect(within(card).getByRole('button', { name: 'Commit it' })).toBeTruthy();

  // Hide the diff brings the message back.
  fireEvent.click(within(card).getByRole('button', { name: 'Hide the diff' }));
  expect(within(card).getByLabelText('Claude’s message').textContent).toBe(question.message);
});

test('a tap on a file shows its changed lines, each marked added, removed or hunk, and ‹ Files goes back', async () => {
  const calls = stubFetch({ [DIFF]: { status: 200, body: files }, [FILE]: { status: 200, body: lines } });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  fireEvent.click(await within(card).findByRole('button', { name: /src\/Report\.cs/ }));

  const shown = await within(card).findByRole('region', { name: 'Lines of src/Report.cs' });
  expect([...shown.querySelectorAll('.ops-diff-line')].map((line) => [line.getAttribute('data-kind'), line.textContent])).toEqual([
    ['hunk', '@@ -1,3 +1,3 @@'],
    ['context', ' one'],
    ['removed', '-two'],
    ['added', '+TWO'],
  ]);
  expect(calls.map((call) => call.url)).toEqual([DIFF, FILE]);
  expect(within(card).getByRole('button', { name: 'Commit it' })).toBeTruthy();

  fireEvent.click(within(card).getByRole('button', { name: '‹ Files' }));
  expect(await within(card).findByRole('list', { name: 'Changed files' })).toBeTruthy();
});

test('Commit it still answers its Ask while the diff is showing', async () => {
  const calls = stubFetch({ [DIFF]: { status: 200, body: files }, [FILE]: { status: 200, body: lines }, [ANSWER_ASK]: { status: 204 } });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  fireEvent.click(await within(card).findByRole('button', { name: /src\/Report\.cs/ }));
  await within(card).findByRole('region', { name: 'Lines of src/Report.cs' });

  fireEvent.click(within(card).getByRole('button', { name: 'Commit it' }));

  await waitFor(() => expect(calls.filter((call) => call.method === 'POST')).toEqual([{ url: ANSWER_ASK, method: 'POST', body: { id: 'q-1', key: 'commit' } }]));
});

test('too many files, or too many lines, say "Too big to show here, see it in Code"', async () => {
  stubFetch({ [DIFF]: { status: 200, body: { ...files, tooBig: true } }, [FILE]: { status: 200, body: { ...lines, tooBig: true } } });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));

  expect(await within(card).findByText('Too big to show here, see it in Code')).toBeTruthy();
  fireEvent.click(within(card).getByRole('button', { name: /src\/Report\.cs/ }));
  await within(card).findByRole('region', { name: 'Lines of src/Report.cs' });
  expect(within(card).getByText('Too big to show here, see it in Code')).toBeTruthy();
});

test('a folder that isn’t a git work tree says No diff; a clean one, No changes; a failed read can be tried again', async () => {
  stubFetch({ [DIFF]: { status: 200, body: { status: 'noDiff', files: [], tooBig: false } } });
  let card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  expect(await within(card).findByText('No diff')).toBeTruthy();
  cleanup();

  stubFetch({ [DIFF]: { status: 200, body: { status: 'ok', files: [], tooBig: false } } });
  card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  expect(await within(card).findByText('No changes.')).toBeTruthy();
  cleanup();

  const calls = stubFetch({ [DIFF]: { status: 503 } });
  card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  expect(await within(card).findByText('Couldn’t read the diff.')).toBeTruthy();
  fireEvent.click(within(card).getByRole('button', { name: 'Try again' }));
  await waitFor(() => expect(calls).toHaveLength(2));
});

test('an untracked file too big to count shows "too big" in place of its +n and −n', async () => {
  stubFetch({
    [DIFF]: { status: 200, body: { ...files, files: [{ path: 'data/dump.sql', added: 0, removed: 0, untracked: true, binary: false, tooBig: true }, ...files.files] } },
  });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));

  const list = await within(card).findByRole('list', { name: 'Changed files' });
  const [big, report] = within(list).getAllByRole('button');
  expect([...big.querySelectorAll('.ops-diff-tag')].map((tag) => tag.textContent)).toEqual(['new', 'too big']);
  expect(big.querySelector('.ops-diff-added')).toBeNull();
  expect(big.querySelector('.ops-diff-removed')).toBeNull();
  expect(report.querySelector('.ops-diff-added')!.textContent).toBe('+6');
});

test('a file with no line changes (a mode or submodule change) says "No line changes."', async () => {
  stubFetch({ [DIFF]: { status: 200, body: files }, [FILE]: { status: 200, body: { ...lines, lines: [] } } });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  fireEvent.click(await within(card).findByRole('button', { name: /src\/Report\.cs/ }));

  const shown = await within(card).findByRole('region', { name: 'Lines of src/Report.cs' });
  expect(await within(shown).findByText('No line changes.')).toBeTruthy();
  expect(shown.querySelector('.ops-diff-lines')).toBeNull();
});

test('with the diff open, Next on the stack shows the next Ask’s message and reads no diff for its session', async () => {
  const second: AskView = {
    ...question,
    id: 'q-3',
    sessionId: 's-3',
    branch: 'issue-48',
    text: 'Shall I push it?',
    prompt: 'Fix the query',
    message: 'Fixed it.\n\nShall I push it?',
    openedAt: new Date(now.getTime() - 60_000).toISOString(),
  };
  const two: Board = {
    ...board,
    repos: [
      {
        ...board.repos[0],
        sessions: [...board.repos[0].sessions, { ...board.repos[0].sessions[0], id: 's-3', branch: 'issue-48', issue: 48 }],
        asks: [question, second],
      },
    ],
  };
  const calls = stubFetch({ [DIFF]: { status: 200, body: files } });
  render(<OpsView board={two} now={now} layout="strip" repo={null} feeds={NOT_CONNECTED} armAfterMs={0} />);
  fireEvent.click(screen.getByRole('article', { name: 'Your turn' }).querySelector('.ops-ask-question')!);
  const card = screen.getByRole('dialog');
  expect(within(card).getByLabelText('Claude’s message').textContent).toBe(question.message);

  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  await within(card).findByRole('list', { name: 'Changed files' });
  const side = within(card).getByRole('complementary', { name: 'Also in this repo' });
  fireEvent.click(within(side).getByRole('button', { name: /Fix the query/ }));

  expect(within(screen.getByRole('dialog')).getByLabelText('Claude’s message').textContent).toBe(second.message);
  await new Promise((resolve) => setTimeout(resolve, 20));
  expect(calls.map((call) => call.url)).toEqual([DIFF]);
});

test('a file that has left the list since says so, with ‹ Files to go back', async () => {
  stubFetch({ [DIFF]: { status: 200, body: files } });
  const card = openTheCard();
  fireEvent.click(within(card).getByRole('button', { name: 'Show the diff' }));
  fireEvent.click(await within(card).findByRole('button', { name: /src\/Report\.cs/ }));

  expect(await within(card).findByText('No longer in the diff.')).toBeTruthy();
  expect(within(card).getByRole('button', { name: '‹ Files' })).toBeTruthy();
});
