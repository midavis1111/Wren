import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { App } from './App';
import { areas as realAreas, type Area } from './registry';
import { LAST_TOOL_KEY } from './lastTool';
import { formatClock } from './time';

type Answer = (url: string, init?: RequestInit) => Response | Promise<Response>;

/** Stubs fetch: health answers ok unless `health` says otherwise. */
function stubServer({ health = () => Response.json({ status: 'ok' }) }: { health?: Answer } = {}) {
  const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
    if (url === '/api/health') return health(url, init);
    return new Response(null, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function setWindowHeight(height: number) {
  Object.defineProperty(window, 'innerHeight', { value: height, configurable: true });
}

/** The real registry with one more tool built (added if the area doesn't list it), for tests that need a second built tool. */
function withBuilt(areaId: Area['id'], toolId: string, name: string): Area[] {
  return realAreas.map((area) => {
    if (area.id !== areaId) return area;
    const listed = area.tools.some((tool) => tool.id === toolId);
    const tools = listed
      ? area.tools.map((tool) => (tool.id === toolId ? { ...tool, built: true } : tool))
      : [...area.tools, { id: toolId, name, built: true }];
    return { ...area, tools };
  });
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
  expect(screen.getByRole('heading', { level: 1, name: 'JSON' })).toBeTruthy();
});

test('areas with nothing built show dimmed in the navigation and cannot be clicked', () => {
  stubServer();
  openAt('/utilities/json');

  render(<App />);

  const areas = screen.getByRole('navigation', { name: 'Areas' });
  for (const name of ['Payments', 'Work']) {
    const item = within(areas).getByRole('button', { name });
    expect((item as HTMLButtonElement).disabled).toBe(true);
    expect(item.getAttribute('title')).toBe('Nothing built yet');
    expect(within(areas).queryByRole('link', { name })).toBeNull();
  }
});

for (const [layout, height] of [
  ['normal', 1000],
  ['strip', 720],
] as const) {
  test(`${layout} layout: Ops is built, so it is a link to its board from every area, Settings included, never dimmed`, () => {
    stubServer();
    setWindowHeight(height);
    for (const path of ['/utilities/json', '/settings']) {
      openAt(path);
      const { unmount } = render(<App />);
      const areas = screen.getByRole('navigation', { name: 'Areas' });
      expect(within(areas).getByRole('link', { name: 'Ops' }).getAttribute('href')).toBe('/ops');
      expect(within(areas).queryByRole('button', { name: 'Ops' })).toBeNull();
      unmount();
    }
  });
}

test('below about 760px tall the strip layout shows a rail with the areas and no top bar', () => {
  stubServer();
  setWindowHeight(720);
  openAt('/utilities/json');

  render(<App />);

  const rail = screen.getByRole('navigation', { name: 'Areas' });
  expect(rail.closest('[data-layout]')?.getAttribute('data-layout')).toBe('strip');
  expect(within(rail).getByRole('link', { name: 'Utilities' })).toBeTruthy();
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
  fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'json' } });
  const options = within(dialog).getAllByRole('option');
  expect(options.map((option) => option.textContent)).toEqual(['JSONUtilities']);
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
  const registry = withBuilt('utilities', 'jwt', 'JWT decoder');
  openAt('/utilities/jwt');
  const first = render(<App registry={registry} />);
  expect(localStorage.getItem(LAST_TOOL_KEY)).toBe('/utilities/jwt');
  first.unmount();

  openAt('/');
  render(<App registry={registry} />);

  expect(window.location.pathname).toBe('/utilities/jwt');
  expect(await screen.findByRole('heading', { level: 1, name: 'JWT decoder' })).toBeTruthy();
});

for (const path of ['/payments', '/payments/transactions', '/work', '/work/specs', '/utilities/jwt', '/utilities/json/extra', '/nowhere']) {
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
  localStorage.setItem(LAST_TOOL_KEY, '/utilities/jwt');
  openAt('/payments');

  render(<App registry={withBuilt('utilities', 'jwt', 'JWT decoder')} />);

  expect(window.location.pathname).toBe('/utilities/jwt');
});

test('a remembered tool that no longer exists (the old Settings page) lands on the default tool', () => {
  stubServer();
  localStorage.setItem(LAST_TOOL_KEY, '/settings/glance-links');
  openAt('/');

  render(<App />);

  expect(window.location.pathname).toBe('/utilities/json');
});

test('an unbuilt Ops section address is /ops, shown in the shell', () => {
  stubServer();
  openAt('/ops/aws-pipelines');

  render(<App />);

  expect(window.location.pathname).toBe('/ops');
  const areas = screen.getByRole('navigation', { name: 'Areas' });
  expect(within(areas).getByRole('link', { name: 'Ops' }).getAttribute('aria-current')).toBe('page');
});

for (const path of ['/settings/nope', '/settings/glance-links', '/settings/accounts/extra']) {
  test(`${path} has no page of its own in Settings, so it goes to the Settings page`, () => {
    stubServer();
    openAt(path);

    render(<App />);

    expect(window.location.pathname).toBe('/settings');
  });
}

/** The real registry with Settings' tools taken away, as before Settings was built. */
function withoutSettings(): Area[] {
  return realAreas.map((area) => (area.id === 'settings' ? { ...area, tools: [] } : area));
}

for (const [layout, height] of [
  ['normal', 1000],
  ['strip', 720],
] as const) {
  test(`on the ${layout} layout, no Settings button shows while Settings has no built tools`, () => {
    stubServer();
    setWindowHeight(height);
    openAt('/utilities/json');

    render(<App registry={withoutSettings()} />);

    expect(screen.queryByRole('link', { name: 'Settings' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Settings' })).toBeNull();
  });

  test(`on the ${layout} layout, the Settings button goes to the Settings page, current there`, () => {
    stubServer();
    setWindowHeight(height);
    openAt('/settings');

    render(<App />);

    expect(window.location.pathname).toBe('/settings');
    const settings = screen.getByRole('link', { name: 'Settings' });
    expect(settings.getAttribute('href')).toBe('/settings');
    expect(settings.getAttribute('aria-current')).toBe('page');
  });

  test(`on the ${layout} layout, a Settings tool address opens the Settings page, Settings current`, () => {
    stubServer();
    setWindowHeight(height);
    openAt('/settings/watched-repos');

    render(<App />);

    expect(window.location.pathname).toBe('/settings/watched-repos');
    expect(screen.getByRole('link', { name: 'Settings' }).getAttribute('aria-current')).toBe('page');
  });

  test(`on the ${layout} layout, Settings draws its own page: no tool list, pills or shell header`, () => {
    stubServer();
    setWindowHeight(height);
    openAt('/settings');

    const { container } = render(<App />);

    expect(screen.queryByRole('navigation', { name: 'Settings tools' })).toBeNull();
    expect(screen.queryByRole('navigation', { name: 'Sections' })).toBeNull();
    expect(container.querySelector('.page-header, .strip-header')).toBeNull();
  });
}

test('on the normal layout, the Settings button is an icon elsewhere and shows its name in Settings', () => {
  stubServer();
  openAt('/utilities/json');
  const first = render(<App />);
  expect(screen.getByRole('link', { name: 'Settings' }).textContent).toBe('');
  first.unmount();

  openAt('/settings');
  render(<App />);
  expect(screen.getByRole('link', { name: 'Settings' }).textContent).toBe('Settings');
});

test('Jump to a tool finds Settings’ sections', () => {
  stubServer();
  openAt('/utilities/json');

  render(<App />);
  fireEvent.click(screen.getByRole('button', { name: /Jump to a tool/ }));

  const results = screen.getByRole('listbox', { name: 'Tools' });
  expect(within(results).getByRole('option', { name: /Accounts/ })).toBeTruthy();
  expect(within(results).getByRole('option', { name: /Watched repos/ })).toBeTruthy();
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
    openAt('/ops');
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
  openAt('/ops');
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

/** The alert's text as a screen reader gets it: anything aria-hidden is left out. */
function spokenText(element: HTMLElement) {
  const copy = element.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('[aria-hidden="true"]').forEach((hidden) => hidden.remove());
  return copy.textContent;
}

for (const [layout, height, path] of [
  ['normal banner', 1000, '/utilities/json'],
  ['strip banner', 720, '/utilities/json'],
  ['strip panel', 720, '/ops'],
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

test('opening /ops with no hash shows the shell with Ops current, the session board, and the page title and icon', () => {
  document.title = 'Wren';
  const icon = document.createElement('link');
  icon.rel = 'icon';
  icon.href = '/icon.svg';
  document.head.append(icon);
  stubServer();
  openAt('/ops');

  render(<App />);

  expect(window.location.pathname).toBe('/ops');
  const areas = screen.getByRole('navigation', { name: 'Areas' });
  expect(within(areas).getByRole('link', { name: 'Ops' }).getAttribute('aria-current')).toBe('page');
  expect(within(screen.getByRole('main')).getByText('Connecting to the session board…')).toBeTruthy();
  // No sections built: no pill row, so the content starts right under the top bar.
  expect(screen.queryByRole('navigation', { name: 'Sections' })).toBeNull();
  expect(document.querySelector('.section-bar')).toBeNull();
  expect(document.title).toBe('Wren');
  expect(document.querySelector('link[rel="icon"]')).toBeTruthy();
  icon.remove();
});

/** A stand-in for the board stream: the test sends boards to every open EventSource. */
class FakeEventSource {
  static open: FakeEventSource[] = [];
  private listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();

  constructor(public url: string) {
    FakeEventSource.open.push(this);
  }

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  close() {
    FakeEventSource.open = FakeEventSource.open.filter((source) => source !== this);
  }

  static send(board: object) {
    for (const source of FakeEventSource.open)
      for (const listener of source.listeners.get('board') ?? []) listener(new MessageEvent('board', { data: JSON.stringify(board) }));
  }
}

function streamBoard(board: object) {
  act(() => FakeEventSource.send({ failures: [], source: { status: 'ok', since: null }, ...board }));
}

const liveSession = (id: string, state: string) => ({
  id,
  branch: 'main',
  issue: null,
  state,
  stateSince: new Date().toISOString(),
  lastEventAt: new Date().toISOString(),
  lastKnown: false,
  lastPrompt: null,
  lastMessage: null,
  request: null,
  tasks: null,
  subagents: 0,
});

for (const [layout, height] of [
  ['normal', 1000],
  ['strip', 720],
] as const) {
  test(`${layout} layout: the Ops tab shows how many Asks are open, as a bare number, and links to Ops from another area`, () => {
    FakeEventSource.open = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    stubServer();
    setWindowHeight(height);
    openAt('/utilities/json');
    render(<App />);
    const areas = screen.getByRole('navigation', { name: 'Areas' });
    expect(within(areas).getByRole('link', { name: 'Ops' })).toBeTruthy();

    const openAsk = (id: string, sessionId: string, state = 'open') => ({
      id,
      sessionId,
      branch: 'main',
      kind: 'question',
      tool: null,
      text: 'Commit it?',
      buttons: state === 'open' ? ['commit'] : [],
      openedAt: new Date().toISOString(),
      state,
      prompt: null,
      message: null,
    });
    // Two open Asks count; a timed-out question and a waiting session with no Ask don't.
    streamBoard({
      repos: [
        { repo: 'a/b', sessions: [liveSession('1', 'needsYou'), liveSession('2', 'yourTurn'), liveSession('3', 'working')], asks: [openAsk('x', '1'), openAsk('y', '2', 'timedOut')] },
        { repo: 'c/d', sessions: [liveSession('5', 'yourTurn'), liveSession('6', 'needsYou')], asks: [openAsk('z', '5')] },
      ],
    });

    const ops = within(areas).getByRole('link', { name: 'Ops 2' });
    expect(ops.getAttribute('href')).toBe('/ops');

    streamBoard({ repos: [{ repo: 'a/b', sessions: [liveSession('1', 'needsYou'), liveSession('4', 'ended')], asks: [] }] });

    expect(areas.querySelector('.waiting-count')).toBeNull();
    expect(within(areas).getByRole('link', { name: 'Ops' }).getAttribute('href')).toBe('/ops');
  });

  test(`${layout} layout: a failure pop-up shows in any area, links to its session on Ops, and dismissing it tells the server`, () => {
    FakeEventSource.open = [];
    vi.stubGlobal('EventSource', FakeEventSource);
    const fetchMock = stubServer();
    setWindowHeight(height);
    openAt('/utilities/json');
    render(<App />);

    streamBoard({
      repos: [],
      failures: [{ sessionId: 'abc12345-6789', repo: 'midavis1111/Wren', branch: 'ops', error: 'rate_limit', message: 'API Error: Rate limit', at: new Date().toISOString() }],
    });

    const popup = screen.getByRole('alert');
    expect(popup.textContent).toContain('Session failed in midavis1111/Wren');
    expect(popup.textContent).toContain('session abc12345');
    expect(within(popup).getByRole('link').getAttribute('href')).toBe('/ops#session-abc12345-6789');

    fireEvent.click(within(popup).getByRole('button', { name: 'Dismiss the failure in midavis1111/Wren' }));

    const dismiss = fetchMock.mock.calls.find(([url]) => url === '/api/ops/failures/dismiss');
    expect(dismiss?.[1]?.method).toBe('POST');
    expect(JSON.parse(String(dismiss?.[1]?.body))).toEqual({ sessionId: 'abc12345-6789' });

    // Gone when the server's next board (in every window) no longer has it.
    streamBoard({ repos: [], failures: [] });
    expect(screen.queryByRole('alert')).toBeNull();
  });
}
