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
 * Show the diff on the open card (#47), by session id only: the page never names a folder. Wren reads the folder the
 * session's own hook events report from, with git that only reads. Both are same-origin only.
 *   GET /api/ops/diff?session=<id>         → 200 DiffFiles: against HEAD plus untracked, sorted by path, at most 1,500
 *                                            (tooBig past that); status noDiff when the folder isn't a git work tree.
 *                                            404: a session Wren doesn't know. 503: git couldn't answer.
 *   GET /api/ops/diff/file?session=<id>&path=<a path from that list>
 *                                          → 200 DiffLines: from its first hunk on, at most 1,500 (tooBig past that);
 *                                            404: a path not in the list as it is now. 503: git couldn't answer.
 * A simulated session (test mode) gets the simulated diff.
 *
 * Walks from Workbench (#49): each repo row on the board stream also carries `walks` (WalkView), the newest event per
 * issue and phase, by issue then phase. A signed-off walk leaves the board 10 minutes after its `at`. Not for pages:
 * Workbench posts to POST /api/ops/events, with no Origin and no Sec-Fetch-Site (ADR 0002), as the session hook does:
 *   {source: 'workbench', kind: 'walk', repo: 'owner/name', issue: 49, phase: 'Edge layout' (or a number), round: 1,
 *    stage: WalkStage, counts: {pass, fix, fail, decide}, decisions: string[], shots: {done, of}, at: ISO 8601}
 * counts, decisions and shots may be left out (0s and none); anything else missing or off is 400 and marks the
 * Sessions source broken. An event older than the walk's last (by `at`) is ignored: 204, and the board doesn't change.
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
  /**
   * An AskUserQuestion's first question's option labels, in order (#52): shown as text, never buttons. Its `text` is
   * that question's header and question (a line break between), and its `buttons` are empty: it is answered in the
   * session. Null on any other ask.
   */
  options: string[] | null;
  /** An AskUserQuestion's other questions, in words ("+1 more question"); null with one, and on any other ask. */
  more: string | null;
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

/** One changed file in a session's diff. */
export interface DiffFile {
  /** From the top of the work tree, with forward slashes. */
  path: string;
  added: number;
  removed: number;
  /** A new file git isn't tracking yet. */
  untracked: boolean;
  /** No lines to show; its counts are 0. */
  binary: boolean;
  /** An untracked file past 8 MB: not counted (its counts are 0), and its lines are cut. */
  tooBig?: boolean;
}

/** A session's changed files. */
export interface DiffFiles {
  /** noDiff: its folder isn't a git work tree, or no hook event said where it works. */
  status: 'ok' | 'noDiff';
  files: DiffFile[];
  /** More than 1,500 files: the rest aren't listed. */
  tooBig: boolean;
}

/** One file's changed lines, each as git writes it: "@@" hunk header, "+" added, "-" removed, " " unchanged. */
export interface DiffLines {
  path: string;
  lines: string[];
  /** More than 1,500 lines: the rest aren't sent. */
  tooBig: boolean;
  binary: boolean;
}

/** Where a page reads a session's diff. */
export const diffUrl = (sessionId: string) => `/api/ops/diff?session=${encodeURIComponent(sessionId)}`;

/** Where a page reads one file of it. */
export const diffFileUrl = (sessionId: string, path: string) =>
  `/api/ops/diff/file?session=${encodeURIComponent(sessionId)}&path=${encodeURIComponent(path)}`;

/** A session's changed files; null when they couldn't be read. Never throws. */
export async function readDiff(sessionId: string): Promise<DiffFiles | null> {
  try {
    const response = await fetch(diffUrl(sessionId));
    return response.ok ? ((await response.json()) as DiffFiles) : null;
  } catch {
    return null;
  }
}

/** One file's lines; 'gone' when it is no longer in the session's list, null when they couldn't be read. Never throws. */
export async function readDiffFile(sessionId: string, path: string): Promise<DiffLines | 'gone' | null> {
  try {
    const response = await fetch(diffFileUrl(sessionId, path));
    if (response.status === 404) return 'gone';
    return response.ok ? ((await response.json()) as DiffLines) : null;
  } catch {
    return null;
  }
}

/**
 * A session's glance (#70), by session id only: the page never names a path. Wren reads the end of the transcript the
 * session's own hook events named, only when it is a .jsonl inside Claude Code's projects folder (ADR 0004).
 *   GET /api/ops/glance?session=<id>       → 200 GlanceFeed; 404: a session Wren doesn't know.
 * A simulated session (test mode) gets the sample turn.
 */
export interface GlanceFeed {
  /** unreadable: the transcript couldn't be read. Never an empty feed in its place. */
  status: 'ok' | 'unreadable';
  /** The current turn's rows, oldest first, at most 100. */
  items: GlanceItem[];
  /** Earlier rows of the turn weren't read: "Earlier rows not shown". */
  earlierCut: boolean;
  /**
   * How long the tool still running usually takes, in seconds (#72): the median of the same command's earlier runs in
   * the transcript. Null when no tool is running, and with fewer than 3 earlier runs (D1): no "usually" then.
   */
  usualSeconds: number | null;
  /**
   * How long with no new rows, in seconds, while a tool runs (and is past its usual time, when it has one), before the
   * glance shows the session stuck: 600 unless a Wren setting says otherwise.
   */
  quietSeconds: number;
  /** The prompt that opened the turn, for the header (walk item 11), even when its rows were cut; null when unknown. */
  opening: GlanceItem | null;
}

/** One row of the feed. A tool's result is never sent. */
export interface GlanceItem {
  kind: 'prompt' | 'narration' | 'tool' | 'reply';
  /** A prompt's, narration's or reply's words; null on a tool row and on a quiet prompt. */
  text: string | null;
  /** A prompt from another session, a background task or the desktop app: shown as such, never raw. */
  quiet: boolean;
  /** A tool row's tool, as Claude Code names it (Bash, Read, Grep, mcp__…); null on other rows. */
  tool: string | null;
  /** A tool row's description, first line, relative path, pattern or address; null when it has none. */
  label: string | null;
  /** When the transcript line it came from was written (ISO); null when it says no time. */
  at: string | null;
  /** A tool row whose result is in; false while the tool runs, and on other rows. */
  done: boolean;
}

/** Where a page reads a session's glance. */
export const glanceUrl = (sessionId: string) => `/api/ops/glance?session=${encodeURIComponent(sessionId)}`;

/** A session's glance feed; 'gone' for a session Wren doesn't know, null when Wren couldn't be reached. Never throws. */
export async function readGlance(sessionId: string): Promise<GlanceFeed | 'gone' | null> {
  try {
    const response = await fetch(glanceUrl(sessionId));
    if (response.status === 404) return 'gone';
    return response.ok ? ((await response.json()) as GlanceFeed) : null;
  } catch {
    return null;
  }
}

/** Where a walk stands: Workbench taking shots, Design reviewing, Mike deciding, Code fixing, or signed off. */
export type WalkStage = 'walking' | 'review' | 'decide' | 'fixing' | 'signed-off';

/** One walk from Workbench, under its repo on the board stream (#49). */
export interface WalkView {
  issue: number;
  phase: string;
  /** From 1. */
  round: number;
  stage: WalkStage;
  /** How the round's shots stand after Design's review; all 0 until then. */
  counts: { pass: number; fix: number; fail: number; decide: number };
  /** What Mike is asked to decide; empty when nothing. */
  decisions: string[];
  /** How far the round's shots have got. */
  shots: { done: number; of: number };
  /** When Workbench sent it, ISO 8601. */
  at: string;
}
