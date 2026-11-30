import { useEffect, useState } from 'react';

/** What the Ops API sends back once a key unlocks it. */
interface OpsContent {
  title: string;
  message: string;
}

/** The Glance key from after the `#` (`#k=<key>`), which the browser never sends to the server by itself. */
function keyFromAddress(): string | null {
  return new URLSearchParams(window.location.hash.slice(1)).get('k') || null;
}

/**
 * The Ops page. It holds no data of its own: everything it shows comes from the Ops API, which
 * answers only a valid Glance key sent in a header. Without one it shows nothing at all.
 */
export function OpsPage() {
  const [key, setKey] = useState(keyFromAddress);
  const [content, setContent] = useState<OpsContent | null>(null);

  // Pasting a new link into the same page changes only the hash, so watch for it.
  useEffect(() => {
    const onHashChange = () => setKey(keyFromAddress());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    setContent(null);
    if (!key) return;

    let cancelled = false;
    fetch('/api/ops', { headers: { 'X-Glance-Key': key }, cache: 'no-store' })
      .then((response) => (response.ok ? (response.json() as Promise<OpsContent>) : null))
      .then((body) => !cancelled && setContent(body))
      .catch(() => !cancelled && setContent(null));
    return () => {
      cancelled = true;
    };
  }, [key]);

  if (!content) return null;
  return (
    <section aria-labelledby="ops-title">
      <h2 id="ops-title">{content.title}</h2>
      <p>{content.message}</p>
    </section>
  );
}
