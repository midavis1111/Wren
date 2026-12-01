import { useEffect, useState, type ReactNode } from 'react';
import { HEALTH_CHECK_MS } from './serverStatus';

/** The Glance key from after the `#` (`#k=<key>`), which the browser never sends to the server by itself. */
function keyFromAddress(): string | null {
  return new URLSearchParams(window.location.hash.slice(1)).get('k') || null;
}

/** Asks the Ops API whether the key works. Reads the answer through so the request completes. */
async function keyWorks(key: string): Promise<boolean> {
  const response = await fetch('/api/ops', { headers: { 'X-Glance-Key': key }, cache: 'no-store' });
  if (response.ok) {
    await response.json();
    return true;
  }
  await response.body?.cancel();
  return false;
}

/**
 * The Ops lock. Ops opens only once the Ops API accepts the Glance key from the address, sent in a header.
 * Until then, and for a missing, wrong or turned-off key, the page is the same blank dark page: no name,
 * text or icon, in the tab either, so a locked page gives nothing away. An open page asks again on every
 * health check, so turning its link off locks it within one check.
 */
export function OpsGate({ children }: { children: ReactNode }) {
  const [key, setKey] = useState(keyFromAddress);
  const [unlocked, setUnlocked] = useState(false);

  // Pasting a new link into the same page changes only the hash, so watch for it.
  useEffect(() => {
    const onHashChange = () => setKey(keyFromAddress());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    setUnlocked(false);
    if (!key) return;

    let cancelled = false;
    const check = () =>
      keyWorks(key).then(
        (works) => !cancelled && setUnlocked(works),
        // No answer at all is the server being down, which the stale state shows; only a refusal locks.
        () => {},
      );
    void check();
    const timer = window.setInterval(check, HEALTH_CHECK_MS);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [key]);

  useEffect(() => {
    if (unlocked) return;
    const title = document.title;
    const icons = [...document.querySelectorAll<HTMLLinkElement>('link[rel~="icon"]')];
    document.title = '';
    icons.forEach((icon) => icon.remove());
    return () => {
      document.title = title;
      document.head.append(...icons);
    };
  }, [unlocked]);

  return unlocked ? <>{children}</> : <div className="locked" />;
}
