import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import type { Area, AreaId } from './registry';
import { buildNavigation, type NavArea, type NavTool, type Page } from './navigation';
import { useLayout } from './layout';
import { useServerStatus, type ServerStatus } from './serverStatus';
import { formatAge, formatClock } from './time';
import { AreaIcon, SearchIcon, StaleIcon } from './icons';
import { useDialogFocus } from './dialogFocus';
import { OpsBoard, sessionAnchor } from './OpsBoard';
import { SettingsPage } from './Settings';
import { TestPage } from './TestPage';
import { dismissFailure, useBoard, type FailureView } from './sessionBoard';
import { openAskCount } from './asksModel';

/** The page for each built tool, keyed `<area id>/<tool id>`. A built tool without one has an empty content area. */
const toolPages: Record<string, () => ReactNode> = {};

interface ShellProps {
  registry: Area[];
  page: Page;
}

/**
 * The frame every tool sits in, from Design's chosen shell. Two layouts by window height: the strip (a rail
 * of areas on the left, no top bar) and the normal layout (areas on a top bar, then a tool list on the side
 * or a row of section pills). Areas with nothing built show dimmed and can't be clicked.
 */
export function Shell({ registry, page }: ShellProps) {
  const layout = useLayout();
  const status = useServerStatus();
  // One board stream per window, in every area: the Ops badge and failure pop-ups show everywhere.
  const { board, sources, streamDown, testMode } = useBoard();
  const nav = useMemo(() => buildNavigation(registry), [registry]);
  const area = nav.find((candidate) => candidate.id === page.areaId);
  const tool = area?.tools.find((candidate) => candidate.id === page.toolId);
  const toolEntry = registry.find((candidate) => candidate.id === area?.id)?.tools.find((candidate) => candidate.id === tool?.id);

  // App sends every address without a page to one that has one, so there is no "Not found" here.
  // Ops's own address, with no section open, is the session board. Settings draws its own page, a tool's
  // address opening it at that section; its Test tool is a page of its own.
  const content =
    area?.id === 'settings' && tool?.id === 'test' ? (
      <TestPage testMode={testMode} board={board} sources={sources} />
    ) : area?.id === 'settings' ? (
      <SettingsPage section={tool?.id} />
    ) : area && tool ? (
      toolPages[`${area.id}/${tool.id}`]?.()
    ) : area?.id === 'ops' ? (
      <OpsBoard board={board} sources={sources} streamDown={streamDown} testMode={testMode} />
    ) : null;

  // The Settings button goes to Settings' page, and isn't shown while it has no built tool.
  const settingsHref = nav.find((candidate) => candidate.id === 'settings')?.href;
  const shared = { nav, activeAreaId: area?.id, status, settingsHref, waiting: openAskCount(board) };

  return (
    <>
      {layout === 'strip' ? (
        <StripLayout {...shared} area={area} tool={tool} content={content} />
      ) : (
        <NormalLayout {...shared} area={area} tool={tool} description={toolEntry?.description} content={content} />
      )}
      <FailureToasts failures={board?.failures ?? []} />
    </>
  );
}

interface LayoutProps {
  nav: NavArea[];
  activeAreaId?: AreaId;
  status: ServerStatus;
  /** Where the Settings button goes; no button while Settings has no built tool. */
  settingsHref?: string;
  /** How many Asks are open across every repo, shown on the Ops tab (#46). */
  waiting: number;
  area?: NavArea;
  tool?: NavTool;
  content: ReactNode;
}

function NormalLayout({ nav, activeAreaId, status, settingsHref, waiting, area, tool, description, content }: LayoutProps & { description?: string }) {
  const [jumping, setJumping] = useState(false);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      // Not over another dialog: Jump navigates away, which would lose whatever that dialog holds.
      if (document.querySelector('[aria-modal="true"]')) return;
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        setJumping(true);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const inSettings = area?.id === 'settings';

  return (
    <div className="shell" data-layout="normal" data-area={area?.id}>
      <header className="topbar">
        <span className="wordmark">Wren</span>
        <nav aria-label="Areas" className="area-tabs">
          {mainAreas(nav).map((navArea) => (
            <AreaItem key={navArea.id} area={navArea} active={navArea.id === activeAreaId} iconSize={18} waiting={waiting} />
          ))}
        </nav>
        <div className="spacer" />
        <button type="button" className="jump-button" onClick={() => setJumping(true)}>
          <SearchIcon size={15} />
          <span className="jump-label">Jump to a tool</span>
          <kbd>Ctrl K</kbd>
        </button>
        {settingsHref && (
          // Icon only elsewhere; icon and name, as a current tab, while in Settings.
          <a href={settingsHref} className="settings-button" data-area="settings" aria-label="Settings" aria-current={inSettings ? 'page' : undefined}>
            <AreaIcon area="settings" size={20} />
            {inSettings && <span className="settings-button-label">Settings</span>}
          </a>
        )}
      </header>

      {status.stale && <StaleBanner status={status} />}

      <div className="body">
        {area && area.sections === 'list' && <ToolList area={area} activeToolId={tool?.id} />}
        <div className="content">
          {/* No sections built, no pill row: the content starts right under the top bar. */}
          {area && area.sections === 'pills' && area.tools.length > 0 && <SectionPills area={area} activeToolId={tool?.id} />}
          {area && area.sections === 'list' && tool && (
            <div className="page-header">
              <h1>{tool.name}</h1>
              {description && <span className="page-description">{description}</span>}
            </div>
          )}
          <main className="main">{content}</main>
        </div>
      </div>

      {jumping && <JumpDialog nav={nav} onClose={() => setJumping(false)} />}
    </div>
  );
}

function StripLayout({ nav, activeAreaId, status, settingsHref, waiting, area, tool, content }: LayoutProps) {
  // Ops draws its own title in its summary panel, and Settings its own header.
  const showHeader = area && area.id !== 'ops' && area.sections !== 'page';
  // Utilities works without the server, so it is never dimmed: a stopped server shows only the banner there.
  const bannerOnly = area?.id === 'utilities';
  const dimmed = status.stale && !bannerOnly;

  return (
    <div className="shell" data-layout="strip" data-area={area?.id}>
      <nav aria-label="Areas" className="rail">
        {mainAreas(nav).map((navArea) => (
          <AreaItem key={navArea.id} area={navArea} active={navArea.id === activeAreaId} iconSize={28} waiting={waiting} />
        ))}
        {settingsHref && (
          <a href={settingsHref} className="area-item" data-area="settings" aria-current={activeAreaId === 'settings' ? 'page' : undefined}>
            <AreaIcon area="settings" size={28} />
            Settings
          </a>
        )}
      </nav>

      <div className="strip-body" data-stale={dimmed}>
        {status.stale && bannerOnly && <StaleBanner status={status} iconSize={28} />}
        <div className="strip-board">
          {showHeader && (
            <div className="strip-header">
              <h1>
                <span className="strip-area-name">
                  <AreaIcon area={area.id} size={32} />
                  {area.name}
                </span>
                {tool && <span className="strip-tool-name">{tool.name}</span>}
              </h1>
            </div>
          )}
          <main className="main">{content}</main>
        </div>
        {dimmed && <StalePanel status={status} />}
      </div>
    </div>
  );
}

/** The four areas; Settings sits apart, at the end of the top bar or the rail. */
function mainAreas(nav: NavArea[]) {
  return nav.filter((navArea) => navArea.id !== 'settings');
}

/**
 * One area in the top bar or rail: a link once it is built (a built tool, or Ops' session board), in its color;
 * dimmed and not clickable until then. Ops carries the badge: the open Asks, a bare number.
 */
function AreaItem({ area, active, iconSize, waiting }: { area: NavArea; active: boolean; iconSize: number; waiting: number }) {
  const count = area.id === 'ops' && waiting > 0 ? waiting : 0;
  const inner = (
    <>
      <AreaIcon area={area.id} size={iconSize} />
      {area.name}
      {count > 0 && (
        <span className="waiting-count" title={`${count} ${count === 1 ? 'ask' : 'asks'} waiting on you`}>
          {count}
        </span>
      )}
    </>
  );

  const href = area.built && area.href ? area.href : count > 0 && !active ? '/ops' : undefined;
  if (href) {
    return (
      <a href={href} className="area-item" data-area={area.id} aria-current={active ? 'page' : undefined}>
        {inner}
      </a>
    );
  }
  if (active) {
    // Showing an area that isn't built yet, opened by its address: marked current, nowhere to go.
    return (
      <button type="button" className="area-item" data-area={area.id} aria-current="page">
        {inner}
      </button>
    );
  }
  return (
    <button type="button" className="area-item" data-area={area.id} disabled title="Nothing built yet">
      {inner}
    </button>
  );
}

function ToolList({ area, activeToolId }: { area: NavArea; activeToolId?: string }) {
  const count = area.tools.length;
  return (
    <nav aria-label={`${area.name} tools`} className="tool-list" data-area={area.id}>
      <div className="tool-list-title">
        {area.name} · {count} {count === 1 ? 'tool' : 'tools'}
      </div>
      {area.tools.map((navTool) => (
        <a key={navTool.id} href={navTool.href} aria-current={navTool.id === activeToolId ? 'page' : undefined}>
          <span className="tool-dot" aria-hidden="true" />
          {navTool.name}
        </a>
      ))}
    </nav>
  );
}

/** Ops and Work: their built sections as pills above the content, in place of a side list. */
function SectionPills({ area, activeToolId }: { area: NavArea; activeToolId?: string }) {
  return (
    <div className="section-bar">
      <nav aria-label="Sections" className="section-pills">
        {area.tools.map((navTool) => (
          <a key={navTool.id} href={navTool.href} className="pill" aria-current={navTool.id === activeToolId ? 'page' : undefined}>
            {navTool.name}
          </a>
        ))}
      </nav>
    </div>
  );
}

/**
 * A banner while the server isn't answering: under the top bar on the normal layout, and across the top of the
 * content in Utilities on the strip.
 */
function StaleBanner({ status, iconSize = 22 }: { status: ServerStatus; iconSize?: number }) {
  return (
    <div role="alert" className="stale-banner">
      <StaleIcon size={iconSize} />
      <strong>Not connected to Wren</strong>
      <span>
        Showing status from {formatClock(status.lastAnswer)}
        {/* The age changes every check; hidden from the alert so it's announced once, not every 10 sec. */}
        <span aria-hidden="true">, {formatAge(status.checkedAt.getTime() - status.lastAnswer.getTime())} old</span>
      </span>
      <div className="spacer" />
      <span className="stale-retrying">Retrying every 10 sec</span>
      <button type="button" onClick={status.retry}>
        Retry now
      </button>
    </div>
  );
}

/** Strip layout: the board dims and the time it went stale shows large, readable from arm's length. */
function StalePanel({ status }: { status: ServerStatus }) {
  return (
    <div className="stale-overlay">
      <div role="alert" className="stale-panel">
        <div className="stale-since">
          <span className="stale-since-label">Stale since</span>
          <span className="stale-since-time">{formatClock(status.lastAnswer)}</span>
        </div>
        <div className="stale-detail">
          <span className="stale-detail-text">
            {/* Hidden from the alert, as in the banner: it changes every check. */}
            <span aria-hidden="true">{formatAge(status.checkedAt.getTime() - status.lastAnswer.getTime())} ago</span>
            <br />
            Wren’s server isn’t answering
          </span>
          <span className="stale-retrying">Retrying every 10 sec</span>
          <button type="button" onClick={status.retry}>
            Retry now
          </button>
        </div>
      </div>
    </div>
  );
}

/**
 * Failure pop-ups: a session's turn died on an error. In every window, in every area; each stays until dismissed
 * or clicked, and clicking opens Ops at that session. Dismissing it here dismisses it in every window.
 */
function FailureToasts({ failures }: { failures: FailureView[] }) {
  if (failures.length === 0) return null;
  return (
    <section className="failure-toasts" aria-label="Session failures">
      {failures.map((failure) => (
        <div key={failure.sessionId} role="alert" className="failure-toast">
          <a href={`/ops#${sessionAnchor(failure.sessionId)}`} className="failure-link" onClick={() => dismissFailure(failure.sessionId)}>
            <strong className="failure-title">Session failed in {failure.repo}</strong>
            <span className="failure-where">
              {failure.branch || 'detached'} · session {failure.sessionId.slice(0, 8)} · {failure.error}
            </span>
            {failure.message && (
              <span className="failure-message" title={failure.message}>
                {failure.message}
              </span>
            )}
          </a>
          <button
            type="button"
            className="failure-dismiss"
            aria-label={`Dismiss the failure in ${failure.repo}`}
            onClick={() => dismissFailure(failure.sessionId)}
          >
            Dismiss
          </button>
        </div>
      ))}
    </section>
  );
}

/** Jump to a tool (Ctrl K): type part of a tool's name, then Enter or click to open it. Built tools only. */
function JumpDialog({ nav, onClose }: { nav: NavArea[]; onClose: () => void }) {
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const focus = useDialogFocus();

  const all = useMemo(() => nav.flatMap((navArea) => navArea.tools.map((navTool) => ({ ...navTool, area: navArea }))), [nav]);
  const needle = query.trim().toLowerCase();
  const matches = all.filter((entry) => !needle || entry.name.toLowerCase().includes(needle) || entry.area.name.toLowerCase().includes(needle));
  const current = Math.min(active, Math.max(matches.length - 1, 0));

  useEffect(() => input.current?.focus(), []);

  const open = (href: string) => window.location.assign(href);

  function onKeyDown(event: React.KeyboardEvent) {
    if (event.key === 'Escape') onClose();
    else if (event.key === 'ArrowDown') {
      event.preventDefault();
      setActive(Math.min(current + 1, matches.length - 1));
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      setActive(Math.max(current - 1, 0));
    } else if (event.key === 'Enter' && matches[current]) open(matches[current].href);
  }

  return (
    <div className="overlay" onMouseDown={(event) => event.target === event.currentTarget && onClose()}>
      <div ref={focus.ref} role="dialog" aria-modal="true" aria-label="Jump to a tool" className="dialog jump-dialog" onKeyDown={focus.onKeyDown}>
        <div className="jump-input">
          <SearchIcon size={18} />
          <input
            ref={input}
            role="combobox"
            aria-label="Tool name"
            aria-expanded="true"
            aria-controls="jump-results"
            aria-activedescendant={matches[current] ? `jump-${matches[current].area.id}-${matches[current].id}` : undefined}
            placeholder="Jump to a tool"
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setActive(0);
            }}
            onKeyDown={onKeyDown}
          />
          <kbd>Esc</kbd>
        </div>
        <ul id="jump-results" role="listbox" aria-label="Tools" className="jump-results">
          {matches.map((entry, index) => (
            <li
              key={`${entry.area.id}/${entry.id}`}
              id={`jump-${entry.area.id}-${entry.id}`}
              role="option"
              aria-selected={index === current}
              data-area={entry.area.id}
              onMouseEnter={() => setActive(index)}
              onClick={() => open(entry.href)}
            >
              <span className="jump-tool">{entry.name}</span>
              <span className="jump-area">{entry.area.name}</span>
            </li>
          ))}
          {matches.length === 0 && <li className="jump-empty">No built tool matches.</li>}
        </ul>
      </div>
    </div>
  );
}
