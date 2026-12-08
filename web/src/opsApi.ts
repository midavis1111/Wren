/**
 * The Ops API contract (#42): Asks on the board stream, and how a page answers one.
 *
 *   GET  /api/ops/board                   → Server-Sent Events (see sessionBoard.ts); each repo row carries `asks`,
 *                                            its open Asks, oldest first, and its timed-out questions (state
 *                                            timedOut, no buttons) until their session's next event. A question
 *                                            carries Claude's whole last message for the open card (#46).
 *
 * A page shows a repo's Asks as a stack (asksModel.ts: oldest open on top), pops a new one up for 8 seconds, and
 * opens one over the board as the open card. All three answer through the same path (OpsAsks.tsx).
 *   POST /api/ops/asks/answer {id, key}   → 204: the first answer, sent to the waiting session;
 *        or {id, reply}                     400: a key Wren doesn't know, one that isn't on the Ask, a reply on a
 *                                            permission Ask, a reply that isn't one line of 1-500 characters after
 *                                            trimming, or both a key and a reply;
 *                                            409 {state}: the Ask isn't open (answered, released, timedOut, letGo,
 *                                            or unknown for an id Wren has never held or has forgotten).
 *                                            Same-origin only, like every data API.
 *
 * Not for pages (ADR 0003): the session hook posts a PermissionRequest or a Stop to POST /api/ops/asks, with no Origin
 * and no Sec-Fetch-Site, and waits there. For a PermissionRequest Wren answers {decision: 'allow' | 'deny' | null};
 * for a Stop, {reply: string | null}: a question key's fixed sentence or Mike's reply. The hook turns that into Claude
 * Code's own fixed output, and puts "Wren (Mike): " in front of a reply itself.
 */

/** Where a page answers an Ask. */
export const ANSWER_ASK = '/api/ops/asks/answer';

/** The longest reply Mike can type on a question card, after trimming. */
export const REPLY_LIMIT = 500;

/** What kind of thing a session is waiting on Mike for: a tool it wants to run, or the question its turn ended on. */
export type AskKind = 'permission' | 'question';

/**
 * Where an Ask stands. Open until Mike answers it, it is released (answered in the session), it times out (after 10
 * minutes for a permission, 2 for a question), or it is let go (no Wren page was open to show it).
 */
export type AskState = 'open' | 'answered' | 'released' | 'timedOut' | 'letGo';

/**
 * A button an Ask can be answered with. Permission: allow, deny. Question, read from its words by the server: commit;
 * merge, notYet; push, notYet; or yes, notYet. The server maps each key to what reaches Claude.
 */
export type AskKey = 'allow' | 'deny' | 'commit' | 'merge' | 'push' | 'yes' | 'notYet';

/** One thing a session is waiting on Mike for, as the board stream carries it. */
export interface AskView {
  /** Made by the server; what an answer names. */
  id: string;
  sessionId: string;
  /** The session's branch; empty on a detached HEAD. */
  branch: string;
  kind: AskKind;
  /** The tool it wants to run, on a permission ask; null on a question. */
  tool: string | null;
  /**
   * A permission ask's command, file or address, else its whole input as JSON: never shortened. A question's last
   * paragraph (with the one before it when the last is one line), newlines kept (clipped at 2000 characters), or the
   * ask from the desktop app's next-step box, on one line.
   */
  text: string;
  /** Its buttons, in order; none once a question has timed out. */
  buttons: AskKey[];
  /** ISO 8601. */
  openedAt: string;
  state: AskState;
  /** The start of the session's last prompt, on one line, at most 120 characters and "…"; null when none was seen. */
  prompt: string | null;
  /**
   * A question's whole last message, for the open card: trimmed, newlines kept, clipped at 2000 characters. Null on a
   * permission ask (its `text` is already whole), and on a question caught from the next-step box with no "?" message.
   */
  message: string | null;
}

/** What became of an answer. */
export type AnswerResult =
  | { ok: true }
  /** Someone or something got there first: the Ask is in this state. */
  | { ok: false; refused: AskState | 'unknown' }
  /** Wren couldn't be reached, or answered something else: the answer may be tried again. */
  | { ok: false; failed: true };

/** The words on each button. */
export const ASK_BUTTON_LABELS: Record<AskKey, string> = {
  allow: 'Allow',
  deny: 'Deny',
  commit: 'Commit it',
  merge: 'Merge',
  push: 'Push',
  yes: 'Yes',
  notYet: 'Not yet',
};

/** Answers one Ask with one of its buttons. Never throws. */
export function answerAsk(id: string, key: AskKey): Promise<AnswerResult> {
  return sendAnswer({ id, key });
}

/** Answers a question with Mike's own words, as typed. Never throws. */
export function replyToAsk(id: string, reply: string): Promise<AnswerResult> {
  return sendAnswer({ id, reply });
}

async function sendAnswer(body: { id: string; key: AskKey } | { id: string; reply: string }): Promise<AnswerResult> {
  try {
    const response = await fetch(ANSWER_ASK, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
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
export function refusedWords(state: AskState | 'unknown' | 'gone'): string {
  switch (state) {
    // Left the board while its card was open: answered in the session, timed out, let go or answered in another
    // window. The page can't tell which, so it says only what is sure.
    case 'gone':
      return 'No longer waiting here.';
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
