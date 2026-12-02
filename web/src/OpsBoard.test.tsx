import { afterEach, expect, test } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { SessionBoardView } from './OpsBoard';
import type { Board } from './sessionBoard';
import { formatClock } from './time';

afterEach(cleanup);

const now = new Date(Date.UTC(2026, 11, 1, 21, 0, 0));
const minutesAgo = (minutes: number) => new Date(now.getTime() - minutes * 60_000).toISOString();

test('an empty board says plainly that no sessions are running', () => {
  render(<SessionBoardView board={{ repos: [] }} now={now} />);

  expect(screen.getByText('No sessions running')).toBeTruthy();
});

test('before the first board arrives, it says it is connecting, never "no sessions running"', () => {
  render(<SessionBoardView board={null} now={now} />);

  expect(screen.queryByText('No sessions running')).toBeNull();
  expect(screen.getByText(/Connecting/)).toBeTruthy();
});

test('each repo is one row, with its sessions under it: branch, state and how long in that state', () => {
  const board: Board = {
    repos: [
      { repo: 'laurenshope/inventory', sessions: [{ id: 's3', branch: 'main', state: 'working', stateSince: minutesAgo(1) }] },
      {
        repo: 'midavis1111/Wren',
        sessions: [
          { id: 's1', branch: 'ops-sessions', state: 'working', stateSince: minutesAgo(12) },
          { id: 's2', branch: 'shell', state: 'yourTurn', stateSince: minutesAgo(6) },
        ],
      },
    ],
  };

  render(<SessionBoardView board={board} now={now} />);

  const rows = screen.getAllByRole('region');
  expect(rows.map((row) => row.getAttribute('aria-label'))).toEqual(['laurenshope/inventory', 'midavis1111/Wren']);
  const wren = within(rows[1]).getAllByRole('listitem');
  expect(wren).toHaveLength(2);
  expect(wren[0].textContent).toContain('ops-sessions');
  expect(wren[0].textContent).toContain('Working');
  expect(wren[0].textContent).toContain('12 min');
  expect(wren[1].textContent).toContain('shell');
  expect(wren[1].textContent).toContain('Your turn');
  expect(wren[1].textContent).toContain('6 min');
});

test('the age is relative, with the exact Central time it started available', () => {
  const since = minutesAgo(6);
  render(
    <SessionBoardView board={{ repos: [{ repo: 'a/b', sessions: [{ id: 's', branch: 'main', state: 'yourTurn', stateSince: since }] }] }} now={now} />,
  );

  const age = screen.getByText('6 min');
  expect(age.tagName).toBe('TIME');
  expect(age.getAttribute('dateTime')).toBe(since);
  expect(age.getAttribute('title')).toBe(`Since ${formatClock(new Date(since))}`);
});
