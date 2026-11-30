import { useEffect, useState } from 'react';

/** The Wren shell. For now it only proves the front end reaches the backend. */
export function App() {
  const [status, setStatus] = useState('checking…');

  useEffect(() => {
    let cancelled = false;
    fetch('/api/health')
      .then((response) => (response.ok ? response.json() : Promise.reject(new Error(String(response.status)))))
      .then((body: { status: string }) => !cancelled && setStatus(body.status))
      .catch(() => !cancelled && setStatus('unreachable'));
    return () => {
      cancelled = true;
    };
  }, []);

  return (
    <main className="shell">
      <h1>Wren</h1>
      <p className="status">Server: {status}</p>
    </main>
  );
}
