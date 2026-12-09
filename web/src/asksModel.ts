import type { AskView } from './opsApi';
import type { Board } from './sessionBoard';

/**
 * The rules for stacks, the pop-up and the open card (#46, boards 5 and 6): which Ask is on top, what each one is
 * called and how many wait. What else moves in its repo is its column's own run lines (`runLines` in edgeModel).
 */

/** How a card is headed, and in what color: amber for a permission, a merge or a push, white for any other question. */
export interface AskLabel {
  words: 'Needs you' | 'Wants to merge' | 'Wants to push' | 'Your turn';
  tone: 'amber' | 'white';
}

/** A repo's Asks as a stack: its open Asks oldest first, so nothing waits forever behind newer ones; then its timed-out questions. */
export function stackOf(asks: AskView[]): AskView[] {
  const byAge = (a: AskView, b: AskView) => Date.parse(a.openedAt) - Date.parse(b.openedAt);
  return [...asks.filter((ask) => ask.state === 'open').sort(byAge), ...asks.filter((ask) => ask.state !== 'open').sort(byAge)];
}

/**
 * The open Ask after this one on its stack, round to the top when it is the last; null when no other is open. An Ask
 * no longer on the stack gets the stack's top.
 */
export function nextOnStack(asks: AskView[], id: string): AskView | null {
  const open = stackOf(asks).filter((ask) => ask.state === 'open');
  const at = open.findIndex((ask) => ask.id === id);
  if (at === -1) return open[0] ?? null;
  return open.length > 1 ? open[(at + 1) % open.length] : null;
}

/** The label is read from the Ask's buttons: a merge or push question is named for it, in amber. */
export function askLabel(ask: AskView): AskLabel {
  if (ask.kind === 'permission') return { words: 'Needs you', tone: 'amber' };
  if (ask.buttons.includes('merge')) return { words: 'Wants to merge', tone: 'amber' };
  if (ask.buttons.includes('push')) return { words: 'Wants to push', tone: 'amber' };
  return { words: 'Your turn', tone: 'white' };
}

// The tools whose ask is a command to run; any other tool is used.
const COMMAND_TOOLS = new Set(['Bash', 'PowerShell']);

/** What a tool ask wants, one name on every surface (item 7): "Wants to run Bash", "Wants to use Edit". */
export function toolWords(tool: string | null): string {
  if (!tool) return 'Wants to use a tool';
  return `Wants to ${COMMAND_TOOLS.has(tool) ? 'run' : 'use'} ${tool}`;
}

/** The tool Claude asks Mike a question with: its ask is answered in the session, never from Ops (#52). */
export const USER_QUESTION_TOOL = 'AskUserQuestion';

/** Whether an Ask is Claude's AskUserQuestion: shown as a question, with no buttons. */
export function isUserQuestion(ask: AskView): boolean {
  return ask.kind === 'permission' && ask.tool === USER_QUESTION_TOOL;
}

/**
 * The pop-up's and open card's title: what the tool wants, else Re: the session's prompt, else its branch. An
 * AskUserQuestion is titled as a question is, its own words being below the title.
 */
export function askTitle(ask: AskView): string {
  if (isUserQuestion(ask)) return ask.prompt !== null ? `Re: ${ask.prompt}` : 'Claude has a question';
  if (ask.kind === 'permission') return toolWords(ask.tool);
  if (ask.prompt !== null) return `Re: ${ask.prompt}`;
  return ask.branch || 'detached';
}

/** The rail badge: open Asks across every repo. A timed-out question can't be answered here, so it doesn't count. */
export function openAskCount(board: Board | null): number {
  return board?.repos.reduce((sum, row) => sum + (row.asks ?? []).filter((ask) => ask.state === 'open').length, 0) ?? 0;
}
