import { useCallback, useEffect, useState } from 'react';

/**
 * The test API (#34): what the Test page reads and does. The server holds the catalog of what it can simulate, so a
 * new feature's simulations show on the page without the page changing.
 *
 *   GET  /api/test              → TestState
 *   PUT  /api/test/mode  {on}   → TestState (test mode on or off, for every window)
 *   POST /api/test/events {id}  → 204; 409 while test mode is off or the event can't apply; 404 for an unknown id
 *   POST /api/test/reset        → 204: the simulated board cleared to empty
 */

/** One thing the server can make happen on the simulated board. */
export interface Simulation {
  id: string;
  /** The words on its button. */
  label: string;
  /** False when it can't apply to the simulated board as it stands. */
  available: boolean;
  /** Why it can't apply; null when it can. */
  unavailable: string | null;
}

/** The simulations of one source. */
export interface SimulationGroup {
  name: string;
  events: Simulation[];
}

/** One area's simulations; an area with none yet has no groups. */
export interface SimulationArea {
  id: string;
  name: string;
  groups: SimulationGroup[];
}

export interface TestState {
  testMode: boolean;
  areas: SimulationArea[];
}

const BASE = '/api/test';

async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`${BASE}${path}`, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!response.ok) throw new Error(`The test API answered ${response.status}`);
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const testApi = {
  state: () => call<TestState>('GET', ''),
  setMode: (on: boolean) => call<TestState>('PUT', '/mode', { on }),
  fire: (id: string) => call<void>('POST', '/events', { id }),
  reset: () => call<void>('POST', '/reset'),
};

/**
 * The mode and the catalog, read on mount and again whenever `changed` does: the page passes what the board stream
 * last sent, so a switch or an event from any window brings the buttons up to date.
 */
export function useTestState(changed: unknown[]): { state: TestState | null; failed: boolean; reload: () => void } {
  const [state, setState] = useState<TestState | null>(null);
  const [failed, setFailed] = useState(false);
  const [version, setVersion] = useState(0);
  const reload = useCallback(() => setVersion((value) => value + 1), []);

  useEffect(() => {
    let current = true;
    testApi.state().then(
      (answer) => {
        if (!current) return;
        setState(answer);
        setFailed(false);
      },
      () => current && setFailed(true),
    );
    return () => {
      current = false;
    };
    // `changed` always has the same length: what the board stream last sent.
  }, [version, ...changed]);

  return { state, failed, reload };
}
