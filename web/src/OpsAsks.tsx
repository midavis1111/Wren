import { useEffect, useId, useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { Age } from './OpsParts';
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
} from './opsApi';

// How long a refused card stays after its Ask has left the board, so the words on it are read.
const REFUSED_STAYS_MS = 6_000;

// How long a card must hold still before its buttons work: on a touch screen read from the chair, a tap already on its
// way must never land on a card that has just moved under it (a new ask, the one above it leaving, a column sliding
// over, a notice appearing above it).
export const ARM_MS = 1_000;

// A command or question longer than this, or on more than three lines, starts folded to three lines with Show all.
const FOLD_CHARACTERS = 160;
const FOLD_LINES = 3;

/**
 * What waits on Mike in one repo, at the top of its column: one card per open Ask, oldest first. A permission ask is a
 * Needs you card (board 3), a question a Your turn card (board 4). A card whose answer was refused stays a few seconds
 * after its Ask leaves the board, saying why.
 */
export function AskStack({ asks, now, armAfterMs = ARM_MS }: { asks: AskView[]; now: Date; armAfterMs?: number }) {
  const [refused, setRefused] = useState<Map<string, { ask: AskView; state: AskState | 'unknown' }>>(new Map());

  const onRefused = (ask: AskView, state: AskState | 'unknown') => {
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
  const gone = [...refused.values()].filter(({ ask }) => !onBoard.has(ask.id)).map(({ ask }) => ask);
  const shown = [...asks, ...gone];
  if (shown.length === 0) return null;
  return (
    <div className="ops-asks">
      {shown.map((ask, position) => (
        <AskCard
          key={ask.id}
          ask={ask}
          now={now}
          position={position}
          armAfterMs={armAfterMs}
          refused={refused.get(ask.id)?.state ?? null}
          onRefused={onRefused}
        />
      ))}
    </div>
  );
}

function AskCard({
  ask,
  now,
  position,
  armAfterMs,
  refused,
  onRefused,
}: {
  ask: AskView;
  now: Date;
  /** Where it sits in its stack: a card that moves is disarmed until it has held still again. */
  position: number;
  armAfterMs: number;
  refused: AskState | 'unknown' | null;
  onRefused: (ask: AskView, state: AskState | 'unknown') => void;
}) {
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const [replying, setReplying] = useState(false);
  const [reply, setReply] = useState('');
  const card = useRef<HTMLElement>(null);
  const { armed, stillInPlace } = useArmed(armAfterMs, `${ask.id}@${position}`, card);

  // A card for a new Ask starts fresh.
  useEffect(() => {
    setSending(false);
    setFailed(false);
    setReplying(false);
    setReply('');
  }, [ask.id]);

  const send = async (answering: () => Promise<AnswerResult>) => {
    // Checked again at the tap itself: the card may have moved since it last drew.
    if (!stillInPlace()) return;
    setSending(true);
    setFailed(false);
    const result = await answering();
    if (result.ok) return; // The board stream takes the card away.
    setSending(false);
    if ('refused' in result) onRefused(ask, result.refused);
    else setFailed(true);
  };
  const answer = (key: AskKey) => send(() => answerAsk(ask.id, key));
  const sendReply = () => {
    if (reply.trim() === '' || sending || !armed) return;
    void send(() => replyToAsk(ask.id, reply));
  };

  if (ask.kind === 'question') {
    const timedOut = ask.state === 'timedOut';
    return (
      <article ref={card} className="ops-ask" aria-label="Your turn" data-kind="question" data-refused={refused !== null || timedOut || undefined}>
        <header className="ops-ask-head">
          <span className="ops-ask-label">Your turn</span>
          <span className="ops-ask-branch">{ask.branch || 'detached'}</span>
          <span className="spacer" />
          <Age since={ask.openedAt} now={now} className="ops-ask-age" />
        </header>
        {ask.prompt !== null && <p className="ops-ask-prompt">Re: {ask.prompt}</p>}
        <Folded as="p" className="ops-ask-question" text={ask.text} />
        {timedOut ? (
          <p className="ops-ask-refused">Answer in the session</p>
        ) : refused !== null ? (
          <p className="ops-ask-refused" role="status">
            {refusedWords(refused)}
          </p>
        ) : (
          <>
            <div className="ops-ask-buttons">
              {ask.buttons.map((key) => (
                <button key={key} type="button" className="ops-ask-button" data-key={key} disabled={sending || !armed} onClick={() => void answer(key)}>
                  {ASK_BUTTON_LABELS[key]}
                </button>
              ))}
              {!replying && (
                <button type="button" className="ops-ask-button" data-key="reply" disabled={sending} onClick={() => setReplying(true)}>
                  Reply…
                </button>
              )}
            </div>
            {replying && (
              <form
                className="ops-ask-reply"
                onSubmit={(event) => {
                  event.preventDefault();
                  sendReply();
                }}
              >
                <input
                  type="text"
                  aria-label="Reply"
                  className="ops-ask-reply-box"
                  autoFocus
                  maxLength={REPLY_LIMIT}
                  value={reply}
                  disabled={sending}
                  onChange={(event) => setReply(event.target.value)}
                  onKeyDown={(event) => {
                    if (event.key === 'Escape') {
                      setReplying(false);
                      setReply('');
                    }
                  }}
                />
                <button type="submit" className="ops-ask-button" data-key="send" disabled={sending || !armed || reply.trim() === ''}>
                  Send
                </button>
              </form>
            )}
          </>
        )}
        {failed && (
          <p className="ops-ask-failed" role="alert">
            Couldn’t reach Wren. Try again.
          </p>
        )}
      </article>
    );
  }

  return (
    <article ref={card} className="ops-ask" aria-label="Needs you" data-kind={ask.kind} data-refused={refused !== null || undefined}>
      <header className="ops-ask-head">
        <span className="ops-ask-label">Needs you</span>
        <span className="ops-ask-branch">{ask.branch || 'detached'}</span>
        <span className="spacer" />
        <Age since={ask.openedAt} now={now} className="ops-ask-age" />
      </header>
      <p className="ops-ask-tool">Wants to use {ask.tool ?? 'a tool'}</p>
      <Folded as="pre" className="ops-ask-text" text={ask.text} />
      {refused !== null ? (
        <p className="ops-ask-refused" role="status">
          {refusedWords(refused)}
        </p>
      ) : (
        <div className="ops-ask-buttons">
          {ask.buttons.map((key) => (
            <button key={key} type="button" className="ops-ask-button" data-key={key} disabled={sending || !armed} onClick={() => void answer(key)}>
              {ASK_BUTTON_LABELS[key]}
            </button>
          ))}
        </div>
      )}
      {failed && (
        <p className="ops-ask-failed" role="alert">
          Couldn’t reach Wren. Try again.
        </p>
      )}
    </article>
  );
}

/**
 * A card's text, whole: a long one (more than 160 characters or three lines) starts folded to three lines, with Show
 * all to open it. A permission ask's command and a question's paragraph fold the same way.
 */
function Folded({ as: Tag, className, text }: { as: 'p' | 'pre'; className: string; text: string }) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const folds = text.length > FOLD_CHARACTERS || text.split('\n').length > FOLD_LINES;
  return (
    <>
      <Tag id={id} className={className} data-open={folds ? open : true}>
        {text}
      </Tag>
      {folds && (
        <button type="button" className="ops-ask-more" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
          {open ? 'Show less' : 'Show all'}
        </button>
      )}
    </>
  );
}

/**
 * Whether a card's buttons work: not until `armAfterMs` has passed with the card in the same place, both in its stack
 * (`place`) and on screen (where it is drawn). Worked out on render, so the very frame a card moves in is already
 * disarmed. `stillInPlace` measures again at the tap, and disarms the card if it has moved since. Always armed when
 * `armAfterMs` is 0.
 */
function useArmed(armAfterMs: number, place: string, card: RefObject<HTMLElement | null>): { armed: boolean; stillInPlace: () => boolean } {
  const [moves, setMoves] = useState(0);
  const [armedAt, setArmedAt] = useState<string | null>(null);
  const drawnAt = useRef<string | null>(null);
  const stamp = `${place}#${moves}`;

  const where = () => {
    const box = card.current?.getBoundingClientRect();
    return box ? `${Math.round(box.left)},${Math.round(box.top)}` : null;
  };
  // After every render: if the card is drawn somewhere new, that is a move.
  useLayoutEffect(() => {
    const now = where();
    if (drawnAt.current !== null && now !== drawnAt.current) setMoves((count) => count + 1);
    drawnAt.current = now;
  });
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
    setMoves((count) => count + 1);
    return false;
  };
  return { armed: armAfterMs === 0 || armedAt === stamp, stillInPlace };
}
