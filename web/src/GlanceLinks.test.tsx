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

async function makeLink(deviceName: string) {
  fireEvent.click(await screen.findByRole('button', { name: 'New Glance link' }));
  const dialog = screen.getByRole('dialog', { name: 'New Glance link' });
  fireEvent.change(within(dialog).getByLabelText('Device name'), { target: { value: deviceName } });
  fireEvent.click(within(dialog).getByRole('button', { name: 'Make link' }));
}

test('making a link shows the full link once with a copy action, then the list shows the device without it', async () => {
  const api = fakeApi();
  const writeText = vi.fn(async () => {});
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });

  render(<GlanceLinks api={api} />);
  expect(await screen.findByText('No Glance links yet.')).toBeTruthy();
  await makeLink('Xeneon Edge');

  const shown = await screen.findByRole('dialog', { name: 'Copy this link now' });
  expect((within(shown).getByLabelText('Glance link') as HTMLTextAreaElement).value).toBe(fullLink);
  expect(within(shown).getByText('This is the only time the full link is shown.')).toBeTruthy();

  fireEvent.click(within(shown).getByRole('button', { name: 'Copy link' }));
  expect(await within(shown).findByText('Copied')).toBeTruthy();
  expect(writeText).toHaveBeenCalledWith(fullLink);

  // Done waits until the link is marked saved, so it can't be closed by accident.
  const done = within(shown).getByRole('button', { name: 'Done' }) as HTMLButtonElement;
  expect(done.disabled).toBe(true);
  fireEvent.click(within(shown).getByLabelText('I’ve saved the link'));
  expect(done.disabled).toBe(false);
  fireEvent.click(done);
  expect(screen.queryByRole('dialog', { name: 'Copy this link now' })).toBeNull();

  const row = screen.getByRole('row', { name: /Xeneon Edge/ });
  expect(within(row).getByText('On')).toBeTruthy();
  expect(within(row).getByText('Nov 30, 2026')).toBeTruthy();
  expect(document.body.textContent).not.toContain('#k=');
});

test('cancel closes the new-link dialog without making a link', async () => {
  const api = fakeApi();
  render(<GlanceLinks api={api} />);

  fireEvent.click(await screen.findByRole('button', { name: 'New Glance link' }));
  fireEvent.click(within(screen.getByRole('dialog', { name: 'New Glance link' })).getByRole('button', { name: 'Cancel' }));

  expect(screen.queryByRole('dialog')).toBeNull();
  expect(api.create).not.toHaveBeenCalled();
});

test('Tab stays inside an open dialog, wrapping at both ends', async () => {
  render(<GlanceLinks api={fakeApi()} />);
  fireEvent.click(await screen.findByRole('button', { name: 'New Glance link' }));
  const dialog = screen.getByRole('dialog', { name: 'New Glance link' });
  const name = within(dialog).getByLabelText('Device name');
  const make = within(dialog).getByRole('button', { name: 'Make link' });

  make.focus();
  fireEvent.keyDown(make, { key: 'Tab' });
  expect(document.activeElement).toBe(name);

  fireEvent.keyDown(name, { key: 'Tab', shiftKey: true });
  expect(document.activeElement).toBe(make);
});

test('closing a dialog puts focus back on the button that opened it', async () => {
  const api = fakeApi([{ id: 'edge', deviceName: 'Xeneon Edge', createdUtc: '2026-11-01T12:00:00Z', on: true }]);
  render(<GlanceLinks api={api} />);

  const opener = await screen.findByRole('button', { name: 'New Glance link' });
  opener.focus();
  fireEvent.click(opener);
  fireEvent.keyDown(within(screen.getByRole('dialog', { name: 'New Glance link' })).getByLabelText('Device name'), { key: 'Escape' });
  expect(document.activeElement).toBe(opener);

  const turnOff = screen.getByRole('button', { name: 'Turn off Xeneon Edge' });
  turnOff.focus();
  fireEvent.click(turnOff);
  fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Keep it on' }));
  expect(document.activeElement).toBe(turnOff);
});

test('after the shown-once link is closed, focus goes back to New Glance link', async () => {
  Object.defineProperty(navigator, 'clipboard', { value: { writeText: vi.fn(async () => {}) }, configurable: true });
  render(<GlanceLinks api={fakeApi()} />);

  const opener = await screen.findByRole('button', { name: 'New Glance link' });
  opener.focus();
  await makeLink('Xeneon Edge');
  const shown = await screen.findByRole('dialog', { name: 'Copy this link now' });
  // The closing new-link dialog doesn't pull focus out of the one that replaced it.
  expect(document.activeElement).toBe(within(shown).getByRole('button', { name: 'Copy link' }));
  fireEvent.click(within(shown).getByLabelText('I’ve saved the link'));
  fireEvent.click(within(shown).getByRole('button', { name: 'Done' }));

  expect(document.activeElement).toBe(opener);
});

test('turning a link off asks first; keeping it leaves it on, confirming shows it off', async () => {
  const api = fakeApi([{ id: 'edge', deviceName: 'Xeneon Edge', createdUtc: '2026-11-01T12:00:00Z', on: true }]);

  render(<GlanceLinks api={api} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Turn off Xeneon Edge' }));

  const confirm = screen.getByRole('alertdialog', { name: 'Turn off “Xeneon Edge”?' });
  expect(within(confirm).getByText(/This can’t be undone/)).toBeTruthy();
  fireEvent.click(within(confirm).getByRole('button', { name: 'Keep it on' }));
  expect(api.turnOff).not.toHaveBeenCalled();
  expect(within(screen.getByRole('row', { name: /Xeneon Edge/ })).getByText('On')).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Turn off Xeneon Edge' }));
  fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Turn off' }));

  const row = screen.getByRole('row', { name: /Xeneon Edge/ });
  expect(await within(row).findByText('Off')).toBeTruthy();
  expect(api.turnOff).toHaveBeenCalledWith('edge');
  expect(within(row).queryByRole('button', { name: /Turn off/ })).toBeNull();
  expect(within(row).getByText('Can’t be undone')).toBeTruthy();
  // Its Turn off button is gone, so focus lands on New Glance link rather than the top of the page.
  expect(document.activeElement).toBe(screen.getByRole('button', { name: 'New Glance link' }));
});

test('a refused link shows why in the dialog and shows no link', async () => {
  const api = fakeApi();
  api.create = vi.fn(async () => {
    throw new Error('Name the device this link is for.');
  });

  render(<GlanceLinks api={api} />);
  await makeLink('x');

  const dialog = screen.getByRole('dialog', { name: 'New Glance link' });
  expect((await within(dialog).findByRole('alert')).textContent).toContain('Name the device this link is for.');
  expect(screen.queryByRole('dialog', { name: 'Copy this link now' })).toBeNull();
});
