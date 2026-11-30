import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { OpsPage } from './OpsPage';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', '/');
});

const key = 'abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG';

test('sends the key from after the # in a header, never in the address, and shows what the API returns', async () => {
  window.history.replaceState(null, '', `/ops#k=${key}`);
  const fetchMock = vi.fn(async () => new Response(JSON.stringify({ title: 'Ops', message: 'Unlocked from the API.' })));
  vi.stubGlobal('fetch', fetchMock);

  render(<OpsPage />);

  expect(await screen.findByRole('heading', { name: 'Ops' })).toBeTruthy();
  expect(screen.getByText('Unlocked from the API.')).toBeTruthy();
  const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
  expect(url).toBe('/api/ops');
  expect(url).not.toContain(key);
  expect(new Headers(init.headers).get('X-Glance-Key')).toBe(key);
});

test('a refused key shows nothing at all', async () => {
  window.history.replaceState(null, '', '/ops#k=wrong');
  const fetchMock = vi.fn(async () => new Response(null, { status: 401 }));
  vi.stubGlobal('fetch', fetchMock);

  const { container } = render(<OpsPage />);

  await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
  await Promise.resolve();
  expect(container.innerHTML).toBe('');
});

test('with no key it asks the API nothing and shows nothing', () => {
  window.history.replaceState(null, '', '/ops');
  const fetchMock = vi.fn();
  vi.stubGlobal('fetch', fetchMock);

  const { container } = render(<OpsPage />);

  expect(fetchMock).not.toHaveBeenCalled();
  expect(container.innerHTML).toBe('');
});
