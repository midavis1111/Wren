import { useEffect, useState, type FormEvent } from 'react';
import { glanceApi, type CreatedGlanceLink, type GlanceApi, type GlanceLink } from './glanceApi';

/**
 * Settings → Glance links: the devices allowed to show Ops. A new link is shown in full once, with a
 * copy action; afterward only the device, when it was made and whether it's on.
 * Layout is provisional until Design's handoff (REQUIREMENTS.md §12-5).
 */
export function GlanceLinks({ api = glanceApi }: { api?: GlanceApi }) {
  const [links, setLinks] = useState<GlanceLink[] | null>(null);
  const [deviceName, setDeviceName] = useState('');
  const [created, setCreated] = useState<CreatedGlanceLink | null>(null);
  const [confirming, setConfirming] = useState<GlanceLink | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const refresh = () =>
    api
      .list()
      .then(setLinks)
      .catch((reason: Error) => setError(reason.message));

  useEffect(() => {
    void refresh();
  }, [api]);

  async function create(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setBusy(true);
    try {
      setCreated(await api.create(deviceName));
      setDeviceName('');
      await refresh();
    } catch (reason) {
      setError((reason as Error).message);
    } finally {
      setBusy(false);
    }
  }

  async function turnOff(link: GlanceLink) {
    setConfirming(null);
    setError(null);
    try {
      await api.turnOff(link.id);
      await refresh();
    } catch (reason) {
      setError((reason as Error).message);
    }
  }

  return (
    <section className="glance-links">
      <h2>Glance links</h2>
      <p className="muted">Devices allowed to show Ops. Each link works until you turn it off.</p>

      <form className="glance-create" onSubmit={create}>
        <label htmlFor="glance-device">Device name</label>
        <input
          id="glance-device"
          value={deviceName}
          maxLength={100}
          placeholder="Xeneon Edge"
          onChange={(event) => setDeviceName(event.target.value)}
        />
        <button type="submit" disabled={busy}>
          Create link
        </button>
      </form>

      {error && (
        <p role="alert" className="glance-error">
          {error}
        </p>
      )}

      {created && <ShownOnce created={created} onDone={() => setCreated(null)} />}

      {links === null ? (
        <p className="muted">Loading…</p>
      ) : links.length === 0 ? (
        <p className="muted">No Glance links yet.</p>
      ) : (
        <table className="glance-list">
          <thead>
            <tr>
              <th scope="col">Device</th>
              <th scope="col">Created</th>
              <th scope="col">Status</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {links.map((link) => (
              <tr key={link.id} data-on={link.on}>
                <th scope="row">{link.deviceName}</th>
                <td>
                  <time dateTime={link.createdUtc}>{new Date(link.createdUtc).toLocaleString()}</time>
                </td>
                <td>{link.on ? 'On' : 'Off'}</td>
                <td>
                  {link.on && (
                    <button type="button" aria-label={`Turn off ${link.deviceName}`} onClick={() => setConfirming(link)}>
                      Turn off
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {confirming && (
        <ConfirmTurnOff link={confirming} onCancel={() => setConfirming(null)} onConfirm={() => void turnOff(confirming)} />
      )}
    </section>
  );
}

/** The one time a link is shown: the full address, a copy action, and a plain warning. */
function ShownOnce({ created, onDone }: { created: CreatedGlanceLink; onDone: () => void }) {
  const [copied, setCopied] = useState<'no' | 'yes' | 'failed'>('no');
  const headingId = 'glance-shown-once';

  async function copy() {
    try {
      await navigator.clipboard.writeText(created.link);
      setCopied('yes');
    } catch {
      setCopied('failed');
    }
  }

  return (
    <div role="region" aria-labelledby={headingId} className="glance-shown-once">
      <h3 id={headingId}>New Glance link for {created.deviceName}</h3>
      <p>
        <strong>This link won't be shown again.</strong> Copy it now and open it on the device.
      </p>
      <input aria-label="Glance link" readOnly value={created.link} onFocus={(event) => event.target.select()} />
      <div className="glance-actions">
        <button type="button" onClick={() => void copy()}>
          Copy link
        </button>
        {copied === 'yes' && <span className="muted">Copied</span>}
        {copied === 'failed' && <span className="glance-error">Couldn't copy; select the link and copy it by hand.</span>}
        <button type="button" onClick={onDone}>
          Done
        </button>
      </div>
    </div>
  );
}

/** Turning a link off can't be undone, so it's asked first. */
function ConfirmTurnOff({ link, onCancel, onConfirm }: { link: GlanceLink; onCancel: () => void; onConfirm: () => void }) {
  const headingId = 'glance-confirm-heading';
  return (
    <div className="glance-overlay">
      <div role="alertdialog" aria-modal="true" aria-labelledby={headingId} className="glance-confirm">
        <h3 id={headingId}>Turn off {link.deviceName}?</h3>
        <p>It stops showing Ops at once. It can't be turned back on; you'd need a new link.</p>
        <div className="glance-actions">
          <button type="button" onClick={onConfirm}>
            Turn off
          </button>
          <button type="button" autoFocus onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  );
}
