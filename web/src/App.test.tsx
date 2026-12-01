import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { App } from './App';
import { LAST_TOOL_KEY } from './lastTool';
import { formatClock } from './time';

type Answer = (url: string, init?: RequestInit) => Response | Promise<Response>;

/** Stubs fetch: health answers ok unless `health` says otherwise; Ops unlocks only the given key. */
function stubServer({ health = () => Response.json({ status: 'ok' }), opsKey }: { health?: Answer; opsKey?: string } = {}) {
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    if (url === '/api/health') return health(url, init);
    if (url === '/api/ops') {
      const key = new Headers(init?.headers).get('X-Glance-Key');
      return key && key === opsKey ? Response.json({ title: 'Ops', message: 'Unlocked.' }) : new Response(null, { status: 401 });
    }
    if (url.startsWith('/api/settings/glance-links')) return Response.json([]);
    return new Response(null, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function setWindowHeight(height: number) {
  Object.defineProperty(window, 'innerHeight', { value: height, configurable: true });
}

function openAt(path: string) {
  window.history.replaceState(null, '', path);
}

beforeEach(() => {
  localStorage.clear();
  setWindowHeight(1000);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
  openAt('/');
});

test('the normal layout has the areas on a top bar and the area tool list on the side', async () => {
  stubServer();
  openAt('/utilities/json');

  render(<App />);

  const areas = screen.getByRole('navigation', { name: 'Areas' });
  expect(within(areas).getByRole('link', { name: 'Utilities' }).getAttribute('aria-current')).toBe('page');
  const tools = screen.getByRole('navigation', { name: 'Utilities tools' });
  expect(within(tools).getByRole('link', { name: 'JSON' }).getAttribute('href')).toBe('/utilities/json');
  expect(within(tools).queryByRole('link', { name: 'JWT decoder' })).toBeNull();
  expect(screen.getByRole('button', { name: /Jump to a tool/ })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Settings' }).getAttribute('href')).toBe('/settings/glance-links');
  expect(screen.getByRole('heading', { level: 1, name: 'JSON' })).toBeTruthy();
});

test('areas with nothing built show dimmed in the navigation and cannot be clicked', () => {
  stubServer();
  openAt('/utilities/json');

  render(<App />);

  const areas = screen.getByRole('navigation', { name: 'Areas' });
  for (const name of ['Ops', 'Payments', 'Work']) {
    const item = within(areas).getByRole('button', { name });
    expect((item as HTMLButtonElement).disabled).toBe(true);
    expect(item.getAttribute('title')).toBe('Nothing built yet');
    expect(within(areas).queryByRole('link', { name })).toBeNull();
  }
});

test('below about 760px tall the strip layout shows a rail with the areas and no top bar', () => {
  stubServer();
  setWindowHeight(720);
  openAt('/utilities/json');

  render(<App />);

  const rail = screen.getByRole('navigation', { name: 'Areas' });
  expect(rail.closest('[data-layout]')?.getAttribute('data-layout')).toBe('strip');
  expect(within(rail).getByRole('link', { name: 'Utilities' })).toBeTruthy();
  expect(within(rail).getByRole('link', { name: 'Settings' })).toBeTruthy();
  expect(screen.queryByRole('button', { name: /Jump to a tool/ })).toBeNull();
  expect(screen.queryByRole('navigation', { name: 'Utilities tools' })).toBeNull();
});

test('the layout switches when the window height crosses the line', () => {
  stubServer();
  openAt('/utilities/json');
  const { container } = render(<App />);
  expect(container.querySelector('[data-layout]')?.getAttribute('data-layout')).toBe('normal');

  act(() => {
    setWindowHeight(720);
    window.dispatchEvent(new Event('resize'));
  });

  expect(container.querySelector('[data-layout]')?.getAttribute('data-layout')).toBe('strip');
});

test('Ctrl K opens Jump to a tool on the normal layout, which finds built tools by name', () => {
  stubServer();
  openAt('/utilities/json');
  render(<App />);

  fireEvent.keyDown(window, { key: 'k', ctrlKey: true });

  const dialog = screen.getByRole('dialog', { name: 'Jump to a tool' });
  fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'glance' } });
  const options = within(dialog).getAllByRole('option');
  expect(options.map((option) => option.textContent)).toEqual(['Glance linksSettings']);
  expect(within(dialog).queryByRole('option', { name: /JWT/ })).toBeNull();

  fireEvent.keyDown(within(dialog).getByRole('combobox'), { key: 'Escape' });
  expect(screen.queryByRole('dialog', { name: 'Jump to a tool' })).toBeNull();
});

test('Jump to a tool keeps Tab inside it and gives focus back when it closes', () => {
  stubServer();
  openAt('/utilities/json');
  render(<App />);
  const opener = screen.getByRole('button', { name: /Jump to a tool/ });
  opener.focus();
  fireEvent.click(opener);

  const input = within(screen.getByRole('dialog', { name: 'Jump to a tool' })).getByRole('combobox');
  expect(document.activeElement).toBe(input);
  fireEvent.keyDown(input, { key: 'Tab' });
  expect(document.activeElement).toBe(input);

  fireEvent.keyDown(input, { key: 'Escape' });
  expect(document.activeElement).toBe(opener);
});

test('Ctrl K does nothing on the strip layout', () => {
  stubServer();
  setWindowHeight(720);
  openAt('/utilities/json');
  render(<App />);

  fireEvent.keyDown(window, { key: 'k', ctrlKey: true });

  expect(screen.queryByRole('dialog', { name: 'Jump to a tool' })).toBeNull();
});

test('opening Wren lands on JSON the first time', () => {
  stubServer();
  openAt('/');

  render(<App />);

  expect(window.location.pathname).toBe('/utilities/json');
  expect(screen.getByRole('heading', { level: 1, name: 'JSON' })).toBeTruthy();
});

test('opening Wren lands on the last tool used', async () => {
  stubServer();
  openAt('/settings/glance-links');
  const first = render(<App />);
  expect(localStorage.getItem(LAST_TOOL_KEY)).toBe('/settings/glance-links');
  first.unmount();

  openAt('/');
  render(<App />);

  expect(window.location.pathname).toBe('/settings/glance-links');
  expect(await screen.findByRole('heading', { level: 1, name: 'Glance links' })).toBeTruthy();
});

for (const path of ['/payments', '/payments/transactions', '/work', '/work/specs', '/utilities/jwt', '/utilities/json/extra', '/settings/nope', '/nowhere']) {
  test(`${path} has no page of its own, so it goes to the landing tool`, () => {
    stubServer();
    openAt(path);

    render(<App />);

    expect(window.location.pathname).toBe('/utilities/json');
    expect(screen.getByRole('heading', { level: 1, name: 'JSON' })).toBeTruthy();
    expect(screen.queryByText('Not found')).toBeNull();
    expect(screen.queryByRole('navigation', { name: 'Payments tools' })).toBeNull();
  });
}

test('an address with no page goes to the last tool used, when there is one', () => {
  stubServer();
  localStorage.setItem(LAST_TOOL_KEY, '/settings/glance-links');
  openAt('/payments');

  render(<App />);

  expect(window.location.pathname).toBe('/settings/glance-links');
});

test('an unbuilt Ops section address is /ops, still behind the lock', () => {
  stubServer({ opsKey: 'right-key' });
  openAt('/ops/aws-pipelines#k=wrong-key');

  const { container } = render(<App />);

  expect(window.location.pathname).toBe('/ops');
  expect(window.location.hash).toBe('#k=wrong-key');
  expect(container.textContent).toBe('');
});

test('on the normal layout, an open Settings page marks the Settings button current', () => {
  stubServer();
  openAt('/settings/glance-links');

  render(<App />);

  expect(screen.getByRole('link', { name: 'Settings' }).getAttribute('aria-current')).toBe('page');
});

test('when the server stops answering, the normal layout shows a banner with the exact time it was last heard', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  let up = true;
  stubServer({ health: () => (up ? Response.json({ status: 'ok' }) : Promise.reject(new TypeError('Failed to fetch'))) });
  openAt('/utilities/json');
  render(<App />);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10);
  });
  const lastHeard = formatClock(new Date());

  up = false;
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10_000);
  });

  const banner = screen.getByRole('alert');
  expect(banner.textContent).toContain('Not connected to Wren');
  expect(banner.textContent).toContain(`Showing status from ${lastHeard}`);
  expect(within(banner).getByRole('button', { name: 'Retry now' })).toBeTruthy();

  up = true;
  fireEvent.click(within(banner).getByRole('button', { name: 'Retry now' }));
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10);
  });
  expect(screen.queryByRole('alert')).toBeNull();
});

for (const [layout, height] of [
  ['normal', 1000],
  ['strip', 720],
] as const) {
  test(`on the ${layout} layout, the stale state clears on its own at the next check once the server answers again`, async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    setWindowHeight(height);
    let up = false;
    stubServer({ health: () => (up ? Response.json({ status: 'ok' }) : Promise.reject(new TypeError('Failed to fetch'))) });
    openAt('/settings/glance-links');
    render(<App />);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10);
    });
    expect(screen.getByRole('alert')).toBeTruthy();

    up = true;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000);
    });

    expect(screen.queryByRole('alert')).toBeNull();
  });
}

test('when the server stops answering, the strip dims the board and shows the time large', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  setWindowHeight(720);
  stubServer({ health: () => Promise.reject(new TypeError('Failed to fetch')) });
  openAt('/settings/glance-links');
  const { container } = render(<App />);

  await act(async () => {
    await vi.advanceTimersByTimeAsync(10);
  });

  const panel = screen.getByRole('alert');
  expect(panel.textContent).toContain('Stale since');
  expect(panel.textContent).toContain("Wren’s server isn’t answering");
  expect(container.querySelector('[data-stale="true"]')).toBeTruthy();
});

test('in Utilities, the strip shows only the banner when the server stops: never the dimmed board or the panel', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  setWindowHeight(720);
  stubServer({ health: () => Promise.reject(new TypeError('Failed to fetch')) });
  openAt('/utilities/json');
  const { container } = render(<App />);
  const lastHeard = formatClock(new Date());

  await act(async () => {
    await vi.advanceTimersByTimeAsync(10);
  });

  const banner = screen.getByRole('alert');
  expect(banner.textContent).toContain('Not connected to Wren');
  expect(banner.textContent).toContain(`Showing status from ${lastHeard}`);
  expect(banner.textContent).toContain('Retrying every 10 sec');
  expect(within(banner).getByRole('button', { name: 'Retry now' })).toBeTruthy();
  expect(banner.textContent).not.toContain('Stale since');
  expect(container.querySelector('[data-stale="true"]')).toBeNull();
  expect(container.querySelector('.stale-overlay')).toBeNull();
});

test('Ops without a valid Glance link is a blank dark page: no name, text or icon', async () => {
  const fetchMock = stubServer({ opsKey: 'right-key' });
  openAt('/ops#k=wrong-key');

  const { container } = render(<App />);

  await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/ops', expect.anything()));
  await act(async () => {});
  expect(container.textContent).toBe('');
  expect(container.querySelector('svg, nav, img')).toBeNull();
});

test('a locked Ops page has no name or icon in the tab either', async () => {
  document.title = 'Wren';
  const icon = document.createElement('link');
  icon.rel = 'icon';
  icon.href = '/icon.svg';
  document.head.append(icon);
  stubServer({ opsKey: 'right-key' });
  openAt('/ops#k=wrong-key');

  render(<App />);

  await vi.waitFor(() => expect(document.title).toBe(''));
  expect(document.querySelector('link[rel="icon"]')).toBeNull();
  cleanup();
  expect(document.title).toBe('Wren');
  expect(document.querySelector('link[rel="icon"]')).toBeTruthy();
  document.querySelector('link[rel="icon"]')?.remove();
});

test('an open Ops page locks within one check once its link is turned off', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  let accepted = true;
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) =>
      url === '/api/ops' ? (accepted ? Response.json({ title: 'Ops', message: '' }) : new Response(null, { status: 401 })) : Response.json({ status: 'ok' }),
    ),
  );
  openAt('/ops#k=right-key');
  const { container } = render(<App />);
  await screen.findByRole('navigation', { name: 'Areas' });

  accepted = false;
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10_000);
  });

  expect(container.textContent).toBe('');
  expect(screen.queryByRole('navigation')).toBeNull();
});

/** The alert's text as a screen reader gets it: anything aria-hidden is left out. */
function spokenText(element: HTMLElement) {
  const copy = element.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('[aria-hidden="true"]').forEach((hidden) => hidden.remove());
  return copy.textContent;
}

for (const [layout, height, path] of [
  ['normal banner', 1000, '/utilities/json'],
  ['strip banner', 720, '/utilities/json'],
  ['strip panel', 720, '/settings/glance-links'],
] as const) {
  test(`the ${layout} stale alert says the same thing on every check, so it is announced once`, async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    setWindowHeight(height);
    stubServer({ health: () => Promise.reject(new TypeError('Failed to fetch')) });
    openAt(path);
    render(<App />);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10);
    });
    const alert = screen.getByRole('alert');
    const shownBefore = alert.textContent;
    const spokenBefore = spokenText(alert);

    await act(async () => {
      await vi.advanceTimersByTimeAsync(70_000);
    });

    // The age on screen moved on; what the alert announces did not.
    expect(screen.getByRole('alert').textContent).not.toBe(shownBefore);
    expect(spokenText(screen.getByRole('alert'))).toBe(spokenBefore);
  });
}

test('a health check that never answers counts as the server not answering', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  stubServer({
    health: (_url, init) =>
      new Promise((_resolve, reject) => init?.signal?.addEventListener('abort', () => reject(new DOMException('timed out', 'TimeoutError')))),
  });
  openAt('/utilities/json');
  render(<App />);

  await act(async () => {
    await vi.advanceTimersByTimeAsync(6_000);
  });

  expect(screen.getByRole('alert').textContent).toContain('Not connected to Wren');
});

test('Ctrl K does nothing while another dialog is open, so it cannot take the page away from it', () => {
  stubServer();
  openAt('/utilities/json');
  render(<App />);
  const other = document.createElement('div');
  other.setAttribute('role', 'dialog');
  other.setAttribute('aria-modal', 'true');
  document.body.append(other);

  fireEvent.keyDown(window, { key: 'k', ctrlKey: true });

  expect(screen.queryByRole('dialog', { name: 'Jump to a tool' })).toBeNull();
  other.remove();
});

test('Ops with no key at all asks the API nothing and is blank', () => {
  const fetchMock = stubServer({ opsKey: 'right-key' });
  openAt('/ops');

  const { container } = render(<App />);

  expect(fetchMock).not.toHaveBeenCalledWith('/api/ops', expect.anything());
  expect(container.textContent).toBe('');
});

test('Ops with a valid Glance link shows the shell around an empty Ops area, the key sent only in a header', async () => {
  const fetchMock = stubServer({ opsKey: 'right-key' });
  openAt('/ops#k=right-key');

  render(<App />);

  const areas = await screen.findByRole('navigation', { name: 'Areas' });
  expect(within(areas).getByRole('button', { name: 'Ops' }).getAttribute('aria-current')).toBe('page');
  expect(screen.getByRole('main').textContent).toBe('');
  // No sections built: no pill row, so the content starts right under the top bar.
  expect(screen.queryByRole('navigation', { name: 'Sections' })).toBeNull();
  expect(document.querySelector('.section-bar')).toBeNull();
  for (const [url] of fetchMock.mock.calls) expect(url).not.toContain('right-key');
});
