/** Where the last tool used is remembered, in this browser only. */
export const LAST_TOOL_KEY = 'wren:last-tool';

// Storage can be missing or blocked (a private window, cleared site data); Wren then lands on JSON.
export function readLastTool(): string | null {
  try {
    return localStorage.getItem(LAST_TOOL_KEY);
  } catch {
    return null;
  }
}

export function rememberLastTool(href: string): void {
  try {
    localStorage.setItem(LAST_TOOL_KEY, href);
  } catch {
    // Nothing to do: landing falls back to JSON.
  }
}
