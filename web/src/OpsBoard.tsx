import { STATE_LABELS, useBoard, useNow, type Board } from './sessionBoard';
import { formatAge, formatClock } from './time';

/** The Ops page: Claude sessions, live, one row per repo. A plain layout until Design reshapes it. */
export function OpsBoard() {
  const board = useBoard();
  const now = useNow();
  return <SessionBoardView board={board} now={now} />;
}

/** The board as given, aged against `now`. Null means the first board hasn't arrived yet. */
export function SessionBoardView({ board, now }: { board: Board | null; now: Date }) {
  return (
    <div className="ops-board">
      <h2 className="ops-title">Claude sessions</h2>
      {board === null ? (
        <p className="ops-empty">Connecting to the session board…</p>
      ) : board.repos.length === 0 ? (
        <p className="ops-empty">No sessions running</p>
      ) : (
        board.repos.map((row) => (
          <section key={row.repo} className="ops-repo" aria-label={row.repo}>
            <h3 className="ops-repo-name">{row.repo}</h3>
            <ul className="ops-sessions">
              {row.sessions.map((session) => {
                const since = new Date(session.stateSince);
                return (
                  <li key={session.id} className="ops-session" data-state={session.state}>
                    <span className="ops-branch">{session.branch || 'detached'}</span>
                    <span className="ops-state">{STATE_LABELS[session.state]}</span>
                    <time className="ops-age" dateTime={session.stateSince} title={`Since ${formatClock(since)}`}>
                      {formatAge(now.getTime() - since.getTime())}
                    </time>
                  </li>
                );
              })}
            </ul>
          </section>
        ))
      )}
    </div>
  );
}
