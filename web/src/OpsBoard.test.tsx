import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { SessionBoardView } from './OpsBoard';
import type { Board, RepoRow, SessionView } from './sessionBoard';
import { formatClock } from './time';

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

function session(fields: Partial<SessionView> & Pick<SessionView, 'id'>): SessionView {
  return {
    branch: 'main',
    issue: null,
    state: 'working',
    stateSince: minutesAgo(1),
    lastEventAt: minutesAgo(1),
    lastKnown: false,
    lastPrompt: null,
    lastMessage: null,
    request: null,
    tasks: null,
    subagents: 0,
    ...fields,
  };
}

function board(repos: RepoRow[], extra: Partial<Board> = {}): Board {
  return { repos, failures: [], source: { status: 'ok', since: null }, ...extra };
}

test('an empty board says plainly that no sessions are running', () => {
  render(<SessionBoardView board={board([])} now={now} />);

  expect(screen.getByText('No sessions running')).toBeTruthy();
});

test('before the first board arrives, it says it is connecting, never "no sessions running"', () => {
  render(<SessionBoardView board={null} now={now} />);

  expect(screen.queryByText('No sessions running')).toBeNull();
  expect(screen.getByText(/Connecting/)).toBeTruthy();
});

test('each repo is one row, with its sessions under it: branch, state and how long in that state', () => {
  render(
    <SessionBoardView
      board={board([
        { repo: 'laurenshope/inventory', sessions: [session({ id: 's3', state: 'working', stateSince: minutesAgo(1) })] },
        {
          repo: 'midavis1111/Wren',
          sessions: [
            session({ id: 's1', branch: 'ops-sessions', state: 'working', stateSince: minutesAgo(12) }),
            session({ id: 's2', branch: 'shell', state: 'working', stateSince: minutesAgo(6) }),
          ],
        },
      ])}
      now={now}
    />,
  );

  const rows = screen.getAllByRole('region');
  expect(rows.map((row) => row.getAttribute('aria-label'))).toEqual(['laurenshope/inventory', 'midavis1111/Wren']);
  const wren = within(rows[1]).getAllByRole('listitem');
  expect(wren).toHaveLength(2);
  expect(wren[0].textContent).toContain('ops-sessions');
  expect(wren[0].textContent).toContain('Working');
  expect(wren[0].textContent).toContain('12 min');
  expect(wren[1].textContent).toContain('shell');
  expect(wren[1].textContent).toContain('6 min');
});

test('the age is relative, with the exact Central time it started available', () => {
  const since = minutesAgo(6);
  render(<SessionBoardView board={board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'yourTurn', stateSince: since })] }])} now={now} />);

  const age = screen.getByText('6 min');
  expect(age.tagName).toBe('TIME');
  expect(age.getAttribute('dateTime')).toBe(since);
  expect(age.getAttribute('title')).toBe(`Since ${formatClock(new Date(since))}`);
});

test('waiting sessions come first: Needs you, then Your turn, and their repos ahead of busy ones', () => {
  render(
    <SessionBoardView
      board={board([
        { repo: 'a/busy', sessions: [session({ id: 'a1', state: 'working' })] },
        {
          repo: 'b/mixed',
          sessions: [
            session({ id: 'b1', branch: 'one', state: 'ended' }),
            session({ id: 'b2', branch: 'two', state: 'working' }),
            session({ id: 'b3', branch: 'three', state: 'yourTurn' }),
            session({ id: 'b4', branch: 'four', state: 'needsYou' }),
          ],
        },
        { repo: 'c/turn', sessions: [session({ id: 'c1', state: 'yourTurn' })] },
      ])}
      now={now}
    />,
  );

  const rows = screen.getAllByRole('region');
  expect(rows.map((row) => row.getAttribute('aria-label'))).toEqual(['b/mixed', 'c/turn', 'a/busy']);
  expect(within(rows[0]).getAllByRole('listitem').map((item) => item.querySelector('.ops-branch')?.textContent)).toEqual(['four', 'three', 'two', 'one']);
});

test('a Needs you session shows the tool and the command it is asking to run, cut to fit with the whole text on hover', () => {
  const command = 'git push origin ops-sessions --force-with-lease';
  render(
    <SessionBoardView
      board={board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'needsYou', request: { tool: 'Bash', detail: command }, lastMessage: 'old' })] }])}
      now={now}
    />,
  );

  const item = screen.getByRole('listitem');
  expect(item.textContent).toContain('Needs you');
  expect(item.textContent).toContain('Asks to run Bash');
  expect(screen.getByText(command).getAttribute('title')).toBe(command);
  // The request is what matters now, not what Claude said before it.
  expect(item.textContent).not.toContain('old');
});

test('a session shows the start of what Claude last said, the start of the last prompt, and its issue', () => {
  render(
    <SessionBoardView
      board={board([
        { repo: 'a/b', sessions: [session({ id: 's', state: 'yourTurn', issue: 13, lastMessage: 'Done: built #13.', lastPrompt: 'Implement 13' })] },
      ])}
      now={now}
    />,
  );

  const item = screen.getByRole('listitem');
  expect(item.textContent).toContain('#13');
  expect(within(item).getByText('Done: built #13.')).toBeTruthy();
  expect(within(item).getByText('Implement 13')).toBeTruthy();
});

test('the task list shows the done count and the current step', () => {
  render(
    <SessionBoardView
      board={board([
        {
          repo: 'a/b',
          sessions: [
            session({
              id: 's',
              subagents: 2,
              tasks: [
                { content: 'Read', status: 'completed' },
                { content: 'Test', status: 'completed' },
                { content: 'Build it', status: 'in_progress' },
                { content: 'Review', status: 'pending' },
              ],
            }),
          ],
        },
      ])}
      now={now}
    />,
  );

  const item = screen.getByRole('listitem');
  expect(item.textContent).toContain('2 of 4');
  expect(item.textContent).toContain('Build it');
  expect(item.textContent).toContain('2 subagents');
});

test('a session with no task list and no subagents shows no empty box or zero count', () => {
  render(<SessionBoardView board={board([{ repo: 'a/b', sessions: [session({ id: 's' })] }])} now={now} />);

  const item = screen.getByRole('listitem');
  expect(item.querySelector('.ops-tasks')).toBeNull();
  expect(item.textContent).not.toMatch(/\b0 of|subagent/);
});

test('an ended session is marked ended', () => {
  render(<SessionBoardView board={board([{ repo: 'a/b', sessions: [session({ id: 's', state: 'ended' })] }])} now={now} />);

  const item = screen.getByRole('listitem');
  expect(item.getAttribute('data-state')).toBe('ended');
  expect(item.textContent).toContain('Ended');
});

test('a session restored after a restart reads "last known, N min ago"', () => {
  render(
    <SessionBoardView board={board([{ repo: 'a/b', sessions: [session({ id: 's', lastKnown: true, lastEventAt: minutesAgo(14) })] }])} now={now} />,
  );

  expect(screen.getByRole('listitem').textContent).toContain('last known, 14 min ago');
});

test('a broken source says so, and never reads as "no sessions running"', () => {
  render(<SessionBoardView board={board([], { source: { status: 'broken', since: minutesAgo(3) } })} now={now} />);

  expect(screen.getByRole('alert').textContent).toContain(`Session source broken since ${formatClock(new Date(minutesAgo(3)))}`);
  expect(screen.queryByText('No sessions running')).toBeNull();
});

test('a degraded source says so', () => {
  render(<SessionBoardView board={board([], { source: { status: 'degraded', since: minutesAgo(3) } })} now={now} />);

  expect(screen.getByRole('status').textContent).toContain('Session source degraded');
});
