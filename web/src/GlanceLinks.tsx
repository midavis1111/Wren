import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { glanceApi, type CreatedGlanceLink, type GlanceApi, type GlanceLink } from './glanceApi';
import { StaleIcon } from './icons';
import { useDialogFocus } from './dialogFocus';
import { TIME_ZONE } from './time';

// The day it was made in Central; a date needs no zone written after it.
const madeDate = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric', timeZone: TIME_ZONE });

/**
 * Settings → Glance links: the devices allowed to show Ops, from Design's chosen take (a table and pop-up
 * dialogs). A new link is shown in full once, in its own dialog; afterward only the device, when it was
 * made and whether it's on.
 */
export function GlanceLinks({ api = glanceApi }: { api?: GlanceApi }) {
  const [links, setLinks] = useState<GlanceLink[] | null>(null);
  const [making, setMaking] = useState(false);
  const [created, setCreated] = useState<CreatedGlanceLink | null>(null);
  const [confirming, setConfirming] = useState<GlanceLink | null>(null);
  const [error, setError] = useState<string | null>(null);
  const newLinkButton = useRef<HTMLButtonElement>(null);

  const refresh = () =>
    api
      .list()
      .then(setLinks)
      .catch((reason: Error) => setError(reason.message));

  useEffect(() => {
    void refresh();
  }, [api]);

  async function turnOff(link: GlanceLink) {
    setConfirming(null);
    setError(null);
    try {
      await api.turnOff(link.id);
      await refresh();
      // The row's Turn off button is gone now; without this, focus would fall to the top of the page.
      newLinkButton.current?.focus();
    } catch (reason) {
      setError((reason as Error).message);
    }
  }

  return (
    <section className="glance-links">
      <div className="glance-header">
        <div className="glance-heading">
          <span className="eyebrow">Settings</span>
          <h1>Glance links</h1>
          <span className="glance-intro">Devices allowed to show Ops. Each link is shown once, when it is made.</span>
        </div>
        <button ref={newLinkButton} type="button" className="button button-primary" onClick={() => setMaking(true)}>
          New Glance link
        </button>
      </div>

      {error && (
        <p role="alert" className="glance-error">
          {error}
        </p>
      )}

      {links === null ? (
        <p className="glance-empty">Loading…</p>
      ) : links.length === 0 ? (
        <p className="glance-empty">No Glance links yet.</p>
      ) : (
        <div className="glance-table-frame">
          <table className="glance-table">
            <thead>
              <tr>
                <th scope="col">Device</th>
                <th scope="col">Made</th>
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
                    <time dateTime={link.createdUtc}>{madeDate.format(new Date(link.createdUtc))}</time>
                  </td>
                  <td>
                    <span className="link-status" data-on={link.on}>
                      <span className="link-status-dot" aria-hidden="true" />
                      {link.on ? 'On' : 'Off'}
                    </span>
                  </td>
                  <td className="glance-action">
                    {link.on ? (
                      <button
                        type="button"
                        className="button button-quiet button-small"
                        aria-label={`Turn off ${link.deviceName}`}
                        onClick={() => setConfirming(link)}
                      >
                        Turn off
                      </button>
                    ) : (
                      <span className="glance-final">Can’t be undone</span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {making && (
        <MakeLinkDialog
          api={api}
          onCancel={() => setMaking(false)}
          onMade={(link) => {
            setMaking(false);
            setCreated(link);
            void refresh();
          }}
        />
      )}
      {created && <ShownOnce created={created} onDone={() => setCreated(null)} />}
      {confirming && <ConfirmTurnOff link={confirming} onKeep={() => setConfirming(null)} onTurnOff={() => void turnOff(confirming)} />}
    </section>
  );
}

/** A dialog over a dimmed page. Escape closes it when `onEscape` is given; Tab stays inside it. */
function Dialog({
  role = 'dialog',
  labelledBy,
  width,
  onEscape,
  children,
}: {
  role?: 'dialog' | 'alertdialog';
  labelledBy: string;
  width: number;
  onEscape?: () => void;
  children: ReactNode;
}) {
  const focus = useDialogFocus();
  return (
    <div className="overlay" onKeyDown={(event) => event.key === 'Escape' && onEscape?.()}>
      <div ref={focus.ref} role={role} aria-modal="true" aria-labelledby={labelledBy} className="dialog" style={{ width }} onKeyDown={focus.onKeyDown}>
        {children}
      </div>
    </div>
  );
}

function MakeLinkDialog({ api, onCancel, onMade }: { api: GlanceApi; onCancel: () => void; onMade: (link: CreatedGlanceLink) => void }) {
  const [deviceName, setDeviceName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function make(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setBusy(true);
    try {
      onMade(await api.create(deviceName));
    } catch (reason) {
      setError((reason as Error).message);
      setBusy(false);
    }
  }

  return (
    <Dialog labelledBy="glance-make-title" width={480} onEscape={onCancel}>
      <form className="dialog-form" onSubmit={make}>
        <h2 id="glance-make-title">New Glance link</h2>
        <div className="field">
          <label htmlFor="glance-device">Device name</label>
          <input id="glance-device" autoFocus value={deviceName} maxLength={100} onChange={(event) => setDeviceName(event.target.value)} />
        </div>
        <span className="dialog-text">The link is shown once, right after you make it.</span>
        {error && (
          <p role="alert" className="glance-error">
            {error}
          </p>
        )}
        <div className="dialog-actions">
          <button type="button" className="button button-quiet" onClick={onCancel}>
            Cancel
          </button>
          <button type="submit" className="button button-primary" disabled={busy}>
            Make link
          </button>
        </div>
      </form>
    </Dialog>
  );
}

/** The one time a link is shown: the full address, a copy action, and Done only once it's marked saved. */
function ShownOnce({ created, onDone }: { created: CreatedGlanceLink; onDone: () => void }) {
  const [copied, setCopied] = useState<'no' | 'yes' | 'failed'>('no');
  const [saved, setSaved] = useState(false);
  const linkBox = useRef<HTMLTextAreaElement>(null);

  async function copy() {
    try {
      await navigator.clipboard.writeText(created.link);
      setCopied('yes');
    } catch {
      setCopied('failed');
      linkBox.current?.select();
    }
  }

  // No Escape here: closing by accident would lose the only copy of the link.
  return (
    <Dialog labelledBy="glance-shown-title" width={560}>
      <h2 id="glance-shown-title">Copy this link now</h2>
      <div className="shown-once-warning">
        <StaleIcon size={20} />
        This is the only time the full link is shown.
      </div>
      <textarea
        ref={linkBox}
        className="shown-once-link"
        aria-label="Glance link"
        readOnly
        rows={2}
        value={created.link}
        onFocus={(event) => event.target.select()}
      />
      <div className="shown-once-actions">
        {/* The box and its words are one label, so the whole line is one target. */}
        <label className="check">
          <input type="checkbox" checked={saved} onChange={(event) => setSaved(event.target.checked)} />
          I’ve saved the link
        </label>
        <div className="dialog-actions">
          {copied === 'yes' && <span className="copy-note">Copied</span>}
          {copied === 'failed' && <span className="glance-error">Couldn’t copy; the link is selected, copy it by hand.</span>}
          <button type="button" className="button button-quiet" autoFocus onClick={() => void copy()}>
            Copy link
          </button>
          <button type="button" className="button button-primary" disabled={!saved} onClick={onDone}>
            Done
          </button>
        </div>
      </div>
    </Dialog>
  );
}

/** Turning a link off can't be undone, so it's asked first. */
function ConfirmTurnOff({ link, onKeep, onTurnOff }: { link: GlanceLink; onKeep: () => void; onTurnOff: () => void }) {
  return (
    <Dialog role="alertdialog" labelledBy="glance-confirm-title" width={520} onEscape={onKeep}>
      <h2 id="glance-confirm-title" className="dialog-title-small">
        Turn off “{link.deviceName}”?
      </h2>
      <span className="dialog-text">
        It stops showing Ops right away. This can’t be undone. To show Ops on that device again you would make a new link.
      </span>
      <div className="dialog-actions">
        <button type="button" className="button button-quiet" autoFocus onClick={onKeep}>
          Keep it on
        </button>
        <button type="button" className="button button-danger" onClick={onTurnOff}>
          Turn off
        </button>
      </div>
    </Dialog>
  );
}
