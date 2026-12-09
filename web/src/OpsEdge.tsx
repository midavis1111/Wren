import { Fragment, useEffect, useRef, useState, type ReactNode } from 'react';
import { AskStack, usePopupRepo } from './OpsAsks';
import { RequestBlock, SourceNotices, sessionAnchor } from './OpsParts';
import { EDGE_MIN, breakPoints, columnNames, doingWords, edgeColumns, lastFinished, planEdge, watchedCount, type EdgeColumn, type RunLine } from './edgeModel';
import { BackIcon, BranchIcon, CheckIcon, ChevronIcon, ClockIcon, CrossIcon, ExternalIcon, HandIcon, PencilIcon, RunningIcon, SearchIcon, TerminalIcon } from './icons';
import { SHOWN_LABELS, repoHref, sessionTitle, shownSince, type Feed, type OpsFeeds, type ShownSession } from './opsModel';
import { taskProgress, type Board } from './sessionBoard';
import { accountHref, type OpsPointer } from './settingsModel';
import { formatAge, formatClock } from './time';

/**
 * The Ops dashboard on the Edge strip (#48, Design's "Ops · Edge, all states", boards 1, 2 and 7): a column per repo
 * with something going on, its Claude sessions, then its runs and walks one line each. Watch-only: a failed or waiting
 * line opens the run's own page, and nothing here writes to GitHub or AWS.
 */
export function EdgeDashboard({ board, now, streamDown, feeds, pointer = null }: { board: Board; now: Date; streamDown: boolean; feeds: OpsFeeds; pointer?: OpsPointer | null }) {
  const columns = edgeColumns(board, feeds, now);
  return (
    <div className="ops edge" data-layout="strip">
      <div className="edge-area">
        <SourceNotices source={board.source} streamDown={streamDown} />
        <FeedNotices feeds={feeds} pointer={pointer} />
        {columns.length === 0 ? <NothingRunning feeds={feeds} now={now} /> : <EdgeColumns columns={columns} board={board} now={now} />}
      </div>
    </div>
  );
}

const SOURCE_NAMES = [
  ['localGit', 'Local git'],
  ['github', 'GitHub'],
  ['aws', 'AWS'],
] as const;

/**
 * With no source pills on the Edge, a polled source that is stale or broken says so in one line above the columns,
 * and so does each broken account, linking to it in Settings (or, with no word from Settings, each repo its account
 * can't read). Nothing shows while every source is fine.
 */
function FeedNotices({ feeds, pointer }: { feeds: OpsFeeds; pointer: OpsPointer | null }) {
  const notices: { key: string; tone: 'broken' | 'degraded'; text: ReactNode }[] = [];
  for (const pill of pointer?.pills ?? []) {
    notices.push({
      key: `account:${pill.accountId}`,
      tone: 'broken',
      text: (
        <>
          <strong>{pill.text}.</strong> Wren can’t read its repos.{' '}
          <a className="edge-notice-link" href={accountHref(pill.accountId)}>
            Check the account in Settings
          </a>
        </>
      ),
    });
  }
  for (const [key, name] of SOURCE_NAMES) {
    const feed = feeds[key] as Feed<Record<string, { status?: string; problem?: string | null }>>;
    if (feed.status === 'notConnected' || feed.status === 'fresh') continue;
    const lastRead = feed.readAt ? `last read at ${formatClock(new Date(feed.readAt))}` : 'never read';
    if (feed.status === 'stale') {
      notices.push({ key, tone: 'degraded', text: <><strong>{name} is stale,</strong> {lastRead}. What shows may be out of date.</> });
    } else {
      notices.push({
        key,
        tone: 'broken',
        text: (
          <>
            <strong>{name} can’t be read:</strong> {(feed.problem ?? 'no answer').replace(/\.$/, '')}, {lastRead}.{key !== 'localGit' && <> <SettingsLink /></>}
          </>
        ),
      });
    }
  }
  for (const [key, name] of SOURCE_NAMES.slice(1)) {
    const feed = feeds[key] as Feed<Record<string, { status?: string; problem?: string | null }>>;
    const provider = key === 'github' ? 'github' : 'aws';
    if (feed.status === 'notConnected' || feed.status === 'broken' || pointer?.pills.some((pill) => pill.provider === provider)) continue;
    for (const [repo, data] of Object.entries(feed.data)) {
      if (data.status !== 'broken') continue;
      notices.push({
        key: `${key}:${repo}`,
        tone: 'broken',
        text: (
          <>
            <strong>
              Can’t read {repo} on {name}:
            </strong>{' '}
            {(data.problem ?? `${name} turned Wren away`).replace(/\.$/, '')}. <SettingsLink />
          </>
        ),
      });
    }
  }
  return (
    <>
      {notices.map((notice) => (
        <p key={notice.key} role="status" className="ops-notice edge-notice" data-tone={notice.tone}>
          {notice.text}
        </p>
      ))}
    </>
  );
}

function SettingsLink() {
  return (
    <a className="edge-notice-link" href="/settings">
      Check the account in Settings
    </a>
  );
}

/** Board 1: nothing running anywhere. One card, then the latest finished runs. */
function NothingRunning({ feeds, now }: { feeds: OpsFeeds; now: Date }) {
  const watched = watchedCount(feeds);
  const finished = lastFinished(feeds, now);
  return (
    <div className="edge-empty">
      <section className="edge-empty-card" aria-label="Nothing running">
        <h2 className="edge-empty-title">
          <span className="edge-empty-check">
            <CheckIcon size={30} />
          </span>
          Nothing running
        </h2>
        <p className="edge-empty-words">
          No Claude sessions, runs or walks right now.
          {watched > 0 && ` Wren is watching ${watched} ${watched === 1 ? 'repo' : 'repos'}; they show up here the moment something starts.`}
        </p>
        {finished.length > 0 && (
          <>
            <h3 className="edge-label">Last finished</h3>
            <ul className="edge-lines" aria-label="Last finished">
              {finished.map((line) => (
                <Line key={line.key} line={line} />
              ))}
            </ul>
          </>
        )}
      </section>
    </div>
  );
}

/** The columns, equal widths down to EDGE_MIN; past that "+N more" scrolls the row, one column per tap, then reads Back. */
function EdgeColumns({ columns, board, now }: { columns: EdgeColumn[]; board: Board; now: Date }) {
  const area = useRef<HTMLDivElement>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState<number | null>(null);
  const [view, setView] = useState({ offEdge: 0, scrolled: false });

  useEffect(() => {
    const element = area.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => setWidth(Math.floor(entry.contentRect.width)));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const plan = planEdge(columns.length, width);
  const names = columnNames(columns.map((column) => column.repo));
  const hidden = columns.length - plan.fits;

  const measure = () => {
    const box = scroller.current;
    if (!box) return;
    const right = box.scrollLeft + box.clientWidth + 1;
    const shown = [...box.children] as HTMLElement[];
    setView({ offEdge: shown.filter((column) => column.offsetLeft + column.offsetWidth > right).length, scrolled: box.scrollLeft > 0 });
  };
  useEffect(measure, [width, columns.length]);

  const offEdge = width === null ? 0 : view.offEdge || (view.scrolled ? 0 : hidden);
  const onMore = () => {
    const box = scroller.current;
    if (!box) return;
    if (offEdge === 0) {
      box.scrollTo({ left: 0, behavior: 'smooth' });
      return;
    }
    const right = box.scrollLeft + box.clientWidth + 1;
    const next = ([...box.children] as HTMLElement[]).find((column) => column.offsetLeft + column.offsetWidth > right);
    if (next) box.scrollTo({ left: next.offsetLeft + next.offsetWidth - box.clientWidth, behavior: 'smooth' });
  };

  return (
    <div className="ops-strip edge-strip" ref={area}>
      <div className="ops-columns" ref={scroller} onScroll={measure}>
        {columns.map((column) => (
          <Column key={column.repo} column={column} name={names.get(column.repo)!} board={board} now={now} width={plan.width ?? undefined} />
        ))}
      </div>
      {hidden > 0 && (
        <button
          type="button"
          className="ops-more edge-more"
          onClick={onMore}
          aria-label={offEdge === 0 ? 'Back to the first repos' : `Show ${offEdge} more ${offEdge === 1 ? 'repo' : 'repos'}`}
        >
          {offEdge === 0 ? (
            <>
              <BackIcon size={22} />
              <span className="ops-more-label">Back</span>
            </>
          ) : (
            <>
              <span className="ops-more-count">+{offEdge}</span>
              <span className="ops-more-label">more</span>
              <ChevronIcon size={20} />
            </>
          )}
        </button>
      )}
    </div>
  );
}

/** One repo: its name (no owner, item 7) and session count, its Asks (#46), its Claude sessions, then its runs at the bottom. */
function Column({ column, name, board, now, width }: { column: EdgeColumn; name: string; board: Board; now: Date; width?: number }) {
  const { repo, sessions, lines } = column;
  const popup = usePopupRepo() === repo;
  // The repo's whole row, for its Asks: the column's own list may be empty while the row isn't.
  const asks = board.repos.find((row) => row.repo === repo)?.asks ?? column.asks;
  return (
    <section className="ops-repo edge-column" data-popup={popup || undefined} aria-label={repo} style={{ width, minWidth: EDGE_MIN }}>
      <header className="edge-head">
        <h3 className="edge-repo">
          <a href={repoHref(repo)} aria-label={repo} title={repo}>
            {name}
          </a>
        </h3>
        <span className="edge-count">
          {sessions.length} {sessions.length === 1 ? 'session' : 'sessions'}
        </span>
      </header>
      <AskStack asks={asks} repo={repo} now={now} />
      <section className="edge-section" aria-label="Claude sessions">
        <h4 className="edge-label">Claude</h4>
        {sessions.length === 0 ? (
          <p className="edge-none">No Claude sessions</p>
        ) : (
          <ul className="edge-sessions">
            {sessions.map((item) => (
              <SessionBox key={item.session.id} item={item} now={now} />
            ))}
          </ul>
        )}
      </section>
      <div className="spacer" />
      {lines.length > 0 && (
        <section className="edge-section" aria-label="Runs and walks">
          <h4 className="edge-label">Runs and walks</h4>
          <ul className="edge-lines" aria-label={`${repo} runs and walks`}>
            {lines.map((line) => (
              <Line key={line.key} line={line} />
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}

function DoingIcon({ item }: { item: ShownSession }) {
  if (item.shown !== 'working') return <span className="edge-state-dot" />;
  switch (item.session.doing?.tool) {
    case 'Bash':
    case 'PowerShell':
      return <TerminalIcon size={18} />;
    case 'Edit':
    case 'Write':
    case 'MultiEdit':
    case 'NotebookEdit':
      return <PencilIcon size={18} />;
    case 'Read':
    case 'Grep':
    case 'Glob':
      return <SearchIcon size={18} />;
    default:
      return <RunningIcon size={18} />;
  }
}

/** One session: its task, its branch, and what it is doing now with how long, or how far along it is. */
function SessionBox({ item, now }: { item: ShownSession; now: Date }) {
  const { session, shown } = item;
  const progress = taskProgress(session.tasks);
  const title = sessionTitle(session);
  const doing = shown === 'failed' ? SHOWN_LABELS.failed : doingWords(session);
  const since = shown === 'working' && session.doing ? session.doing.since : shownSince(item);
  const along = progress
    ? `step ${Math.min(progress.done + 1, progress.total)} of ${progress.total}${session.subagents > 0 ? ` · ${session.subagents} ${session.subagents === 1 ? 'subagent' : 'subagents'}` : ''}`
    : formatAge(now.getTime() - new Date(since).getTime());
  return (
    <li id={sessionAnchor(session.id)} className="edge-session" data-state={shown} data-last-known={session.lastKnown || undefined} tabIndex={-1}>
      <span className="edge-task" title={title}>
        {title}
      </span>
      <span className="edge-branch">
        <BranchIcon size={15} />
        {session.branch || 'detached'}
      </span>
      <span className="edge-doing">
        <span className="edge-doing-icon">
          <DoingIcon item={item} />
        </span>
        <span className="edge-doing-words" title={doing}>
          {doing}
          {session.lastKnown && ', last known'}
        </span>
        <span className="edge-doing-time">{along}</span>
      </span>
      <RequestBlock item={item} />
    </li>
  );
}

function LineIcon({ line }: { line: RunLine }) {
  switch (line.state) {
    case 'failed':
      return <CrossIcon size={20} />;
    case 'waiting':
      return <HandIcon size={20} />;
    case 'queued':
      return <ClockIcon size={20} />;
    case 'passed':
      return <CheckIcon size={20} />;
    default:
      return <RunningIcon size={20} />;
  }
}

/** A name that wraps after its "-", ".", "/" and "_" before anywhere else, never cut (item 8). */
function Breakable({ text }: { text: string }) {
  return (
    <>
      {breakPoints(text).map((piece, index) => (
        <Fragment key={index}>
          {index > 0 && <wbr />}
          {piece}
        </Fragment>
      ))}
    </>
  );
}

/**
 * One run or walk, one line: icon, name, kind, state word, time; a failed or waiting run opens its page. Never Approve.
 * A walk (#49) has no page to open, and names its issue on hover.
 */
function Line({ line }: { line: RunLine }) {
  const open = (line.state === 'failed' || line.state === 'waiting') && line.url;
  return (
    <li className="edge-line" data-kind={line.kind} data-state={line.state} title={line.issue ? `Issue #${line.issue}` : undefined}>
      <span className="edge-line-icon">
        <LineIcon line={line} />
      </span>
      <span className="edge-line-name">
        <Breakable text={line.name} />
        {line.repo && (
          <span className="edge-line-repo">
            {' · '}
            <Breakable text={line.repo} />
          </span>
        )}
      </span>
      {/* A walk's name already says Walk. */}
      {line.kind !== 'walk' && <span className="edge-line-kind">{line.kind === 'action' ? 'Action' : 'Pipeline'}</span>}
      <span className="edge-line-word">{line.word}</span>
      <span className="edge-line-time">{line.time}</span>
      {open && (
        <a className="edge-open" href={line.url!} target="_blank" rel="noreferrer" aria-label={`Open ${line.name}`}>
          Open
          <ExternalIcon size={16} />
        </a>
      )}
    </li>
  );
}
