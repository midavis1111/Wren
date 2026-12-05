/**
 * The Ops API contract (#42): Asks on the board stream, and how a page answers one.
 *
 *   GET  /api/ops/board                 → Server-Sent Events (see sessionBoard.ts); each repo row carries `asks`,
 *                                          its open Asks, oldest first.
 *   POST /api/ops/asks/answer {id, key} → 204: the first answer, sent to the waiting session;
 *                                          400: a key Wren doesn't know, or one that doesn't fit the Ask;
 *                                          409 {state}: the Ask isn't open (answered, released, timedOut, letGo,
 *                                          or unknown for an id Wren has never held or has forgotten).
 *                                          Same-origin only, like every data API.
 *
 * Not for pages (ADR 0003): the session hook posts a PermissionRequest to POST /api/ops/asks, with no Origin and no
 * Sec-Fetch-Site, and waits there. Wren answers {decision: 'allow' | 'deny' | null}; the hook turns that into Claude
 * Code's own fixed output.
 */

/** Where a page answers an Ask. */
export const ANSWER_ASK = '/api/ops/asks/answer';

/** What kind of thing a session is waiting on Mike for: a tool it wants to run. */
export type AskKind = 'permission';

/**
 * Where an Ask stands. Open until Mike answers it, it is released (answered in the session), it times out after 10
 * minutes, or it is let go (no Wren page was open to show it).
 */
export type AskState = 'open' | 'answered' | 'released' | 'timedOut' | 'letGo';

/** A button an Ask can be answered with. The server maps each key to what reaches Claude. */
export type AskKey = 'allow' | 'deny';

/** One thing a session is waiting on Mike for, as the board stream carries it. */
export interface AskView {
  /** Made by the server; what an answer names. */
  id: string;
  sessionId: string;
  /** The session's branch; empty on a detached HEAD. */
  branch: string;
  kind: AskKind;
  /** The tool it wants to run, on a permission ask. */
  tool: string | null;
  /** The tool's command, file or address, else its whole input as JSON: never shortened. */
  text: string;
  /** Its buttons, in order. */
  buttons: AskKey[];
  /** ISO 8601. */
  openedAt: string;
  state: AskState;
}

/** What became of an answer. */
export type AnswerResult =
  | { ok: true }
  /** Someone or something got there first: the Ask is in this state. */
  | { ok: false; refused: AskState | 'unknown' }
  /** Wren couldn't be reached, or answered something else: the answer may be tried again. */
  | { ok: false; failed: true };

/** The words on each button. */
export const ASK_BUTTON_LABELS: Record<AskKey, string> = { allow: 'Allow', deny: 'Deny' };

/** Answers one Ask with one of its buttons. Never throws. */
export async function answerAsk(id: string, key: AskKey): Promise<AnswerResult> {
  try {
    const response = await fetch(ANSWER_ASK, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ id, key }),
    });
    if (response.ok) return { ok: true };
    if (response.status === 409) {
      const body = (await response.json().catch(() => null)) as { state?: AskState | 'unknown' } | null;
      return { ok: false, refused: body?.state ?? 'unknown' };
    }
    return { ok: false, failed: true };
  } catch {
    return { ok: false, failed: true };
  }
}

/** Why a card can no longer be answered, in a few words. */
export function refusedWords(state: AskState | 'unknown'): string {
  switch (state) {
    case 'answered':
      return 'Already answered.';
    case 'released':
      return 'Answered in the session.';
    case 'timedOut':
      return 'Timed out. Answer in the session.';
    case 'letGo':
    case 'open':
    case 'unknown':
      return 'No longer held. Answer in the session.';
  }
}
