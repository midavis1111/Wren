import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { TestPage, TestView } from './TestPage';
import type { Layout } from './layout';
import type { TestState } from './testApi';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

/** A catalog as the server sends it: two Ops groups, one event that can't apply, and Work with nothing yet. */
function catalog(testMode: boolean): TestState {
  return {
    testMode,
    areas: [
      {
        id: 'ops',
        name: 'Ops',
        groups: [
          {
            name: 'Claude sessions',
            events: [
              { id: 'session-start', label: 'A session starts', available: true, unavailable: null },
              { id: 'session-working', label: 'A session goes Working', available: false, unavailable: 'No simulated session is waiting' },
            ],
          },
          { name: 'GitHub Actions', events: [{ id: 'run-queue', label: 'A run is queued', available: true, unavailable: null }] },
        ],
      },
      { id: 'work', name: 'Work', groups: [] },
    ],
  };
}

function show(state: TestState, layout: Layout = 'normal') {
  const calls = { mode: vi.fn(), fire: vi.fn(), reset: vi.fn() };
  render(<TestView state={state} layout={layout} onMode={calls.mode} onFire={calls.fire} onReset={calls.reset} />);
  return calls;
}

test('the buttons are drawn from the catalog, grouped by area and source', () => {
  show(catalog(true));

  const ops = screen.getByRole('region', { name: 'Ops simulations' });
  const sessions = within(ops).getByRole('group', { name: 'Claude sessions' });
  expect(within(sessions).getAllByRole('button').map((button) => button.textContent)).toEqual(['A session starts', 'A session goes Working']);
  expect(within(within(ops).getByRole('group', { name: 'GitHub Actions' })).getByRole('button', { name: 'A run is queued' })).toBeTruthy();
  // Work has no screens yet: its group is there, saying so.
  expect(screen.getByRole('region', { name: 'Work simulations' }).textContent).toContain('Nothing to simulate in Work yet.');
});

test('an event that can’t apply right now is unavailable and says why; the rest fire by id', () => {
  const calls = show(catalog(true));

  const working = screen.getByRole('button', { name: 'A session goes Working' }) as HTMLButtonElement;
  expect(working.disabled).toBe(true);
  expect(working.title).toBe('No simulated session is waiting');

  fireEvent.click(screen.getByRole('button', { name: 'A session starts' }));
  expect(calls.fire).toHaveBeenCalledWith('session-start');
  fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
  expect(calls.reset).toHaveBeenCalledOnce();
});

test('while test mode is off the switch says so, and nothing can be fired or reset', () => {
  const calls = show(catalog(false));

  const toggle = screen.getByRole('switch', { name: 'Test mode' });
  expect(toggle.getAttribute('aria-checked')).toBe('false');
  expect(toggle.textContent).toBe('Off');
  for (const name of ['A session starts', 'A session goes Working', 'A run is queued', 'Reset']) {
    const button = screen.getByRole('button', { name }) as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    expect(button.title).toBe('Turn test mode on first');
  }

  fireEvent.click(toggle);
  expect(calls.mode).toHaveBeenCalledWith(true);
});

test('while test mode is on the switch turns it off', () => {
  const calls = show(catalog(true));

  const toggle = screen.getByRole('switch', { name: 'Test mode' });
  expect(toggle.getAttribute('aria-checked')).toBe('true');
  fireEvent.click(toggle);
  expect(calls.mode).toHaveBeenCalledWith(false);
});

test('on the strip every control is a large one', () => {
  show(catalog(true), 'strip');

  expect(screen.getByRole('switch', { name: 'Test mode' }).getAttribute('data-size')).toBe('large');
  for (const button of screen.getAllByRole('button')) expect(button.getAttribute('data-size')).toBe('large');
});

test('the page reads the catalog from the server, fires through it, and reads again', async () => {
  let state = catalog(true);
  const calls: { method: string; url: string; body?: string }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET';
      calls.push({ method, url, body: init?.body as string | undefined });
      if (method === 'POST' && url === '/api/test/events') {
        state = catalog(true);
        state.areas[0].groups[0].events[1] = { id: 'session-working', label: 'A session goes Working', available: true, unavailable: null };
        return new Response(null, { status: 204 });
      }
      return new Response(JSON.stringify(state), { status: 200 });
    }),
  );

  render(<TestPage testMode board={null} sources={null} />);
  fireEvent.click(await screen.findByRole('button', { name: 'A session starts' }));

  await waitFor(() => expect((screen.getByRole('button', { name: 'A session goes Working' }) as HTMLButtonElement).disabled).toBe(false));
  expect(calls).toContainEqual({ method: 'POST', url: '/api/test/events', body: JSON.stringify({ id: 'session-start' }) });
});

test('a call the server refuses is said on the page', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (_url: string, init?: RequestInit) =>
      (init?.method ?? 'GET') === 'GET' ? new Response(JSON.stringify(catalog(true)), { status: 200 }) : new Response(null, { status: 409 }),
    ),
  );

  render(<TestPage testMode board={null} sources={null} />);
  fireEvent.click(await screen.findByRole('button', { name: 'A session starts' }));

  expect((await screen.findByRole('alert')).textContent).toContain('Wren couldn’t do that');
});
