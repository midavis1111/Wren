import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import { App } from './App';
import type { Area } from './registry';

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

test('a tool marked built in the registry appears as a link; unbuilt tools do not', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ status: 'ok' }))));
  const registry: Area[] = [
    {
      id: 'utilities',
      name: 'Utilities',
      tools: [
        { id: 'json', name: 'JSON', built: true },
        { id: 'jwt', name: 'JWT decoder', built: false },
      ],
    },
    { id: 'ops', name: 'Ops', tools: [{ id: 'aws-pipelines', name: 'AWS pipelines', built: false }] },
  ];

  render(<App registry={registry} />);
  const nav = screen.getByRole('navigation', { name: 'Wren' });

  expect(within(nav).getByRole('link', { name: 'JSON' }).getAttribute('href')).toBe('/utilities/json');
  expect(within(nav).queryByRole('link', { name: 'JWT decoder' })).toBeNull();
  expect(within(within(nav).getByRole('group', { name: 'Ops' })).queryAllByRole('link')).toHaveLength(0);
  await screen.findByText('Server: ok');
});
