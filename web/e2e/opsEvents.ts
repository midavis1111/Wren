import { expect, type APIRequestContext, type Page } from '@playwright/test';

/**
 * Posts a session event the way the hook does: the hook payload plus repo and branch, from a program, so with
 * no Origin or Sec-Fetch-Site. `fields` adds the event's own fields (prompt, tool_name, ...).
 */
export async function postEvent(
  request: APIRequestContext,
  hookEventName: string,
  sessionId: string,
  repo: string,
  branch: string,
  fields: Record<string, unknown> = {},
) {
  const response = await request.post('/api/ops/events', {
    data: { session_id: sessionId, hook_event_name: hookEventName, cwd: 'D:\\x', permission_mode: 'default', repo, branch, ...fields },
  });
  expect(response.status()).toBe(204);
}

/**
 * Ends every session still live on the board, so each repo goes Quiet and a test sees only its own columns. Only for
 * tests in the "shared board" project, which run one at a time: it would pull the board out from under any other.
 * The board is read as a page reads it, from the open page.
 */
export async function quietTheBoard(page: Page, request: APIRequestContext) {
  const board = await page.evaluate(
    () =>
      new Promise<{ repos: { repo: string; sessions: { id: string; branch: string; state: string }[] }[] }>((resolve) => {
        const stream = new EventSource('/api/ops/board');
        stream.addEventListener('board', (event) => {
          stream.close();
          resolve(JSON.parse((event as MessageEvent<string>).data));
        });
      }),
  );
  for (const row of board.repos)
    for (const session of row.sessions)
      if (session.state !== 'ended') await postEvent(request, 'SessionEnd', session.id, row.repo, session.branch);
}

/**
 * Holds a PermissionRequest the way the hook does: posted to the asks endpoint from a program (no Origin, no
 * Sec-Fetch-Site), waiting for the answer. Resolves with what Wren answers the hook. Only held while a page is open.
 */
export async function holdAsk(request: APIRequestContext, sessionId: string, repo: string, command: string, branch = 'issue-44') {
  const response = await request.post('/api/ops/asks', {
    data: {
      session_id: sessionId,
      hook_event_name: 'PermissionRequest',
      cwd: 'D:\\x',
      permission_mode: 'default',
      repo,
      branch,
      tool_name: 'Bash',
      tool_input: { command, description: 'Run it' },
    },
    timeout: 60_000,
  });
  expect(response.status()).toBe(200);
  return (await response.json()) as { decision: string | null };
}

/** Holds a Stop the way the hook does, from `cwd`. Resolves with what Wren answers the hook. */
export async function holdQuestion(request: APIRequestContext, sessionId: string, repo: string, message: string, branch = 'issue-45', cwd = 'D:\\x') {
  const response = await request.post('/api/ops/asks', {
    data: {
      session_id: sessionId,
      hook_event_name: 'Stop',
      stop_hook_active: false,
      cwd,
      permission_mode: 'default',
      repo,
      branch,
      last_assistant_message: message,
    },
    timeout: 60_000,
  });
  expect(response.status()).toBe(200);
  return (await response.json()) as { reply: string | null };
}

/** A repo name no other test uses, since the browser tests share one server and run in parallel. */
export const uniqueRepo = (label: string) => `e2e/${label}-${Math.random().toString(36).slice(2, 8)}`;

export const LAYOUTS = [
  ['normal', { width: 1600, height: 1000 }],
  ['strip', { width: 2560, height: 720 }],
] as const;
