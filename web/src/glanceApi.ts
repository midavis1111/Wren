/** A Glance link as Settings lists it. The key is never part of it. */
export interface GlanceLink {
  id: string;
  deviceName: string;
  /** ISO 8601, UTC. */
  createdUtc: string;
  on: boolean;
}

/** A link just made: the only time the full link, key included, comes back. */
export interface CreatedGlanceLink extends GlanceLink {
  link: string;
}

/** The Settings API for Glance links. */
export interface GlanceApi {
  list(): Promise<GlanceLink[]>;
  create(deviceName: string): Promise<CreatedGlanceLink>;
  turnOff(id: string): Promise<GlanceLink>;
}

const base = '/api/settings/glance-links';

// Same-origin fetches carry Sec-Fetch-Site: same-origin (and Origin on POSTs), which the server requires here.
async function call<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...init, headers: { 'Content-Type': 'application/json', ...init?.headers } });
  if (!response.ok) {
    const body = (await response.json().catch(() => null)) as { error?: string } | null;
    throw new Error(body?.error ?? `Wren answered ${response.status}.`);
  }
  return (await response.json()) as T;
}

export const glanceApi: GlanceApi = {
  list: () => call<GlanceLink[]>(base),
  create: (deviceName) => call<CreatedGlanceLink>(base, { method: 'POST', body: JSON.stringify({ deviceName }) }),
  turnOff: (id) => call<GlanceLink>(`${base}/${encodeURIComponent(id)}/turn-off`, { method: 'POST' }),
};
