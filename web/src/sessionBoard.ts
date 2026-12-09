import { useEffect, useState } from 'react';
import type { AskView, WalkView } from './opsApi';
import type { Sources } from './opsModel';

/**
 * Where the server streams the session board (Server-Sent Events): a `mode` event saying whether test mode is on,
 * then one `board` event per change and one `sources` event per read, from the real set or test mode's simulated one.
 */
export const BOARD_STREAM = '/api/ops/board';

/** Where a page dismisses a failure pop-up, for every open window. */
export const DISMISS_FAILURE = '/api/ops/failures/dismiss';

export type SessionState = 'working' | 'yourTurn' | 'needsYou' | 'ended';

export type StepStatus = 'pending' | 'in_progress' | 'completed';

export interface TaskStep {
  content: string;
  status: StepStatus;
}

export interface PermissionAsk {
  /** Null when only the permission-prompt notification said so. */
  tool: string | null;
  /** The command, file or other input, or the notification's text. */
  detail: string | null;
}

export interface SessionView {
  /** The hook payload's session id. */
  id: string;
  /** Empty on a detached HEAD. */
  branch: string;
  /** The issue number the branch name carries: a best guess. */
  issue: number | null;
  state: SessionState;
  /** When the session entered its state, ISO 8601. */
  stateSince: string;
  /** When it last reported anything, ISO 8601. */
  lastEventAt: string;
  /** Restored after a Wren restart and not heard from since. */
  lastKnown: boolean;
  lastPrompt: string | null;
  lastMessage: string | null;
  /** What it's asking permission for, while it Needs you. */
  request: PermissionAsk | null;
  /** Null when it keeps no task list. */
  tasks: TaskStep[] | null;
  subagents: number;
  /** The tool it is running now, from the hook's PreToolUse; null between tools. */
  doing?: SessionDoing | null;
  /** The hook has sent a PreToolUse for it, so a null `doing` means it is between tools. */
  doingKnown?: boolean;
  /** The session that started it (a coordinator, a review or side session); null when none did. The server always sends it. */
  parent?: SessionParent | null;
  /**
   * What its card is headed by (#53): its title in the desktop app without the stage, else the first sentence of Mike's
   * first prompt; null when it has neither. The server always sends it.
   */
  title?: string | null;
  /** Its newest turn was another session's message, not Mike's prompt (walk item 7); his next prompt clears it. */
  lastTurnPeer?: boolean;
}

/** A nested session's parent, from the desktop app's records. */
export interface SessionParent {
  /** The parent's session id, to find its card; null when it can't be worked out. */
  id: string | null;
  /** The parent's title in the desktop app; null when its record has none. */
  title: string | null;
}

export interface SessionDoing {
  /** The tool's name: Bash, Edit, Read. */
  tool: string;
  /** Bash: the command's first line; Edit, Write, Read: the file, relative to the repo; null otherwise. */
  target: string | null;
  /** ISO 8601. */
  since: string;
}

export interface RepoRow {
  /** owner/name. */
  repo: string;
  sessions: SessionView[];
  /** Its open Asks, oldest first (opsApi.ts). The server always sends it; a page's own fixtures may leave it out. */
  asks?: AskView[];
  /** Its walks from Workbench (#49), by issue then phase. The server always sends it; a page's own fixtures may leave it out. */
  walks?: WalkView[];
}

export interface FailureView {
  sessionId: string;
  repo: string;
  branch: string;
  error: string;
  message: string | null;
  /** ISO 8601. */
  at: string;
}

export interface SourceView {
  status: 'ok' | 'degraded' | 'broken';
  /** When it stopped being ok, ISO 8601; null while ok. */
  since: string | null;
}

/** The whole board, as the server sends it on connect and after every change. */
export interface Board {
  repos: RepoRow[];
  failures: FailureView[];
  source: SourceView;
}

/** What each state reads as on screen, in the glossary's words. */
export const STATE_LABELS: Record<SessionState, string> = {
  working: 'Working',
  yourTurn: 'Your turn',
  needsYou: 'Needs you',
  ended: 'Ended',
};

/** Waiting means the session wants Mike: Your turn or Needs you. */
export function isWaiting(state: SessionState): boolean {
  return state === 'needsYou' || state === 'yourTurn';
}

/**
 * How many sessions are waiting on Mike, for the count on the Ops tab: every Waiting session, and every session with
 * an open Ask, each counted once.
 */
export function waitingCount(board: Board | null): number {
  return (
    board?.repos.reduce((sum, row) => {
      const asking = new Set((row.asks ?? []).map((ask) => ask.sessionId));
      return sum + row.sessions.filter((session) => isWaiting(session.state) || asking.has(session.id)).length;
    }, 0) ?? 0
  );
}

// Needs you first, then Your turn, then Working, then Ended.
const STATE_ORDER: Record<SessionState, number> = { needsYou: 0, yourTurn: 1, working: 2, ended: 3 };

/**
 * Waiting first: within each repo, Needs you then Your turn ahead of the rest; repos with a Waiting session
 * ahead of those without. Otherwise the server's order (by name and id) holds, so rows don't jump around.
 */
export function sortWaitingFirst(repos: RepoRow[]): RepoRow[] {
  const sorted = repos.map((row) => ({
    ...row,
    sessions: [...row.sessions].sort((a, b) => STATE_ORDER[a.state] - STATE_ORDER[b.state]),
  }));
  const firstState = (row: RepoRow) => Math.min(...row.sessions.map((session) => (isWaiting(session.state) ? STATE_ORDER[session.state] : 9)));
  return sorted.sort((a, b) => firstState(a) - firstState(b));
}

export interface TaskProgress {
  done: number;
  total: number;
  /** The step in progress, if one is. */
  current: string | null;
}

/** "3 of 7" and the current step; null for a session with no task list. */
export function taskProgress(tasks: TaskStep[] | null): TaskProgress | null {
  if (!tasks || tasks.length === 0) return null;
  return {
    done: tasks.filter((task) => task.status === 'completed').length,
    total: tasks.length,
    current: tasks.find((task) => task.status === 'in_progress')?.content ?? null,
  };
}

/**
 * The live board: null until the server sends the first one, then the latest. `streamDown` is true while the
 * stream is broken, a second sign (beside the health check) that what's on screen is stale. EventSource
 * reconnects on its own, and the server sends the whole board again when it does. `testMode` is true while the
 * server is sending simulated data only (test mode); a switch re-sends the whole board and every source.
 */
export function useBoard(): { board: Board | null; sources: Sources | null; streamDown: boolean; testMode: boolean } {
  const [board, setBoard] = useState<Board | null>(null);
  const [sources, setSources] = useState<Sources | null>(null);
  const [streamDown, setStreamDown] = useState(false);
  const [testMode, setTestMode] = useState(false);

  useEffect(() => {
    if (typeof EventSource === 'undefined') return;
    const source = new EventSource(BOARD_STREAM);
    source.addEventListener('board', (event) => {
      setBoard(JSON.parse((event as MessageEvent<string>).data) as Board);
      setStreamDown(false);
    });
    // The polled sources (Local git, GitHub, AWS) come on the same stream, whole, after each read.
    source.addEventListener('sources', (event) => setSources(JSON.parse((event as MessageEvent<string>).data) as Sources));
    source.addEventListener('mode', (event) => setTestMode((JSON.parse((event as MessageEvent<string>).data) as { testMode: boolean }).testMode));
    source.addEventListener('error', () => setStreamDown(true));
    return () => source.close();
  }, []);

  return { board, sources, streamDown, testMode };
}

/** Dismisses a failure pop-up in every window; keepalive so it lands even as the page navigates away. */
export function dismissFailure(sessionId: string): void {
  void fetch(DISMISS_FAILURE, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ sessionId }),
    keepalive: true,
  }).catch(() => undefined);
}

/** The current time, moved on every `intervalMs`, so ages on screen keep counting. */
export function useNow(intervalMs = 1_000): Date {
  const [now, setNow] = useState(() => new Date());

  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), intervalMs);
    return () => window.clearInterval(timer);
  }, [intervalMs]);

  return now;
}
