import { useCallback, useEffect, useState } from 'react';
import { EMPTY_SETTINGS, markExpired, type AwsProfile, type CandidateGroup, type CheckResult, type Settings } from './settingsModel';

/**
 * The Settings API. The server has GET /api/settings, the GitHub account calls (#22), the AWS account calls
 * (#23), the watched-repo calls (#24: candidates, watched list, watched/{repo}, its aws and its check) and its
 * deploy branches and left-out pipelines (#26); look-again is ticket #25 and answers 404 until then. A 404 from GET /api/settings still means nothing is connected (day one). Tests
 * and the walk fake every call with Playwright's page.route (web/e2e/settingsFake.ts).
 *
 * The contract (shapes in settingsModel.ts; no answer ever carries a token):
 *
 *   GET    /api/settings                                  → Settings
 *   GET    /api/settings/aws/profiles                     → AwsProfile[]
 *   GET    /api/settings/repos/candidates                 → { groups: CandidateGroup[] }
 *   POST   /api/settings/accounts/github   {name, token}           → 202 { checkId }
 *   POST   /api/settings/accounts/aws      {name, profile, region} → 202 { checkId }
 *   PUT    /api/settings/accounts/{id}/token {token}               → 202 { checkId }
 *   PUT    /api/settings/accounts/{id}/aws   {profile, region}     → 202 { checkId }
 *   GET    /api/settings/checks/{checkId}                 → CheckResult (poll about every 500 ms)
 *   PUT    /api/settings/accounts/{id}     {name}         → rename
 *   POST   /api/settings/accounts/{id}/check              → check it now
 *   DELETE /api/settings/accounts/{id}?unwatch=true|false → { broken: fullName[] }: remove, naming the watched repos that used it (and stop watching them if unwatch)
 *   POST   /api/settings/check                            → Check everything
 *   PUT    /api/settings/watched           {repos: fullName[]}     → the watched list
 *   PUT    /api/settings/watched/{fullName}/branches {branches: string[]} → deploy branches, in order (400 for a blank, repeated or unsafe name)
 *   PUT    /api/settings/watched/{fullName}/left-out {pipelines: string[]} → every pipeline left out of the repo, by name; kept across checks
 *   PUT    /api/settings/watched/{fullName}/aws    {awsAccountId: string | null} → the repo's AWS account, or none
 *   DELETE /api/settings/watched/{fullName}               → stop watching
 *   POST   /api/settings/watched/{fullName}/check         → check it now
 *   POST   /api/settings/folders/look-again               → look for repos on this PC again
 *   POST   /api/settings/watched/{fullName}/folders/clear {path}  → stop matching a folder to the repo (it stays cleared)
 *
 * Checks run on the server, so closing the dialog doesn't stop one: Settings shows the result when it lands.
 * A new account's name may be empty: the server then names it from what the check found (nameFromCheck).
 */

const BASE = '/api/settings';

/** Every change tells every useSettings in the window to read again. */
const CHANGED = 'wren:settings-changed';

export class SettingsError extends Error {
  constructor(readonly status: number) {
    super(`Settings answered ${status}`);
  }
}

async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`${BASE}${path}`, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!response.ok) throw new SettingsError(response.status);
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

/** A change, then every open view reads Settings again. */
async function change<T>(method: string, path: string, body?: unknown): Promise<T> {
  const result = await call<T>(method, path, body);
  window.dispatchEvent(new Event(CHANGED));
  return result;
}

/** Settings; a 404 (no server side yet) is nothing connected. A token that ended since its last check reads expired. */
export async function getSettings(): Promise<Settings> {
  try {
    return markExpired(await call<Settings>('GET', ''), new Date());
  } catch (error) {
    if (error instanceof SettingsError && error.status === 404) return EMPTY_SETTINGS;
    throw error;
  }
}

const repoPath = (fullName: string) => `/watched/${encodeURIComponent(fullName)}`;
const accountPath = (id: string) => `/accounts/${encodeURIComponent(id)}`;

export const settingsApi = {
  awsProfiles: () => call<AwsProfile[]>('GET', '/aws/profiles'),
  candidates: () => call<{ groups: CandidateGroup[] }>('GET', '/repos/candidates'),
  addGitHub: (name: string, token: string) => change<{ checkId: string }>('POST', '/accounts/github', { name, token }),
  addAws: (name: string, profile: string, region: string) => change<{ checkId: string }>('POST', '/accounts/aws', { name, profile, region }),
  replaceToken: (id: string, token: string) => change<{ checkId: string }>('PUT', `${accountPath(id)}/token`, { token }),
  changeAws: (id: string, profile: string, region: string) => change<{ checkId: string }>('PUT', `${accountPath(id)}/aws`, { profile, region }),
  check: (checkId: string) => call<CheckResult>('GET', `/checks/${encodeURIComponent(checkId)}`),
  rename: (id: string, name: string) => change<void>('PUT', accountPath(id), { name }),
  checkAccount: (id: string) => change<void>('POST', `${accountPath(id)}/check`),
  removeAccount: (id: string, unwatch: boolean) => change<{ broken: string[] } | void>('DELETE', `${accountPath(id)}?unwatch=${unwatch}`),
  checkEverything: () => change<void>('POST', '/check'),
  setWatched: (repos: string[]) => change<void>('PUT', '/watched', { repos }),
  setBranches: (fullName: string, branches: string[]) => change<void>('PUT', `${repoPath(fullName)}/branches`, { branches }),
  setLeftOut: (fullName: string, pipelines: string[]) => change<void>('PUT', `${repoPath(fullName)}/left-out`, { pipelines }),
  setRepoAws: (fullName: string, awsAccountId: string | null) => change<void>('PUT', `${repoPath(fullName)}/aws`, { awsAccountId }),
  stopWatching: (fullName: string) => change<void>('DELETE', repoPath(fullName)),
  checkRepo: (fullName: string) => change<void>('POST', `${repoPath(fullName)}/check`),
  lookAgain: () => change<void>('POST', '/folders/look-again'),
  clearFolder: (fullName: string, path: string) => change<void>('POST', `${repoPath(fullName)}/folders/clear`, { path }),
};

/** How often a running check is asked again. */
export const CHECK_POLL_MS = 500;

/**
 * Follows a check until it passes or fails, calling `onUpdate` with each answer. Returns a function that stops
 * following (the check itself goes on, on the server). A finished check tells every view to read again.
 */
export function followCheck(checkId: string, onUpdate: (result: CheckResult) => void, onError: () => void = () => {}): () => void {
  let stopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const ask = async () => {
    try {
      const result = await settingsApi.check(checkId);
      if (stopped) return;
      onUpdate(result);
      if (result.state === 'running') timer = setTimeout(ask, CHECK_POLL_MS);
      else window.dispatchEvent(new Event(CHANGED));
    } catch {
      if (!stopped) onError();
    }
  };
  void ask();
  return () => {
    stopped = true;
    clearTimeout(timer);
  };
}

export interface SettingsState {
  /** Null until the first answer. */
  settings: Settings | null;
  /** The last read failed (not a 404, which is day one). */
  failed: boolean;
  reload: () => void;
}

/** Settings, read on mount and again after every change made in this window. */
export function useSettings(): SettingsState {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [failed, setFailed] = useState(false);
  const [version, setVersion] = useState(0);
  const reload = useCallback(() => setVersion((value) => value + 1), []);

  useEffect(() => {
    let current = true;
    getSettings().then(
      (answer) => {
        if (!current) return;
        setSettings(answer);
        setFailed(false);
      },
      () => current && setFailed(true),
    );
    return () => {
      current = false;
    };
  }, [version]);

  useEffect(() => {
    window.addEventListener(CHANGED, reload);
    return () => window.removeEventListener(CHANGED, reload);
  }, [reload]);

  return { settings, failed, reload };
}
