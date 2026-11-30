import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { App } from './App';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

test('shows the Wren heading and the server status it gets back', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ status: 'ok' }))));

  render(<App />);

  expect(screen.getByRole('heading', { name: 'Wren' })).toBeTruthy();
  expect(await screen.findByText('Server: ok')).toBeTruthy();
});
