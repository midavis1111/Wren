import { useEffect, useState } from 'react';

/** Where the server streams the session board (Server-Sent Events, one `board` event per change). */
export const BOARD_STREAM = '/api/ops/board';

export type SessionState = 'working' | 'yourTurn';

export interface SessionView {
  /** The hook payload's session id. */
  id: string;
  /** Empty on a detached HEAD. */
  branch: string;
  state: SessionState;
  /** When the session entered its state, ISO 8601. */
  stateSince: string;
}

export interface RepoRow {
  /** owner/name. */
  repo: string;
  sessions: SessionView[];
}

/** The whole board, as the server sends it on connect and after every change. */
export interface Board {
  repos: RepoRow[];
}

/** What each state reads as on screen, in the glossary's words. */
export const STATE_LABELS: Record<SessionState, string> = {
  working: 'Working',
  yourTurn: 'Your turn',
};

/**
 * The live board: null until the server sends the first one, then the latest. EventSource reconnects on its own
 * if the stream drops, and the server sends the whole board again when it does.
 */
export function useBoard(): Board | null {
  const [board, setBoard] = useState<Board | null>(null);

  useEffect(() => {
    if (typeof EventSource === 'undefined') return;
    const source = new EventSource(BOARD_STREAM);
    source.addEventListener('board', (event) => setBoard(JSON.parse((event as MessageEvent<string>).data) as Board));
    return () => source.close();
  }, []);

  return board;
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
