import { afterEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { GlanceLinks } from './GlanceLinks';
import type { CreatedGlanceLink, GlanceApi, GlanceLink } from './glanceApi';

afterEach(cleanup);

const fullLink = 'http://localhost:5170/ops#k=abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG';

/** An in-memory stand-in for the Settings API, the one boundary this page talks to. */
function fakeApi(initial: GlanceLink[] = []) {
  const links = [...initial];
  const api: GlanceApi = {
    list: vi.fn(async () => links.map((link) => ({ ...link }))),
    create: vi.fn(async (deviceName: string): Promise<CreatedGlanceLink> => {
      const link = { id: `id-${links.length + 1}`, deviceName, createdUtc: '2026-11-30T15:00:00Z', on: true };
      links.push(link);
      return { ...link, link: fullLink };
    }),
    turnOff: vi.fn(async (id: string) => {
      const link = links.find((candidate) => candidate.id === id)!;
      link.on = false;
      return { ...link };
    }),
  };
  return api;
}

test('creating a link shows the full link once with a copy action, then the list shows the device without it', async () => {
  const api = fakeApi();
  const writeText = vi.fn(async () => {});
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });

  render(<GlanceLinks api={api} />);
  expect(await screen.findByText('No Glance links yet.')).toBeTruthy();

  fireEvent.change(screen.getByLabelText('Device name'), { target: { value: 'Xeneon Edge' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create link' }));

  const shown = await screen.findByRole('region', { name: 'New Glance link for Xeneon Edge' });
  expect((within(shown).getByLabelText('Glance link') as HTMLInputElement).value).toBe(fullLink);
  expect(within(shown).getByText(/won't be shown again/)).toBeTruthy();

  fireEvent.click(within(shown).getByRole('button', { name: 'Copy link' }));
  expect(await within(shown).findByText('Copied')).toBeTruthy();
  expect(writeText).toHaveBeenCalledWith(fullLink);

  fireEvent.click(within(shown).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('region', { name: /New Glance link/ })).toBeNull();

  const row = screen.getByRole('row', { name: /Xeneon Edge/ });
  expect(within(row).getByText('On')).toBeTruthy();
  expect(document.body.textContent).not.toContain('#k=');
});

test('turning a link off asks first; cancel leaves it on, confirming shows it off', async () => {
  const api = fakeApi([{ id: 'edge', deviceName: 'Xeneon Edge', createdUtc: '2026-11-01T12:00:00Z', on: true }]);

  render(<GlanceLinks api={api} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Turn off Xeneon Edge' }));

  const confirm = screen.getByRole('alertdialog', { name: 'Turn off Xeneon Edge?' });
  fireEvent.click(within(confirm).getByRole('button', { name: 'Cancel' }));
  expect(api.turnOff).not.toHaveBeenCalled();
  expect(within(screen.getByRole('row', { name: /Xeneon Edge/ })).getByText('On')).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Turn off Xeneon Edge' }));
  fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Turn off' }));

  const row = screen.getByRole('row', { name: /Xeneon Edge/ });
  expect(await within(row).findByText('Off')).toBeTruthy();
  expect(api.turnOff).toHaveBeenCalledWith('edge');
  expect(within(row).queryByRole('button', { name: /Turn off/ })).toBeNull();
});

test('a refused create shows why and shows no link', async () => {
  const api = fakeApi();
  api.create = vi.fn(async () => {
    throw new Error('Name the device this link is for.');
  });

  render(<GlanceLinks api={api} />);
  fireEvent.change(await screen.findByLabelText('Device name'), { target: { value: 'x' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create link' }));

  expect((await screen.findByRole('alert')).textContent).toContain('Name the device this link is for.');
  expect(screen.queryByRole('region', { name: /New Glance link/ })).toBeNull();
});
