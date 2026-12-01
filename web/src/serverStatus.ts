import { useCallback, useEffect, useRef, useState } from 'react';

/** How often Wren asks its server whether it is still there, and retries once it isn't. */
export const HEALTH_CHECK_MS = 10_000;

/** How long a check waits for an answer before counting the server as not answering. */
const HEALTH_TIMEOUT_MS = 5_000;

export interface ServerStatus {
  /** True once the server has stopped answering; what's on screen is from `lastAnswer`. */
  stale: boolean;
  /** When the server last answered (page load until the first answer). */
  lastAnswer: Date;
  /** When the server was last asked, so ages on screen move on while it's down. */
  checkedAt: Date;
  /** Ask again now instead of waiting for the next check. */
  retry: () => void;
}

export function useServerStatus(): ServerStatus {
  const [state, setState] = useState(() => {
    const now = new Date();
    return { stale: false, lastAnswer: now, checkedAt: now };
  });

  const latest = useRef(0);

  const check = useCallback(() => {
    // Only the newest check counts, so a slow old answer can't overwrite a newer one.
    const id = ++latest.current;
    // A server that takes the connection but never answers is as gone as one that refuses it.
    const abort = new AbortController();
    const timeout = window.setTimeout(() => abort.abort(), HEALTH_TIMEOUT_MS);
    fetch('/api/health', { cache: 'no-store', signal: abort.signal })
      .finally(() => window.clearTimeout(timeout))
      .then(async (response) => {
        await response.body?.cancel();
        if (!response.ok) throw new Error(String(response.status));
        const now = new Date();
        if (id === latest.current) setState({ stale: false, lastAnswer: now, checkedAt: now });
      })
      .catch(() => id === latest.current && setState((previous) => ({ ...previous, stale: true, checkedAt: new Date() })));
  }, []);

  useEffect(() => {
    check();
    const timer = window.setInterval(check, HEALTH_CHECK_MS);
    return () => window.clearInterval(timer);
  }, [check]);

  return { ...state, retry: check };
}
