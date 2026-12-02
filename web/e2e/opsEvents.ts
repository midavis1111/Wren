import { expect, type APIRequestContext } from '@playwright/test';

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

/** A repo name no other test uses, since the browser tests share one server and run in parallel. */
export const uniqueRepo = (label: string) => `e2e/${label}-${Math.random().toString(36).slice(2, 8)}`;

export const LAYOUTS = [
  ['normal', { width: 1600, height: 1000 }],
  ['strip', { width: 2560, height: 720 }],
] as const;
