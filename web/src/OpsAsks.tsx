import { createContext, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import { Age } from './OpsParts';
import { CrossIcon } from './icons';
import { DiffPane } from './OpsDiff';
import {
  ASK_BUTTON_LABELS,
  REPLY_LIMIT,
  answerAsk,
  refusedWords,
  replyToAsk,
  type AnswerResult,
  type AskKey,
  type AskState,
  type AskView,
  type WalkView,
} from './opsApi';
import { askLabel, askTitle, isUserQuestion, nextOnStack, stackOf, toolWords } from './asksModel';
import { EdgeLine } from './EdgeLine';
import { columnNames, runLines } from './edgeModel';
import type { Board, SessionView } from './sessionBoard';
import type { Layout } from './layout';
import { Glance } from './OpsGlance';
import { NOT_CONNECTED, sessionTitle, type OpsFeeds } from './opsModel';

// How long the line saying a glance's session left the board stays.
const LEFT_LINE_MS = 6000;

// How long a refused card stays after its Ask has left the board, so the words on it are read.
const REFUSED_STAYS_MS = 6_000;

// How long a card must hold still before its buttons work: on a touch screen read from the chair, a tap already on its
// way must never land on a card that has just moved under it (a new ask, the one above it leaving, a column sliding
// over, a notice appearing above it).
export const ARM_MS = 1_000;

/** How long a new Ask pops up before it settles onto its stack. */
export const POPUP_MS = 8_000;

// A question longer than this, or on more than three lines, starts folded to three lines with Show all. A permission
// ask's command is measured instead (item 6): see useFitsThreeLines.
const FOLD_CHARACTERS = 160;
const FOLD_LINES = 3;

/** Whether a question's text starts folded, behind Show all. */
function foldsText(text: string): boolean {
  return text.length > FOLD_CHARACTERS || text.split('\n').length > FOLD_LINES;
}

// An AskUserQuestion's header and question fold to two lines (#52): the header, then the question's first line.
const ASKED_FOLD_CHARACTERS = 100;
const ASKED_FOLD_LINES = 2;

/** Whether an AskUserQuestion's words may not fit their two lines, so a card away from Ops offers Show all. */
function foldsAsked(text: string): boolean {
  return text.length > ASKED_FOLD_CHARACTERS || text.split('\n').length > ASKED_FOLD_LINES;
}

/**
 * Claude's AskUserQuestion (#52): its first question's header and question, folded to two lines unless `open`, its
 * options' labels as plain text (it is answered in the session, never here), and how many more questions it asks.
 */
function AskedQuestion({ ask, open, id }: { ask: AskView; open: boolean; id?: string }) {
  const options = ask.options ?? [];
  return (
    <div className="ops-asked">
      <p id={id} className="ops-asked-text" data-open={open ? 'true' : 'false'}>
        {ask.text}
      </p>
      {options.length > 0 && (
        <ul className="ops-asked-options" aria-label="Options">
          {options.map((label, index) => (
            // Two options can share a label: each keys on its place.
            <li key={index}>{label}</li>
          ))}
        </ul>
      )}
      {ask.more && <p className="ops-asked-more">{ask.more}</p>}
    </div>
  );
}

/** Where an AskUserQuestion's buttons would be: it is answered in the session. */
function AnswerInSession() {
  return <p className="ops-ask-refused">Answer in the session</p>;
}

/** Why an Ask can no longer be answered here: the board's refusal words, or 'gone' when it left the board unseen. */
type Refusal = AskState | 'unknown' | 'gone';

/** What a stack card reaches: opening an Ask over the board, and which repo's Ask has popped up. */
interface AskOverlay {
  open: (ask: AskView, repo: string) => void;
  /** Opens a session's glance (#70) over the whole window, in the open card's place. */
  openGlance: (sessionId: string, repo: string) => void;
  popupRepo: string | null;
  /** How long its cards hold still before they arm. */
  armAfterMs: number;
  /**
   * Moves on each time the pop-up or the open card goes away. The cards that were under it haven't moved, but they
   * were just uncovered, so they arm again from scratch: a tap on its way to the overlay never lands on them.
   */
  uncovered: number;
}

const AskOverlayContext = createContext<AskOverlay | null>(null);

/** The repo whose Ask has popped up, so its column shows amber; null with none, or outside Ops. */
export function usePopupRepo(): string | null {
  return useContext(AskOverlayContext)?.popupRepo ?? null;
}

/** How a session row opens its glance (#70); null outside Ops's overlays. */
export function useOpenGlance(): ((sessionId: string, repo: string) => void) | null {
  return useContext(AskOverlayContext)?.openGlance ?? null;
}

/**
 * What waits on Mike in one repo, at the top of its column (board 5): its Asks as a stack, oldest open on top. Only
 * the top card shows in full; a second shows as a slab behind it, and the header reads "1 of 2". A permission ask is
 * a Needs you card, a question a Your turn card (or Wants to merge / Wants to push). A card whose answer was refused
 * stays a few seconds after its Ask leaves the board, saying why. Tapping the top card opens it over the board.
 */
export function AskStack({ asks, repo, now, armAfterMs: armProp }: { asks: AskView[]; repo: string; now: Date; armAfterMs?: number }) {
  const overlay = useContext(AskOverlayContext);
  const armAfterMs = armProp ?? overlay?.armAfterMs ?? ARM_MS;
  const [refused, setRefused] = useState<Map<string, { ask: AskView; state: Refusal }>>(new Map());

  const onRefused = (ask: AskView, state: Refusal) => {
    setRefused((current) => new Map(current).set(ask.id, { ask, state }));
    window.setTimeout(
      () =>
        setRefused((current) => {
          const next = new Map(current);
          next.delete(ask.id);
          return next;
        }),
      REFUSED_STAYS_MS,
    );
  };

  const onBoard = new Set(asks.map((ask) => ask.id));
  // A refused card was the one on top, tapped: it stays there until its words have been read.
  const gone = [...refused.values()].filter(({ ask }) => !onBoard.has(ask.id)).map(({ ask }) => ask);
  const stack = [...gone, ...stackOf(asks)];
  if (stack.length === 0) return null;
  const top = stack[0];
  return (
    <div className="ops-asks" data-stacked={stack.length > 1 || undefined}>
      <AskCard
        key={top.id}
        ask={top}
        uncovered={overlay?.uncovered ?? 0}
        now={now}
        count={stack.length}
        armAfterMs={armAfterMs}
        refused={refused.get(top.id)?.state ?? null}
        onRefused={onRefused}
        onOpen={overlay ? () => overlay.open(top, repo) : undefined}
      />
      {stack.length > 1 && <div className="ops-ask-slab" aria-hidden="true" />}
    </div>
  );
}

function AskCard({
  ask,
  uncovered,
  now,
  count,
  armAfterMs,
  refused,
  onRefused,
  onOpen,
}: {
  ask: AskView;
  uncovered: number;
  now: Date;
  /** How many cards are on its stack. */
  count: number;
  armAfterMs: number;
  refused: Refusal | null;
  onRefused: (ask: AskView, state: Refusal) => void;
  /** Opens it over the board; none outside Ops. */
  onOpen?: () => void;
}) {
  const [replying, setReplying] = useState(false);
  const [reply, setReply] = useState('');
  // Away from Ops, with no open card to go to, a command that doesn't fit opens in place with Show all.
  const [opened, setOpened] = useState(false);
  const card = useRef<HTMLElement>(null);
  const command = useRef<HTMLPreElement>(null);
  const commandId = useId();
  const answering = useAnswering(ask, armAfterMs, card, (state) => onRefused(ask, state), undefined, `${ask.id}@${uncovered}`);
  const label = askLabel(ask);
  const timedOut = ask.state === 'timedOut';
  const userQuestion = isUserQuestion(ask);
  // Item 6: Allow only beside a command shown whole. Its buttons change when it stops or starts fitting: they arm again.
  const fits = useFitsThreeLines(command, ask.text, answering.rearm);
  const whole = ask.kind !== 'permission' || fits || opened;

  // A card for a new Ask starts fresh.
  useEffect(() => {
    setReplying(false);
    setReply('');
    setOpened(false);
  }, [ask.id]);

  // Opening or closing the reply box changes the card under a finger that may still be tapping: it arms again.
  const startReply = () => {
    setReplying(true);
    answering.rearm();
  };
  const cancelReply = () => {
    setReplying(false);
    setReply('');
    answering.rearm();
  };

  // A tap on the card, not on one of its controls, opens it.
  const openOnTap = (event: React.MouseEvent) => {
    if (!onOpen || (event.target as HTMLElement).closest('button, input, textarea, a, form')) return;
    onOpen();
  };
  const openOnKey = (event: React.KeyboardEvent) => {
    if (onOpen && event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) {
      event.preventDefault();
      onOpen();
    }
  };

  return (
    <article
      ref={card}
      className="ops-ask"
      aria-label={label.words}
      data-kind={ask.kind}
      data-tone={label.tone}
      data-refused={refused !== null || timedOut || undefined}
      data-opens={onOpen ? true : undefined}
      tabIndex={onOpen ? 0 : undefined}
      onClick={openOnTap}
      onKeyDown={openOnKey}
    >
      <header className="ops-ask-head">
        <span className="ops-ask-label">{label.words}</span>
        <span className="ops-ask-branch">{ask.branch || 'detached'}</span>
        <span className="spacer" />
        <span className="ops-ask-age">
          {count > 1 && `1 of ${count} · `}
          <Age since={ask.openedAt} now={now} className="ops-ask-age-time" />
        </span>
      </header>
      {ask.kind === 'question' ? (
        <>
          {ask.prompt !== null && <p className="ops-ask-prompt">Re: {ask.prompt}</p>}
          <Folded as="p" className="ops-ask-question" text={ask.text} onToggle={answering.rearm} />
        </>
      ) : userQuestion ? (
        <>
          <AskedQuestion ask={ask} open={opened} id={commandId} />
          {/* On Ops a tap opens the whole question; elsewhere it opens in place. */}
          {!onOpen && foldsAsked(ask.text) && (
            <button type="button" className="ops-ask-more" aria-expanded={opened} aria-controls={commandId} onClick={() => setOpened(!opened)}>
              {opened ? 'Show less' : 'Show all'}
            </button>
          )}
        </>
      ) : (
        <>
          <p className="ops-ask-tool">{toolWords(ask.tool)}</p>
          {/* Three lines at most while folded; it folds only when the command doesn't fit them. */}
          <pre ref={command} id={commandId} className="ops-ask-text" data-open={opened ? 'true' : 'false'}>
            {ask.text}
          </pre>
          {!fits && !onOpen && (
            <button
              type="button"
              className="ops-ask-more"
              aria-expanded={opened}
              aria-controls={commandId}
              onClick={() => {
                setOpened(!opened);
                answering.rearm();
              }}
            >
              {opened ? 'Show less' : 'Show all'}
            </button>
          )}
        </>
      )}
      {timedOut || userQuestion ? (
        <AnswerInSession />
      ) : refused !== null ? (
        <p className="ops-ask-refused" role="status">
          {refusedWords(refused)}
        </p>
      ) : (
        <>
          <div className="ops-ask-buttons">
            {whole ? (
              <AskButtons ask={ask} disabled={answering.sending || !answering.armed} onAnswer={answering.answer} />
            ) : (
              <>
                {/* Allow's place: a command is only allowed where it shows whole, the open card. */}
                {onOpen && (
                  <button type="button" className="ops-ask-button" data-key="open" data-primary disabled={answering.sending} onClick={onOpen}>
                    Open to allow
                  </button>
                )}
                <AskButtons
                  ask={{ ...ask, buttons: ask.buttons.filter((key) => key !== 'allow') }}
                  disabled={answering.sending || !answering.armed}
                  onAnswer={answering.answer}
                  firstFilled={false}
                />
              </>
            )}
            {/* One slot, Reply… or Cancel, the same size either way: the buttons beside it never move. */}
            {ask.kind === 'question' &&
              (replying ? (
                <button type="button" className="ops-ask-button" data-key="cancel" disabled={answering.sending} onClick={cancelReply}>
                  Cancel
                </button>
              ) : (
                <button type="button" className="ops-ask-button" data-key="reply" disabled={answering.sending} onClick={startReply}>
                  Reply…
                </button>
              ))}
          </div>
          {ask.kind === 'question' && replying && (
            <ReplyBox reply={reply} setReply={setReply} answering={answering} autoFocus onEscape={cancelReply} />
          )}
        </>
      )}
      <FailedLine failed={answering.failed} />
    </article>
  );
}

/** Why a pop-up is held: its answer on its way, or it couldn't go. */
type PopupHeld = 'sending' | 'failed';

/**
 * A new Ask, popped up large over the board for 8 seconds (board 5): its repo, title and quote, and its buttons, armed
 * after it has held still a moment. It stays on its stack the whole time. X closes it early; a tap on its body opens
 * the open card, except while its answer is on its way; a tap anywhere else does nothing.
 */
function AskPopup({
  ask,
  stillOpen,
  name,
  armAfterMs,
  onClose,
  onOpen,
  onHeld,
}: {
  /** The Ask as last seen on the board. */
  ask: AskView;
  /** Whether the board still has it open. */
  stillOpen: boolean;
  /** Its repo as the board names it: without the owner, unless two repos share the name (item 8). */
  name: string;
  armAfterMs: number;
  onClose: () => void;
  onOpen: () => void;
  /** Says whether its answer is on its way or couldn't go, so nothing replaces it meanwhile. */
  onHeld: (held: PopupHeld | null) => void;
}) {
  const card = useRef<HTMLElement>(null);
  const [refused, setRefused] = useState<Refusal | null>(null);
  const answering = useAnswering(ask, armAfterMs, card, setRefused, onClose);
  const label = askLabel(ask);
  const closing = useRef(onClose);
  closing.current = onClose;
  // Held while its answer is on its way or couldn't go, so what happened to it is seen.
  const held = answering.sending || answering.failed;
  const holding = useRef(onHeld);
  holding.current = onHeld;
  // Before the next board is read: a held pop-up is not replaced by a newer arrival.
  const heldAs = answering.sending ? 'sending' : answering.failed ? 'failed' : null;
  useLayoutEffect(() => {
    holding.current(heldAs);
  }, [heldAs]);
  useLayoutEffect(() => () => holding.current(null), []);
  // While its answer is on its way, opening it would take the pop-up away before what happened to the answer shows.
  // Once a failure shows, a tap on it is Mike choosing to open it.
  const openUnlessHeld = () => {
    if (!answering.sending) onOpen();
  };
  // The quote shows three lines, and whether a command fits them depends on the window, its font and characters that
  // can't be counted for sure, so no permission ask is allowed from the pop-up: Allow waits for the open card, where
  // the whole command shows.
  const permission = ask.kind === 'permission';
  const userQuestion = isUserQuestion(ask);

  // Its own 8 seconds, waiting while held; refused, it stays long enough for the words to be read.
  useEffect(() => {
    if (held) return;
    const timer = window.setTimeout(() => closing.current(), refused !== null ? REFUSED_STAYS_MS : POPUP_MS);
    return () => window.clearTimeout(timer);
  }, [held, refused]);
  // Settled in the session or elsewhere, with no refusal of its own to show (a failed send is moot now): it goes.
  useEffect(() => {
    if (!stillOpen && !answering.sending && refused === null) closing.current();
  }, [stillOpen, answering.sending, refused]);

  return (
    <aside ref={card} className="ops-popup" aria-label="New ask" data-tone={label.tone} data-kind={ask.kind}>
      <header className="ops-popup-head">
        <span className="ops-popup-new">NEW</span>
        <span className="ops-popup-where">{name} · just now</span>
        <span className="spacer" />
        <button type="button" className="ops-close" aria-label="Close the pop-up" onClick={onClose}>
          <CrossIcon size={22} />
        </button>
      </header>
      <div
        className="ops-popup-body"
        role="button"
        tabIndex={0}
        aria-label={`Open ${askTitle(ask)}`}
        aria-disabled={answering.sending || undefined}
        onClick={openUnlessHeld}
        onKeyDown={(event) => {
          if (event.key === 'Enter' || event.key === ' ') {
            event.preventDefault();
            openUnlessHeld();
          }
        }}
      >
        <span className="ops-popup-label">{label.words}</span>
        <span className="ops-popup-title">{askTitle(ask)}</span>
        {userQuestion ? (
          <AskedQuestion ask={ask} open={false} />
        ) : (
          <span className="ops-popup-quote" data-kind={ask.kind}>
            {ask.text}
          </span>
        )}
      </div>
      {refused !== null ? (
        <p className="ops-ask-refused" role="status">
          {refusedWords(refused)}
        </p>
      ) : userQuestion ? (
        <AnswerInSession />
      ) : (
        <div className="ops-ask-buttons">
          {permission ? (
            <>
              {/* Allow's place: a command is only allowed where it shows whole. */}
              <button type="button" className="ops-ask-button" data-key="open" data-primary disabled={answering.sending} onClick={openUnlessHeld}>
                Open to allow
              </button>
              <AskButtons
                ask={{ ...ask, buttons: ask.buttons.filter((key) => key !== 'allow') }}
                disabled={answering.sending || !answering.armed}
                onAnswer={answering.answer}
                firstFilled={false}
              />
            </>
          ) : (
            <AskButtons ask={ask} disabled={answering.sending || !answering.armed} onAnswer={answering.answer} />
          )}
        </div>
      )}
      <FailedLine failed={answering.failed} />
      <p className="ops-popup-foot">Goes away in 8 sec; it stays on the {name} stack</p>
    </aside>
  );
}

/**
 * One Ask opened over the board (board 6). Left: its repo, branch, state and how long it has waited, its title, Claude's
 * whole message (or a permission ask's whole command), or with Show the diff the session's changed files in its place (#47),
 * its buttons and, on a question, a reply box with Send. Right,
 * "Also in this repo": the next card on its stack, which opens in place, and what is moving. Closes on X, Esc, or once
 * an answer goes through. Answered elsewhere while open, it stays with the board's refusal words, and stops.
 */
function OpenCard({
  ask,
  live,
  repo,
  name,
  stack,
  walks,
  feeds,
  now,
  armAfterMs,
  onClose,
  onOpen,
}: {
  /** The Ask as last seen on the board. */
  ask: AskView;
  /** The Ask as the board has it now; null once it has left. */
  live: AskView | null;
  repo: string;
  /** Its repo as the board names it (item 8). */
  name: string;
  /** Its repo's Asks now. */
  stack: AskView[];
  /** Its repo's walks now (#49). */
  walks: WalkView[];
  feeds: OpsFeeds;
  now: Date;
  armAfterMs: number;
  onClose: () => void;
  onOpen: (ask: AskView) => void;
}) {
  const card = useRef<HTMLElement>(null);
  const close = useRef<HTMLButtonElement>(null);
  const [refused, setRefused] = useState<Refusal | null>(null);
  const [reply, setReply] = useState('');
  // Show the diff (#47): the middle shows the session's changed files instead of the message. Kept by Ask id, so Next on
  // the stack shows the next Ask's message at once, and no diff is read for its session.
  const [diffFor, setDiffFor] = useState<string | null>(null);
  const diff = diffFor === ask.id;
  const answering = useAnswering(ask, armAfterMs, card, setRefused, onClose);
  const label = askLabel(ask);

  useEffect(() => {
    setRefused(null);
    setReply('');
  }, [ask.id]);
  // Focus starts on Close, and goes back there whenever the card shows another Ask (Next on the stack).
  useEffect(() => close.current?.focus(), [ask.id]);
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      // Only Esc meant for this card: on it, or with nothing focused (the board behind is inert). Not one pressed in
      // something else open over it, such as the Jump dialog.
      const target = event.target;
      const forThis = !(target instanceof Node) || target === document.body || card.current?.contains(target) === true;
      if (event.key === 'Escape' && forThis) onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  // Settled elsewhere: gone from the board while no answer of this card's is on its way, or no longer open.
  const elsewhere: Refusal | null = live === null ? (answering.sending ? null : 'gone') : live.state === 'open' ? null : live.state;
  const stopped = refused ?? elsewhere;
  const next = nextOnStack(stack, ask.id);
  // Item 9: what moves is the repo's column's own run lines, in its order; what has finished isn't moving.
  const moving = runLines(repo, feeds, now, walks).filter((line) => line.state !== 'passed');
  const message = ask.kind === 'question' ? (ask.message ?? ask.text) : ask.text;
  const userQuestion = isUserQuestion(ask);

  return (
    <div className="ops-open-cover">
      <section ref={card} className="ops-open-card" role="dialog" aria-modal="true" aria-label={`${label.words} in ${repo}`} data-tone={label.tone}>
        <div className="ops-open-main">
          <header className="ops-open-head">
            <span className="ops-open-repo">{name}</span>
            <span className="ops-open-branch">{ask.branch || 'detached'}</span>
            <span className="ops-open-label">{label.words}</span>
            <Age since={ask.openedAt} now={now} suffix=" waiting" className="ops-open-age" />
            <span className="spacer" />
            <button ref={close} type="button" className="ops-close" aria-label="Close the card" onClick={onClose}>
              <CrossIcon size={24} />
            </button>
          </header>
          <div className="ops-open-title-row">
            <h2 className="ops-open-title">{askTitle(ask)}</h2>
            <button
              type="button"
              className="ops-open-diff-toggle"
              aria-pressed={diff}
              onClick={() => {
                // The diff and the message differ in height, so the buttons below move: they arm again.
                setDiffFor(diff ? null : ask.id);
                answering.rearm();
              }}
            >
              {diff ? 'Hide the diff' : 'Show the diff'}
            </button>
          </div>
          {diff ? (
            <DiffPane key={ask.sessionId} sessionId={ask.sessionId} />
          ) : (
            <div className="ops-open-message" data-kind={userQuestion ? 'question' : ask.kind} tabIndex={0} aria-label="Claude’s message">
              {userQuestion ? <AskedQuestion ask={ask} open /> : message}
            </div>
          )}
          {stopped !== null && (
            <p className="ops-open-banner" role="status">
              {refusedWords(stopped)}
            </p>
          )}
          {userQuestion ? (
            stopped === null && <AnswerInSession />
          ) : (
            <div className="ops-ask-buttons">
              <AskButtons ask={ask} disabled={stopped !== null || answering.sending || !answering.armed} onAnswer={answering.answer} />
            </div>
          )}
          {ask.kind === 'question' && <ReplyBox reply={reply} setReply={setReply} answering={answering} stopped={stopped !== null} />}
          <FailedLine failed={answering.failed} />
        </div>
        <aside className="ops-open-side" aria-label="Also in this repo">
          <h3 className="ops-open-side-title">Also in this repo</h3>
          <h4 className="ops-open-side-head">Next on the stack</h4>
          {next ? (
            <button type="button" className="ops-open-next" disabled={answering.sending} onClick={() => onOpen(next)}>
              <span className="ops-open-next-label" data-tone={askLabel(next).tone}>
                {askLabel(next).words}
              </span>
              <span className="ops-open-next-title">{askTitle(next)}</span>
              <Age since={next.openedAt} now={now} className="ops-open-next-age" />
            </button>
          ) : (
            <p className="ops-open-none">Nothing else waiting.</p>
          )}
          <h4 className="ops-open-side-head">Moving</h4>
          {moving.length === 0 ? (
            <p className="ops-open-none">Nothing moving.</p>
          ) : (
            <ul className="edge-lines ops-open-moving" aria-label="Moving">
              {moving.map((line) => (
                // Two queued runs of one workflow on one branch read alike: a line keys on its own page.
                <EdgeLine key={line.key} line={line} />
              ))}
            </ul>
          )}
        </aside>
      </section>
    </div>
  );
}

/**
 * Where an Ask can be answered on the Ops page, besides its stack: the pop-up and the open card. Holds which Ask is
 * popped up and which is open, from the board as it comes. A new Ask pops up only when it arrives after the page's
 * first board, and never while a card is open; a newer one replaces the older, except while the older's answer is on
 * its way or couldn't go: then the newer only joins its stack (it never pops up). While its answer is on its way, no
 * card opens (the pop-up's body included), so a failure isn't lost with it; once the failure shows, a tap opens as usual. The pop-up goes after 8 seconds, on X, on an answer, or when its
 * Ask stops being open, but stays while its answer is on its way or couldn't go, and a few seconds with the words when
 * it was refused; once it goes the usual rules apply again. Whenever either goes away, the stack cards it uncovered arm
 * again.
 */
export function AskOverlays({
  board,
  feeds = NOT_CONNECTED,
  now,
  armAfterMs = ARM_MS,
  layout = 'normal',
  children,
}: {
  board: Board | null;
  feeds?: OpsFeeds;
  now: Date;
  armAfterMs?: number;
  /** Which layout Ops is in: the glance fits itself to the strip's height (#76). */
  layout?: Layout;
  children: ReactNode;
}) {
  const seen = useRef<Set<string> | null>(null);
  const [popup, setPopup] = useState<{ ask: AskView; repo: string } | null>(null);
  const [opened, setOpened] = useState<{ ask: AskView; repo: string } | null>(null);
  // A session's glance (#70): the session as last seen, so it stays readable if the session leaves the board.
  const [glanced, setGlanced] = useState<{ session: SessionView; repo: string } | null>(null);
  const [uncovered, setUncovered] = useState(0);
  const covered = useRef(false);
  // The Ask whose pop-up is held, and why: its answer on its way, or it couldn't go.
  const heldPopup = useRef<{ id: string; state: PopupHeld } | null>(null);

  const entries = board?.repos.flatMap((row) => (row.asks ?? []).map((ask) => ({ ask, repo: row.repo }))) ?? [];
  const names = watchedNames(board, feeds);
  const find = (id: string) => entries.find((entry) => entry.ask.id === id) ?? null;

  useEffect(() => {
    if (!board) return;
    const all = board.repos.flatMap((row) => (row.asks ?? []).map((ask) => ({ ask, repo: row.repo })));
    if (seen.current === null) {
      // The page's first board: what is already waiting is on its stacks, and pops up nothing.
      seen.current = new Set(all.map(({ ask }) => ask.id));
      return;
    }
    // A glance may be left up for a long while over the whole window: what arrives meanwhile isn't seen yet, so the
    // newest pops up once it closes.
    if (glanced !== null) return;
    const known = seen.current;
    const arrived = all.filter(({ ask }) => !known.has(ask.id));
    for (const { ask } of arrived) known.add(ask.id);
    const fresh = arrived.filter(({ ask }) => ask.state === 'open').sort((a, b) => Date.parse(a.ask.openedAt) - Date.parse(b.ask.openedAt));
    // The newest arrival pops up, replacing any other, unless the one up is held (its answer on its way or couldn't
    // go): then the arrival only joins its stack, so the held one's result is seen. The one up keeps following its Ask
    // (it closes itself).
    const held = heldPopup.current?.id;
    setPopup((current) =>
      fresh.length > 0 && opened === null && glanced === null && (current === null || current.ask.id !== held)
        ? fresh[fresh.length - 1]
        : current && { ...current, ask: all.find(({ ask }) => ask.id === current.ask.id)?.ask ?? current.ask },
    );
  }, [board, opened, glanced]);

  // Before the frame an overlay goes in: the cards it uncovers arm again from scratch.
  const covering = opened !== null || popup !== null || glanced !== null;
  useLayoutEffect(() => {
    if (covered.current && !covering) setUncovered((count) => count + 1);
    covered.current = covering;
  }, [covering]);

  // Not while the pop-up's answer is on its way: opening a card takes the pop-up away before what happened to it
  // shows. Once a failure shows, the board isn't held up by it.
  const open = (ask: AskView, repo: string) => {
    if (heldPopup.current?.state === 'sending') return;
    setPopup(null);
    setGlanced(null);
    setOpened({ ask, repo });
  };
  // Only one of the glance and the open card shows at a time.
  const openGlance = (sessionId: string, repo: string) => {
    if (heldPopup.current?.state === 'sending') return;
    const session = board?.repos.find((row) => row.repo === repo)?.sessions.find((candidate) => candidate.id === sessionId);
    if (!session) return;
    setPopup(null);
    setOpened(null);
    setGlanced({ session, repo });
  };
  // The glance follows its session on the board while it is there.
  const glancedLive = glanced ? (board?.repos.find((row) => row.repo === glanced.repo)?.sessions.find((session) => session.id === glanced.session.id) ?? null) : null;
  // A glance whose session leaves the board closes itself, and says so (#75).
  const [left, setLeft] = useState<string | null>(null);
  useEffect(() => {
    if (!glanced || !board || glancedLive) return;
    setLeft(`${sessionTitle(glanced.session)} left the board, so its glance closed.`);
    setGlanced(null);
  }, [board, glanced, glancedLive]);
  useEffect(() => {
    if (left === null) return;
    const timer = setTimeout(() => setLeft(null), LEFT_LINE_MS);
    return () => clearTimeout(timer);
  }, [left]);
  const glancedAsk = glanced ? (entries.find(({ ask }) => ask.sessionId === glanced.session.id && ask.state === 'open')?.ask ?? null) : null;
  const glancedNested = glanced
    ? (board?.repos.flatMap((row) => row.sessions.filter((session) => session.parent?.id === glanced.session.id).map((session) => ({ session, repo: row.repo }))) ?? [])
    : [];
  // Closed by id: an answer that lands late closes its own card or pop-up, never one opened since.
  const close = (id: string) => setOpened((current) => (current?.ask.id === id ? null : current));
  const closePopup = (id: string) => setPopup((current) => (current?.ask.id === id ? null : current));

  // The open card follows its Ask on the board while it is there.
  const openLive = opened ? find(opened.ask.id) : null;
  const openAsk = openLive?.ask ?? opened?.ask ?? null;
  const poppedLive = popup ? find(popup.ask.id)?.ask ?? null : null;
  const poppedOpen = poppedLive?.state === 'open';

  return (
    <AskOverlayContext.Provider value={{ open, openGlance, popupRepo: popup && poppedOpen && !opened && !glanced ? popup.repo : null, armAfterMs, uncovered }}>
      {/* Behind the open card or a glance nothing can be reached, by Tab either. */}
      <div className="ops-overlaid" inert={opened !== null || glanced !== null}>
        {children}
      </div>
      {glanced && (
        <Glance
          // A new session's glance starts afresh: no runs opened by hand, no strip fit carried over (review finding 4).
          key={glanced.session.id}
          session={glancedLive ?? glanced.session}
          repo={names.get(glanced.repo) ?? glanced.repo}
          now={now}
          layout={layout}
          ask={glancedAsk}
          nested={glancedNested}
          onOpenAsk={(ask) => open(ask, glanced.repo)}
          onGlance={openGlance}
          onClose={() => {
            const id = glanced.session.id;
            setGlanced((current) => (current?.session.id === id ? null : current));
            // Back to the row it opened from, once the board is reachable again.
            requestAnimationFrame(() => document.getElementById(`session-${id}`)?.querySelector<HTMLElement>('[data-glance-opener]')?.focus());
          }}
        />
      )}
      {/* Always there, so a screen reader hears the line when it is set (review finding 8). */}
      <p className="ops-glance-left" aria-live="polite">
        {left}
      </p>
      {opened && openAsk && (
        <OpenCard
          ask={openAsk}
          live={openLive?.ask ?? null}
          repo={opened.repo}
          name={names.get(opened.repo) ?? opened.repo}
          stack={board?.repos.find((row) => row.repo === opened.repo)?.asks ?? []}
          walks={board?.repos.find((row) => row.repo === opened.repo)?.walks ?? []}
          feeds={feeds}
          now={now}
          armAfterMs={armAfterMs}
          onClose={() => close(openAsk.id)}
          onOpen={(next) => open(next, opened.repo)}
        />
      )}
      {popup && !opened && !glanced && (
        <AskPopup
          key={popup.ask.id}
          ask={popup.ask}
          stillOpen={poppedOpen}
          name={names.get(popup.repo) ?? popup.repo}
          armAfterMs={armAfterMs}
          onClose={() => closePopup(popup.ask.id)}
          onOpen={() => open(popup.ask, popup.repo)}
          onHeld={(state) => {
            const id = popup.ask.id;
            if (state) heldPopup.current = { id, state };
            else if (heldPopup.current?.id === id) heldPopup.current = null;
          }}
        />
      )}
    </AskOverlayContext.Provider>
  );
}

/** Every repo the board or a source names, each without its owner unless two share a name: as the columns head them. */
function watchedNames(board: Board | null, feeds: OpsFeeds): Map<string, string> {
  const repos = new Map<string, string>();
  const add = (repo: string) => {
    if (!repos.has(repo.toLowerCase())) repos.set(repo.toLowerCase(), repo);
  };
  for (const row of board?.repos ?? []) add(row.repo);
  for (const feed of [feeds.localGit, feeds.github, feeds.aws]) if (feed.status !== 'notConnected') Object.keys(feed.data).forEach(add);
  return columnNames([...repos.values()]);
}

/**
 * Whether a stack card's command fits its three lines, measured at the card's width (item 6), and again whenever the
 * card is resized. Measured only while it is folded; open, it shows whole anyway. `onChange` runs when the answer
 * changes after the first measure.
 */
function useFitsThreeLines(element: RefObject<HTMLElement | null>, text: string, onChange: () => void): boolean {
  const [fits, setFits] = useState(false);
  const changed = useRef(onChange);
  changed.current = onChange;
  const measured = useRef(false);
  useLayoutEffect(() => {
    const node = element.current;
    if (!node) return;
    const measure = () => {
      if (node.getAttribute('data-open') !== 'false') return;
      const next = node.scrollHeight <= node.clientHeight + 1;
      setFits((current) => (current === next ? current : next));
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(node);
    return () => observer.disconnect();
  }, [element, text]);
  useEffect(() => {
    if (!measured.current) {
      measured.current = true;
      return;
    }
    changed.current();
  }, [fits]);
  return fits;
}

/** An Ask's own buttons, in order, the first filled in the card's color (unless a button before them is). */
function AskButtons({
  ask,
  disabled,
  onAnswer,
  firstFilled = true,
}: {
  ask: AskView;
  disabled: boolean;
  onAnswer: (key: AskKey) => void;
  firstFilled?: boolean;
}) {
  return (
    <>
      {ask.buttons.map((key, index) => (
        <button
          key={key}
          type="button"
          className="ops-ask-button"
          data-key={key}
          data-primary={(firstFilled && index === 0) || undefined}
          disabled={disabled}
          onClick={() => onAnswer(key)}
        >
          {ASK_BUTTON_LABELS[key]}
        </button>
      ))}
    </>
  );
}

/** A question's reply: one line, up to 500 characters, sent with Send or Enter once the card is armed. */
function ReplyBox({
  reply,
  setReply,
  answering,
  autoFocus = false,
  stopped = false,
  onEscape,
}: {
  reply: string;
  setReply: (reply: string) => void;
  answering: Answering;
  autoFocus?: boolean;
  stopped?: boolean;
  onEscape?: () => void;
}) {
  const blocked = stopped || answering.sending;
  return (
    <form
      className="ops-ask-reply"
      onSubmit={(event) => {
        event.preventDefault();
        if (!stopped) answering.reply(reply);
      }}
    >
      <input
        type="text"
        aria-label="Reply"
        className="ops-ask-reply-box"
        autoFocus={autoFocus}
        maxLength={REPLY_LIMIT}
        value={reply}
        disabled={blocked}
        onChange={(event) => setReply(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === 'Escape' && onEscape) {
            // Closes the box, not the card it is on.
            event.stopPropagation();
            onEscape();
          }
        }}
      />
      <button type="submit" className="ops-ask-button" data-key="send" data-primary disabled={blocked || !answering.armed || reply.trim() === ''}>
        Send
      </button>
    </form>
  );
}

function FailedLine({ failed }: { failed: boolean }) {
  if (!failed) return null;
  return (
    <p className="ops-ask-failed" role="alert">
      Couldn’t reach Wren. Try again.
    </p>
  );
}

interface Answering {
  sending: boolean;
  failed: boolean;
  armed: boolean;
  /** Starts the card's hold again: a tap has just changed it (its reply box, its text folding). */
  rearm: () => void;
  answer: (key: AskKey) => void;
  reply: (text: string) => void;
}

/**
 * The one way the stack card, the pop-up and the open card answer an Ask: armed only once the card and its buttons row
 * have held still, checked again at the tap; held while the answer goes; on a 409 the refusal goes to `onRefused`, and on a failure the
 * card says so and can be tried again. `onAnswered` runs once the answer has gone through.
 */
function useAnswering(
  ask: AskView,
  armAfterMs: number,
  card: RefObject<HTMLElement | null>,
  onRefused: (state: Refusal) => void,
  onAnswered?: () => void,
  /** Where it arms: the Ask, by default; a new place starts the hold again. */
  place: string = ask.id,
): Answering {
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const { armed, stillInPlace, rearm } = useArmed(armAfterMs, place, card);

  // A new Ask starts fresh.
  useEffect(() => {
    setSending(false);
    setFailed(false);
  }, [ask.id]);

  const send = async (sending: () => Promise<AnswerResult>) => {
    // Checked again at the tap itself: the card may have moved since it last drew.
    if (!stillInPlace()) return;
    setSending(true);
    setFailed(false);
    const result = await sending();
    if (result.ok) {
      // The board stream takes the Ask away.
      onAnswered?.();
      return;
    }
    setSending(false);
    if ('refused' in result) onRefused(result.refused);
    else setFailed(true);
  };

  return {
    sending,
    failed,
    armed,
    rearm,
    answer: (key) => void send(() => answerAsk(ask.id, key)),
    reply: (text) => {
      if (text.trim() === '' || sending || !armed) return;
      void send(() => replyToAsk(ask.id, text));
    },
  };
}

/**
 * A question's text, whole: a long one (more than 160 characters or three lines) starts folded to three lines, with
 * Show all to open it. Folding moves whatever is below it, the buttons included, so `onToggle` tells the card to arm
 * again.
 */
function Folded({ as: Tag, className, text, onToggle }: { as: 'p'; className: string; text: string; onToggle?: () => void }) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const folds = foldsText(text);
  return (
    <>
      <Tag id={id} className={className} data-open={folds ? open : true}>
        {text}
      </Tag>
      {folds && (
        <button
          type="button"
          className="ops-ask-more"
          aria-expanded={open}
          aria-controls={id}
          onClick={() => {
            setOpen(!open);
            onToggle?.();
          }}
        >
          {open ? 'Show less' : 'Show all'}
        </button>
      )}
    </>
  );
}

/**
 * Whether a card's buttons work: not until `armAfterMs` has passed with the card in the same place, both as the same
 * Ask (`place`) and on screen. On screen means the card's corner and its buttons row's whole box: a row that moves or
 * resizes inside a card that hasn't moved (text above it folding, a button leaving the row) puts other buttons under a
 * finger just as surely. Worked out on render, and on any resize the browser reports, so the very frame it moves in is
 * already disarmed. `stillInPlace` measures again at the tap, and disarms the card if anything has moved since.
 * `rearm` starts the hold again by hand, for a change to the card a tap has just made. Always armed when `armAfterMs`
 * is 0.
 */
function useArmed(
  armAfterMs: number,
  place: string,
  card: RefObject<HTMLElement | null>,
): { armed: boolean; stillInPlace: () => boolean; rearm: () => void } {
  const [moves, setMoves] = useState(0);
  const [armedAt, setArmedAt] = useState<string | null>(null);
  const drawnAt = useRef<string | null>(null);
  const stamp = `${place}#${moves}`;

  const where = () => {
    const element = card.current;
    if (!element) return null;
    const box = element.getBoundingClientRect();
    const row = element.querySelector('.ops-ask-buttons')?.getBoundingClientRect();
    const at = `${Math.round(box.left)},${Math.round(box.top)}`;
    return row ? `${at}|${Math.round(row.left)},${Math.round(row.top)},${Math.round(row.width)},${Math.round(row.height)}` : at;
  };
  const moved = () => setMoves((count) => count + 1);
  // After every render: if the card or its buttons are drawn somewhere new, that is a move.
  useLayoutEffect(() => {
    const now = where();
    if (drawnAt.current !== null && now !== drawnAt.current) moved();
    drawnAt.current = now;
  });
  // A reflow no render of this card sees (a child folding, a pane loading): the browser reports the resize.
  useEffect(() => {
    const element = card.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      const now = where();
      if (drawnAt.current !== null && now !== drawnAt.current) {
        drawnAt.current = now;
        moved();
      }
    });
    observer.observe(element);
    const row = element.querySelector('.ops-ask-buttons');
    if (row) observer.observe(row);
    return () => observer.disconnect();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `where` reads refs only; observe once per card element.
  }, [card, place]);
  useEffect(() => {
    if (armAfterMs === 0) return;
    const timer = window.setTimeout(() => setArmedAt(stamp), armAfterMs);
    return () => window.clearTimeout(timer);
  }, [armAfterMs, stamp]);

  const stillInPlace = () => {
    if (armAfterMs === 0) return true;
    const now = where();
    if (now === drawnAt.current) return true;
    drawnAt.current = now;
    moved();
    return false;
  };
  return { armed: armAfterMs === 0 || armedAt === stamp, stillInPlace, rearm: moved };
}
