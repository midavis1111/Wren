import { useEffect, useId, useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { Age } from './OpsParts';
import { ASK_BUTTON_LABELS, answerAsk, refusedWords, type AskKey, type AskState, type AskView } from './opsApi';

// How long a refused card stays after its Ask has left the board, so the words on it are read.
const REFUSED_STAYS_MS = 6_000;

// How long a card must hold still before its buttons work: on a touch screen read from the chair, a tap already on its
// way must never land on a card that has just moved under it (a new ask, the one above it leaving, a column sliding
// over, a notice appearing above it).
export const ARM_MS = 1_000;

// A command longer than this, or on more than three lines, starts folded to three lines with Show all.
const FOLD_CHARACTERS = 160;
const FOLD_LINES = 3;

/**
 * What waits on Mike in one repo, at the top of its column (board 3): one Needs you card per open Ask, oldest
 * first. A card whose answer was refused stays a few seconds after its Ask leaves the board, saying why.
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
  const textId = useId();
  const [open, setOpen] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const card = useRef<HTMLElement>(null);
  const { armed, stillInPlace } = useArmed(armAfterMs, `${ask.id}@${position}`, card);
  const folds = ask.text.length > FOLD_CHARACTERS || ask.text.split('\n').length > FOLD_LINES;

  // A card for a new Ask starts fresh.
  useEffect(() => {
    setSending(false);
    setFailed(false);
  }, [ask.id]);

  const answer = async (key: AskKey) => {
    // Checked again at the tap itself: the card may have moved since it last drew.
    if (!stillInPlace()) return;
    setSending(true);
    setFailed(false);
    const result = await answerAsk(ask.id, key);
    if (result.ok) return; // The board stream takes the card away.
    setSending(false);
    if ('refused' in result) onRefused(ask, result.refused);
    else setFailed(true);
  };

  return (
    <article ref={card} className="ops-ask" aria-label="Needs you" data-kind={ask.kind} data-refused={refused !== null || undefined}>
      <header className="ops-ask-head">
        <span className="ops-ask-label">Needs you</span>
        <span className="ops-ask-branch">{ask.branch || 'detached'}</span>
        <span className="spacer" />
        <Age since={ask.openedAt} now={now} className="ops-ask-age" />
      </header>
      <p className="ops-ask-tool">Wants to use {ask.tool ?? 'a tool'}</p>
      <pre id={textId} className="ops-ask-text" data-open={folds ? open : true}>
        {ask.text}
      </pre>
      {folds && (
        <button type="button" className="ops-ask-more" aria-expanded={open} aria-controls={textId} onClick={() => setOpen(!open)}>
          {open ? 'Show less' : 'Show all'}
        </button>
      )}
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
