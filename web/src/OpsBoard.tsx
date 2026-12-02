import { useEffect, useRef } from 'react';
import {
  STATE_LABELS,
  sortWaitingFirst,
  taskProgress,
  useNow,
  type Board,
  type SessionView,
  type SourceView,
} from './sessionBoard';
import { formatAge, formatClock } from './time';

/** The Ops page: Claude sessions, live, one row per repo, Waiting first. A plain layout until Design reshapes it. */
export function OpsBoard({ board, streamDown = false }: { board: Board | null; streamDown?: boolean }) {
  const now = useNow();
  return <SessionBoardView board={board} now={now} streamDown={streamDown} />;
}

/** The anchor a failure pop-up links to: /ops#session-<id>. */
export function sessionAnchor(sessionId: string): string {
  return `session-${sessionId}`;
}

/** The board as given, aged against `now`. Null means the first board hasn't arrived yet. */
export function SessionBoardView({ board, now, streamDown = false }: { board: Board | null; now: Date; streamDown?: boolean }) {
  useScrollToLinkedSession(board !== null);

  return (
    <div className="ops-board">
      <h2 className="ops-title">Claude sessions</h2>
      {board && <SourceNotice source={board.source} />}
      {board && streamDown && (
        <p role="status" className="ops-notice" data-tone="degraded">
          Lost the live session feed; showing the board as it was. Reconnecting…
        </p>
      )}
      {board === null ? (
        <p className="ops-empty">Connecting to the session board…</p>
      ) : board.repos.length === 0 ? (
        <p className="ops-empty">{board.source.status === 'broken' ? 'No sessions to show while the session source is broken' : 'No sessions running'}</p>
      ) : (
        sortWaitingFirst(board.repos).map((row) => (
          <section key={row.repo} className="ops-repo" aria-label={row.repo}>
            <h3 className="ops-repo-name">{row.repo}</h3>
            <ul className="ops-sessions">
              {row.sessions.map((session) => (
                <SessionItem key={session.id} session={session} now={now} />
              ))}
            </ul>
          </section>
        ))
      )}
    </div>
  );
}

function SessionItem({ session, now }: { session: SessionView; now: Date }) {
  const since = new Date(session.stateSince);
  const lastEvent = new Date(session.lastEventAt);
  const progress = taskProgress(session.tasks);

  return (
    <li id={sessionAnchor(session.id)} className="ops-session" data-state={session.state} data-last-known={session.lastKnown || undefined} tabIndex={-1}>
      <div className="ops-session-line">
        <span className="ops-branch">{session.branch || 'detached'}</span>
        {session.issue !== null && (
          <span className="ops-issue" title={`Best guess from the branch name: issue ${session.issue}`}>
            #{session.issue}
          </span>
        )}
        {session.subagents > 0 && (
          <span className="ops-subagents">
            {session.subagents} {session.subagents === 1 ? 'subagent' : 'subagents'}
          </span>
        )}
        <span className="ops-state">{STATE_LABELS[session.state]}</span>
        {session.lastKnown ? (
          <time className="ops-age ops-last-known" dateTime={session.lastEventAt} title={`Last heard from at ${formatClock(lastEvent)}`}>
            last known, {formatAge(now.getTime() - lastEvent.getTime())} ago
          </time>
        ) : (
          <time className="ops-age" dateTime={session.stateSince} title={`Since ${formatClock(since)}`}>
            {formatAge(now.getTime() - since.getTime())}
          </time>
        )}
      </div>

      {session.state === 'needsYou' && session.request && (
        <Detail className="ops-request" label={session.request.tool ? `Asks to run ${session.request.tool}` : 'Asks permission'} text={session.request.detail} />
      )}
      {progress && (
        <div className="ops-tasks">
          <span className="ops-task-count">
            {progress.done} of {progress.total}
          </span>
          {progress.current && <span className="ops-task-current" title={progress.current}>{progress.current}</span>}
        </div>
      )}
      {session.state !== 'needsYou' && session.lastMessage && <Detail className="ops-message" label="Claude" text={session.lastMessage} />}
      {session.lastPrompt && <Detail className="ops-prompt" label="You" text={session.lastPrompt} />}
    </li>
  );
}

/** One line of detail, cut to fit with an ellipsis; the whole text is on hover. */
function Detail({ className, label, text }: { className: string; label: string; text: string | null }) {
  return (
    <div className={`ops-detail ${className}`}>
      <span className="ops-detail-label">{label}</span>
      {text && (
        <span className="ops-detail-text" title={text}>
          {text}
        </span>
      )}
    </div>
  );
}

/** Says when the board can't be fully trusted, never leaving it to look like "no sessions". */
function SourceNotice({ source }: { source: SourceView }) {
  if (source.status === 'ok') return null;
  const since = source.since ? ` since ${formatClock(new Date(source.since))}` : '';
  return source.status === 'broken' ? (
    <p role="alert" className="ops-notice" data-tone="broken">
      <strong>Session source broken{since}.</strong> Wren is getting session events it can’t read; the hook format may have changed.
      Sessions shown are as last understood.
    </p>
  ) : (
    <p role="status" className="ops-notice" data-tone="degraded">
      <strong>Session source degraded{since}.</strong> Wren can’t read Claude Code’s session files, so crashed sessions only leave
      the board by time.
    </p>
  );
}

/** Opening /ops#session-<id> (from a failure pop-up) brings that session into view once the board arrives. */
function useScrollToLinkedSession(ready: boolean) {
  const done = useRef(false);
  useEffect(() => {
    if (!ready || done.current) return;
    done.current = true;
    const id = decodeURIComponent(window.location.hash.slice(1));
    if (!id.startsWith('session-')) return;
    const target = document.getElementById(id);
    target?.scrollIntoView?.({ block: 'center' });
    target?.focus({ preventScroll: true });
  }, [ready]);
}
