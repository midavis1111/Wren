import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import {
  ArrowRightIcon,
  BranchIcon,
  CheckIcon,
  ChevronDownIcon,
  ChevronIcon,
  CrossIcon,
  EyeOffIcon,
  FileIcon,
  GlobeIcon,
  HandIcon,
  PencilIcon,
  RunningIcon,
  SearchIcon,
  StaleIcon,
  TerminalIcon,
} from './icons';
import { readGlance, type AskView, type GlanceFeed, type GlanceItem } from './opsApi';
import { lastPromptLine, plainText, sessionTitle } from './opsModel';
import { toolWords } from './asksModel';
import { STATE_LABELS, taskProgress, type SessionDoing, type SessionView } from './sessionBoard';
import { formatAge } from './time';
import { maskSecrets } from './secretMask';
import type { Layout } from './layout';

/** What the feed is while open: being read, read, unknown to Wren, or Wren couldn't be reached. */
type FeedState = 'loading' | GlanceFeed | 'gone' | 'failed';

/**
 * A session's glance (#70, board 1 of Design's pick): what it is doing, over the whole Ops window in the open card's
 * frame. At the top its title, state and age, then X; under it the repo, branch and the turn's prompt (walk item 11).
 * Then the Now band with the tool running and Claude's latest narration, or in its place the Ask banner while it waits
 * (14) or the can't-read banner (16); the task list on the left and the current turn's feed beside it. The headline
 * comes from the board stream; the feed is read from Wren by session id, and read again whenever the session changes on
 * the board (#72). It answers nothing. Closes on X or Esc; focus starts on Close.
 */
export function Glance({
  session,
  repo,
  now,
  layout = 'normal',
  ask = null,
  nested = [],
  onOpenAsk,
  onGlance,
  onClose,
}: {
  session: SessionView;
  repo: string;
  now: Date;
  /** On the strip the glance fits itself to the height (#76). */
  layout?: Layout;
  /** The session's open Ask (#75): a banner pointing to its open card. The glance answers nothing itself. */
  ask?: AskView | null;
  /** The sessions it started, each with its repo (#75). */
  nested?: { session: SessionView; repo: string }[];
  onOpenAsk?: (ask: AskView) => void;
  onGlance?: (sessionId: string, repo: string) => void;
  onClose: () => void;
}) {
  const card = useRef<HTMLElement>(null);
  const close = useRef<HTMLButtonElement>(null);
  const { feed, triedAt } = useFeed(session, now);
  const title = sessionTitle(session);

  useEffect(() => close.current?.focus(), [session.id]);
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      // Only Esc meant for the glance: on it, or with nothing focused (the board behind is inert).
      const target = event.target;
      const forThis = !(target instanceof Node) || target === document.body || card.current?.contains(target) === true;
      if (event.key === 'Escape' && forThis) onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const read = typeof feed === 'object' ? feed : null;
  const compact = useStripFit(card, layout, feed);
  const open = ask && ask.state === 'open' ? ask : null;
  // Waiting on you (walk item 14): the Ask banner takes the Now band's place. A Your turn session's Ask is a button on
  // its band instead (15).
  const waiting = open !== null && session.state !== 'yourTurn';
  const unreadable = read?.status === 'unreadable';
  const timing = stuckOf(session, read, now);

  return (
    <div className="ops-open-cover">
      <section ref={card} className="ops-glance"
        role="dialog"
        aria-modal="true"
        aria-label={`Glance: ${title}`}
        data-state={session.state}
        data-layout={layout}
        data-compact={layout === 'strip' ? compact : undefined}
        data-waiting={waiting || undefined}
      >
        <header className="ops-glance-head">
          <div className="ops-glance-title-row">
            <h2 className="ops-glance-title">{title}</h2>
            <span className="ops-glance-state" data-state={session.state}>
              {session.state === 'working' && <RunningIcon size={15} />}
              {`${STATE_LABELS[session.state]} · ${ageOf(session.stateSince, now)}`}
            </span>
            <span className="spacer" />
            <button ref={close} type="button" className="ops-close" aria-label="Close the glance" onClick={onClose}>
              <CrossIcon size={24} />
            </button>
          </div>
          <div className="ops-glance-where">
            <span className="ops-glance-repo">{repo}</span>
            <span className="ops-glance-branch">
              <BranchIcon size={15} />
              {session.branch || 'detached'}
            </span>
            <TurnLine session={session} feed={read} now={now} />
          </div>
        </header>
        {waiting ? (
          <AskBanner ask={open} now={now} onOpen={() => onOpenAsk?.(open)} />
        ) : unreadable ? (
          <CantReadBanner triedAt={triedAt} now={now} />
        ) : (
          <NowBand
            session={session}
            feed={read}
            now={now}
            showSaid={compact < 1}
            timing={timing}
            onOpenAsk={session.state === 'yourTurn' && open ? () => onOpenAsk?.(open) : null}
          />
        )}
        <div className="ops-glance-body">
          <div className="ops-glance-side" data-nested={nested.length > 0 || undefined}>
            {compact < 2 ? <TaskList session={session} /> : <TaskPill session={session} />}
            {nested.length > 0 && <NestedList nested={nested} now={now} onGlance={onGlance} />}
          </div>
          {unreadable ? (
            <NoFeed />
          ) : (
            <FeedBox feed={feed} session={session} now={now} stuck={timing.stuck} />
          )}
        </div>
      </section>
    </div>
  );
}

/**
 * The line under the title (walk item 11): how long ago the turn started and the prompt that opened it, which stays even
 * when the feed is cut. A turn another session opened says so in italic, with the session that started this one when it
 * has one. Before the feed is read, or with none, the last prompt the hook sent, with no time.
 */
function TurnLine({ session, feed, now }: { session: SessionView; feed: GlanceFeed | null; now: Date }) {
  const opening = feed?.status === 'ok' ? feed.opening : null;
  const fromPeer = (
    <>
      {'by '}
      <em>a message from another session</em>
      {session.parent?.title ? ` (${session.parent.title})` : ''}
    </>
  );
  if (opening) {
    const started = opening.at ? `Turn started ${ageOf(opening.at, now)} ago` : 'Turn started';
    return (
      <span className="ops-glance-turn">
        {started}
        {opening.quiet || opening.text === null ? (
          <> {fromPeer}</>
        ) : (
          <>
            {' · You: '}
            <span className="ops-glance-turn-prompt">{`“${maskSecrets(opening.text)}”`}</span>
          </>
        )}
      </span>
    );
  }
  const line = lastPromptLine(session);
  if (!line) return null;
  return line.kind === 'peer' ? (
    <span className="ops-glance-turn">Turn started {fromPeer}</span>
  ) : (
    <span className="ops-glance-turn">
      {'You: '}
      <span className="ops-glance-turn-prompt">{`“${maskSecrets(line.text)}”`}</span>
    </span>
  );
}

/** How often a transcript that couldn't be read is tried again, whether or not the session changes (walk item 16). */
export const CANT_READ_RETRY_MS = 15_000;

/**
 * Can't read (walk item 16, board 5): a red dashed banner where the Now band goes, saying when Wren last tried and how
 * often it tries, and that the state and tasks still come from the hook.
 */
function CantReadBanner({ triedAt, now }: { triedAt: number | null; now: Date }) {
  const tried = triedAt === null ? '' : `last tried ${formatAge(now.getTime() - triedAt)} ago · `;
  return (
    <div className="ops-glance-cant-banner" role="group" aria-label="Can’t read this session">
      <div className="ops-glance-cant-line">
        <StaleIcon size={24} />
        <span className="ops-glance-cant-what">Can’t read this session</span>
        <span className="spacer" />
        <span className="ops-glance-cant-tried">{`${tried}trying every ${CANT_READ_RETRY_MS / 1000} sec`}</span>
      </div>
      <p className="ops-glance-cant-note">
        Wren couldn’t open its transcript (moved or locked). Its state and tasks still come from the hook, so they stay live.
      </p>
    </div>
  );
}

/** The feed's place when the transcript can't be read (walk item 16): a hatched panel, so it never reads as an empty turn. */
function NoFeed() {
  return (
    <div className="ops-glance-nofeed">
      <EyeOffIcon size={40} />
      <strong className="ops-glance-nofeed-what">No feed: the transcript couldn’t be read</strong>
      <span className="ops-glance-nofeed-note">Not an empty turn. Open the session in the desktop app to see it.</span>
    </div>
  );
}

/**
 * A waiting session's open Ask (#75, board 7): what it wants and for how long, with one button to its open card. Allow
 * and Deny stay on the card, beside the whole command.
 */
function AskBanner({ ask, now, onOpen }: { ask: AskView; now: Date; onOpen: () => void }) {
  const wants = ask.kind === 'permission' ? toolWords(ask.tool).replace(/^Wants/, 'wants') : 'asks you a question';
  return (
    <div className="ops-glance-ask" role="group" aria-label="Waiting on you">
      <div className="ops-glance-ask-line">
        <HandIcon size={20} />
        <span className="ops-glance-ask-what">{`Waiting on you: ${wants}`}</span>
        <span className="ops-glance-ask-age">{`for ${ageOf(ask.openedAt, now)}`}</span>
        <span className="spacer" />
        <OpenToAnswer onOpen={onOpen} />
      </div>
      {/* Masked here, as the feed is: the open card shows the command whole, beside Allow. */}
      <p className="ops-glance-ask-text">{maskSecrets(ask.kind === 'permission' ? ask.text : plainText(ask.text))}</p>
      <p className="ops-glance-ask-note">Allow and Deny are on the Ask card. Nothing here answers it.</p>
    </div>
  );
}

/**
 * A coordinator's nested sessions (#75, board 10; walk item 17): the label on one line, its small text wrapping under it
 * if it must; each row one line, a spinner (Working) or a dot in its state's color, the title, the state and age at the
 * right, and a chevron. A Needs you row is amber. Each opens its own glance.
 */
function NestedList({ nested, now, onGlance }: { nested: { session: SessionView; repo: string }[]; now: Date; onGlance?: (sessionId: string, repo: string) => void }) {
  return (
    <section className="ops-glance-nested" aria-label="Nested sessions">
      <h3 className="ops-glance-tasks-head ops-glance-nested-head">
        Sessions it started
        <span className="ops-glance-tasks-count">{`${nested.length} · tap one for its glance`}</span>
      </h3>
      <ul aria-label="Sessions it started">
        {nested.map(({ session, repo }) => (
          <li key={session.id}>
            <button type="button" className="ops-glance-nested-row" data-state={session.state} onClick={() => onGlance?.(session.id, repo)}>
              {session.state === 'working' ? <RunningIcon size={17} /> : <span className="ops-glance-nested-dot" aria-hidden="true" />}
              <span className="ops-glance-nested-title">{sessionTitle(session)}</span>
              <span className="ops-glance-nested-state">{`${STATE_LABELS[session.state]} · ${ageOf(session.stateSince, now)}`}</span>
              <ChevronIcon size={18} />
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}

function ageOf(since: string, now: Date): string {
  return formatAge(now.getTime() - new Date(since).getTime());
}

/** The fewest milliseconds between two reads of one session's feed (#72). */
export const REREAD_MS = 2000;

/**
 * The session's feed: read when the glance opens, then again whenever the session's entry on the board changes, at
 * most once every 2 seconds (a change inside that waits for the 2 seconds to be up). Wren has no file watcher. A
 * reread keeps the feed on screen until its answer comes; one that can't reach Wren keeps the last feed. A transcript
 * that couldn't be read is tried again every 15 seconds too (walk item 16). With it, when the last answer came, on the
 * glance's own clock.
 */
function useFeed(session: SessionView, now: Date): { feed: FeedState; triedAt: number | null } {
  const [feed, setFeed] = useState<FeedState>('loading');
  const [triedAt, setTriedAt] = useState<number | null>(null);
  const version = JSON.stringify(session);
  const lastRead = useRef(0);
  const pending = useRef<ReturnType<typeof setTimeout> | null>(null);
  // Each read's number: an answer older than one already shown is dropped (review finding 7).
  const sent = useRef(0);
  const shown = useRef(0);
  const current = useRef(session.id);
  current.current = session.id;
  const clock = useRef(now);
  clock.current = now;
  const readNow = useRef<() => void>(() => {});

  useEffect(() => {
    lastRead.current = 0;
    setFeed('loading');
    setTriedAt(null);
    return () => {
      if (pending.current) clearTimeout(pending.current);
      pending.current = null;
    };
  }, [session.id]);

  useEffect(() => {
    const id = session.id;
    const read = () => {
      pending.current = null;
      lastRead.current = Date.now();
      const number = ++sent.current;
      void readGlance(id).then((answer) => {
        if (current.current !== id || number < shown.current) return;
        shown.current = number;
        setTriedAt(clock.current.getTime());
        setFeed((shown) => (answer === null && typeof shown === 'object' ? shown : (answer ?? 'failed')));
      });
    };
    readNow.current = read;
    if (pending.current) return;
    const wait = lastRead.current + REREAD_MS - Date.now();
    if (wait <= 0) read();
    else pending.current = setTimeout(read, wait);
    // The pending read is cleared only when the session itself changes (above), so a burst of changes still reads once.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [version]);

  const unreadable = typeof feed === 'object' && feed.status === 'unreadable';
  useEffect(() => {
    if (!unreadable) return;
    const timer = setInterval(() => {
      if (!pending.current) readNow.current();
    }, CANT_READ_RETRY_MS);
    return () => clearInterval(timer);
  }, [unreadable, session.id]);

  return { feed, triedAt };
}

/** Whether the running tool looks stuck, and the numbers the Now band says it with. */
interface Timing {
  stuck: boolean;
  /** How long the running tool usually takes; null with no tool running, or no usual time (D1). */
  usual: number | null;
  /** How long since the newest row; null with no row that says when. */
  quietMs: number | null;
}

/**
 * Stuck (#72, Design's pick; D1): a tool is running, no new rows for the quiet time, and, when it has a usual time,
 * past it. With fewer than 3 earlier runs there is no usual time, so the quiet time alone decides.
 */
function stuckOf(session: SessionView, feed: GlanceFeed | null, now: Date): Timing {
  const doing = session.state === 'working' ? (session.doing ?? null) : null;
  const items = feed?.items ?? [];
  const usual = doing && feed?.usualSeconds != null ? feed.usualSeconds : null;
  const newest = Math.max(...items.map((item) => (item.at ? new Date(item.at).getTime() : -Infinity)));
  const quietMs = Number.isFinite(newest) ? now.getTime() - newest : null;
  const stuck =
    doing !== null &&
    feed !== null &&
    quietMs !== null &&
    quietMs >= feed.quietSeconds * 1000 &&
    (usual === null || now.getTime() - new Date(doing.since).getTime() > usual * 1000);
  return { stuck, usual, quietMs };
}

/**
 * Now: the tool running and for how long, else what the session's state means; under it, how long that tool usually
 * takes (none without 3 earlier runs, D1), and Claude's latest words with how long ago. Stuck: the band's clock, its
 * line, "Said" and its border turn amber. A Your turn session's band says so, with its Ask's button (walk item 15).
 */
function NowBand({
  session,
  feed,
  now,
  showSaid,
  timing,
  onOpenAsk,
}: {
  session: SessionView;
  feed: GlanceFeed | null;
  now: Date;
  showSaid: boolean;
  timing: Timing;
  onOpenAsk: (() => void) | null;
}) {
  const doing = session.state === 'working' ? (session.doing ?? null) : null;
  const items = feed?.items ?? [];
  const said = [...items].reverse().find((item) => item.kind === 'narration' || item.kind === 'reply') ?? null;
  const { stuck, usual, quietMs } = timing;
  const usualWords = usual === null ? null : `usually about ${minutesOf(usual * 1000, true)}`;
  const quietWords = stuck ? `no new rows for ${formatAge(quietMs!)}` : null;
  const timeWords = usualWords ? (quietWords ? `${usualWords} · ${quietWords}` : `running · ${usualWords}`) : quietWords;
  return (
    <div className="ops-glance-now" role="group" aria-label="Now" data-stuck={stuck || undefined}>
      <div className="ops-glance-now-line">
        <span className="ops-glance-now-label">Now</span>
        {doing ? (
          <>
            <ToolIcon tool={doing.tool} size={19} />
            <span className="ops-glance-now-what">{doingWords(doing)}</span>
            <span className="ops-glance-now-time">
              <span className="ops-glance-now-clock">
                <RunningIcon size={17} />
                {elapsedClock(now.getTime() - new Date(doing.since).getTime())}
              </span>
              {timeWords && <span className="ops-glance-now-usual">{timeWords}</span>}
            </span>
          </>
        ) : (
          <>
            <span className="ops-glance-now-what" data-idle>
              {idleWords(session)}
            </span>
            {onOpenAsk && <OpenToAnswer onOpen={onOpenAsk} />}
          </>
        )}
      </div>
      {showSaid && said?.text && (
        <div className="ops-glance-said">
          <span className="ops-glance-said-label">{said.at ? saidWords(now.getTime() - new Date(said.at).getTime()) : 'Said'}</span>
          <span className="ops-glance-said-text">“{plainText(said.text)}”</span>
        </div>
      )}
    </div>
  );
}

/** "Said just now" under a minute, then "Said 4 min ago" (walk item 19). */
function saidWords(milliseconds: number): string {
  return milliseconds < 60_000 ? 'Said just now' : `Said ${minutesOf(milliseconds, false)} ago`;
}

/** The one way from a glance to an Ask's open card: outlined, so it is never taken for Allow (walk items 14, 15). */
function OpenToAnswer({ onOpen }: { onOpen: () => void }) {
  return (
    <button type="button" className="ops-glance-ask-open" onClick={onOpen}>
      Open to answer
      <ArrowRightIcon size={18} />
    </button>
  );
}

/** A running clock (walk item 12): "40 sec", "2 min 10 s", then "1 h 5 min". */
export function elapsedClock(milliseconds: number): string {
  const seconds = Math.max(0, Math.floor(milliseconds / 1000));
  if (seconds < 60) return `${seconds} sec`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)} min ${seconds % 60} s`;
  return formatAge(milliseconds);
}

/** Whole minutes: "2 min"; rounded for a usual time, else counted down, and never under 1 for a usual time. */
function minutesOf(milliseconds: number, round: boolean): string {
  const minutes = round ? Math.max(1, Math.round(milliseconds / 60_000)) : Math.max(0, Math.floor(milliseconds / 60_000));
  return `${minutes} min`;
}

function doingWords(doing: SessionDoing): string {
  return doing.target ?? toolWords(doing.tool);
}

function idleWords(session: SessionView): string {
  switch (session.state) {
    case 'working':
      return 'Between tools';
    case 'needsYou':
      return 'Waiting on you';
    case 'yourTurn':
      return 'Done, your turn';
    case 'ended':
      return 'Ended';
  }
}

/** The task list folded to one pill on a short strip (#76): "Task 4 of 7"; nothing when it keeps none. */
function TaskPill({ session }: { session: SessionView }) {
  const progress = taskProgress(session.tasks);
  if (!progress) return null;
  return <span className="ops-glance-task-pill">{`Task ${Math.min(progress.done + 1, progress.total)} of ${progress.total}`}</span>;
}

/** The feed needs at least this many pixels to be a readable stretch on the strip. */
export const STRIP_FEED_MIN = 320;

/**
 * How far the glance has to give way on a short strip (#76): 0, all of it; 1, no "Said" line; 2, the task list folded
 * to a pill too. Each step is taken only while the feed box is under {@link STRIP_FEED_MIN}; a resize starts again.
 */
function useStripFit(card: React.RefObject<HTMLElement | null>, layout: Layout, feed: FeedState): number {
  const [level, setLevel] = useState(0);
  const [size, setSize] = useState(0);
  useEffect(() => {
    const onResize = () => {
      setLevel(0);
      setSize((count) => count + 1);
    };
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, []);
  useLayoutEffect(() => {
    if (layout !== 'strip' || level >= 2) return;
    const box = card.current?.querySelector<HTMLElement>('.ops-glance-feed');
    if (box && box.clientHeight < STRIP_FEED_MIN) setLevel(level + 1);
  }, [card, layout, level, size, feed]);
  return layout === 'strip' ? level : 0;
}

/** The task list by name, done steps ticked and the current one marked; or a line saying it keeps none. */
function TaskList({ session }: { session: SessionView }) {
  const progress = taskProgress(session.tasks);
  return (
    <section className="ops-glance-tasks" aria-label="Task list">
      <h3 className="ops-glance-tasks-head">
        Tasks
        {progress && <span className="ops-glance-tasks-count">{`${progress.done} of ${progress.total} done`}</span>}
      </h3>
      {session.tasks && session.tasks.length > 0 ? (
        <ul aria-label="Tasks">
          {session.tasks.map((step, index) => (
            // Two steps can read alike: each keys on its place.
            <li key={index} className="ops-glance-task" data-status={step.status}>
              {step.status === 'completed' ? (
                <CheckIcon size={17} />
              ) : step.status === 'in_progress' ? (
                <RunningIcon size={17} />
              ) : (
                <span className="ops-glance-task-dot" aria-hidden="true" />
              )}
              <span>{step.content}</span>
            </li>
          ))}
        </ul>
      ) : (
        <p className="ops-glance-none">No task list.</p>
      )}
    </section>
  );
}

/** A stretch of the feed: one row, or a run of tool rows between two narration lines, folded into one line (#72). */
type Block = { kind: 'row'; item: GlanceItem; index: number } | { kind: 'run'; items: GlanceItem[]; index: number };

/** The feed's rows in order, each run of consecutive tool rows as one block. */
export function feedBlocks(items: GlanceItem[]): Block[] {
  const blocks: Block[] = [];
  items.forEach((item, index) => {
    const last = blocks.at(-1);
    if (item.kind !== 'tool') blocks.push({ kind: 'row', item, index });
    else if (last?.kind === 'run') last.items.push(item);
    else blocks.push({ kind: 'run', items: [item], index });
  });
  return blocks;
}

const RUN_WORDS: [ToolKind, string, string, string][] = [
  ['read', 'read', 'file', 'files'],
  ['edit', 'edited', 'file', 'files'],
  ['search', 'searched', 'pattern', 'patterns'],
  ['page', 'opened', 'page', 'pages'],
  ['command', 'ran', 'command', 'commands'],
  ['agent', 'started', 'subagent', 'subagents'],
  ['other', 'used', 'tool', 'tools'],
];

/** A run's folded line: counts by kind, "Read 2 files, ran 1 command". */
export function runWords(items: GlanceItem[]): string {
  const words = RUN_WORDS.flatMap(([kind, verb, one, many]) => {
    const count = items.filter((item) => toolKind(item.tool ?? '') === kind).length;
    return count === 0 ? [] : [`${verb} ${count} ${count === 1 ? one : many}`];
  }).join(', ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/**
 * The feed, in its own scrolling box. New rows show at the bottom; scrolled up, the box holds still and a "New
 * activity" pill says how many came, scrolling down on a click (#72).
 */
function FeedBox({ feed, session, now, stuck }: { feed: FeedState; session: SessionView; now: Date; stuck: boolean }) {
  const sessionId = session.id;
  const box = useRef<HTMLDivElement>(null);
  const atBottom = useRef(true);
  const shown = useRef<GlanceItem[] | null>(null);
  const [fresh, setFresh] = useState(0);
  const items = typeof feed === 'object' && feed.status === 'ok' ? feed.items : null;

  useEffect(() => {
    atBottom.current = true;
    shown.current = null;
    setFresh(0);
  }, [sessionId]);

  useLayoutEffect(() => {
    const element = box.current;
    if (!element || !items) return;
    const before = shown.current;
    shown.current = items;
    if (before !== null && JSON.stringify(before) === JSON.stringify(items)) return;
    if (before === null || atBottom.current) element.scrollTop = element.scrollHeight;
    else {
      // Only rows written after the newest one shown are new: a tool finishing isn't (review finding 6).
      const newest = Math.max(...before.map((item) => (item.at ? Date.parse(item.at) : -Infinity)));
      const added = Number.isFinite(newest)
        ? items.filter((item) => item.at !== null && Date.parse(item.at) > newest).length
        : Math.max(0, items.length - before.length);
      if (added > 0) setFresh((count) => count + added);
    }
  }, [items]);

  const toBottom = () => {
    const element = box.current;
    if (element) element.scrollTop = element.scrollHeight;
    atBottom.current = true;
    setFresh(0);
  };

  return (
    <div className="ops-glance-feed-wrap">
      <div
        ref={box}
        className="ops-glance-feed"
        role="region"
        tabIndex={0}
        aria-label="Feed"
        data-stuck={stuck || undefined}
        onScroll={(event) => {
          const element = event.currentTarget;
          atBottom.current = element.scrollHeight - element.scrollTop - element.clientHeight < 24;
          if (atBottom.current) setFresh(0);
        }}
      >
        <Feed feed={feed} session={session} now={now} />
      </div>
      {fresh > 0 && (
        <button type="button" className="ops-glance-pill" onClick={toBottom}>
          New activity ↓ {fresh} {fresh === 1 ? 'row' : 'rows'}
        </button>
      )}
    </div>
  );
}

function Feed({ feed, session, now }: { feed: FeedState; session: SessionView; now: Date }) {
  // Runs Mike opened or closed by hand, by their first row (stable across rereads and the 100-row cut); any other is open
  // only when it is the newest while Working.
  const [toggled, setToggled] = useState<Map<string, boolean>>(new Map());
  const working = session.state === 'working';
  if (feed === 'loading') return <p className="ops-glance-none">Reading the transcript…</p>;
  if (feed === 'failed') return <p className="ops-glance-none">Couldn’t reach Wren to read this turn.</p>;
  if (feed === 'gone') return <p className="ops-glance-none">This session has left the board.</p>;
  if (feed.status === 'unreadable') return null;
  // The prompt is in the header (walk item 11), so the feed starts with what Claude did.
  const rows = feed.items.filter((item) => item.kind !== 'prompt');
  const blocks = feedBlocks(rows);
  const newestRun = [...blocks].reverse().find((block) => block.kind === 'run')?.index;
  // The newest tool still running keeps the Now band's clock (walk item 12); any other running row, its own start.
  const newestRunning = working ? [...rows].reverse().find((item) => item.kind === 'tool' && !item.done) : undefined;
  const clockOf = (item: GlanceItem): string | null => {
    const since = item === newestRunning && session.doing ? session.doing.since : item.at;
    return since ? elapsedClock(now.getTime() - new Date(since).getTime()) : null;
  };
  return (
    <>
      {feed.earlierCut && <p className="ops-glance-earlier">Earlier rows not shown</p>}
      {rows.length === 0 ? (
        <p className="ops-glance-none">Nothing in this turn yet.</p>
      ) : (
        <ul className="ops-glance-rows" aria-label="This turn">
          {blocks.map((block) =>
            // Rows have no ids, and the feed is read whole each time: each keys on its place.
            block.kind === 'row' ? (
              <FeedRow key={block.index} item={block.item} />
            ) : (
              <RunBlock
                key={block.index}
                items={block.items}
                open={toggled.get(runKey(block.items)) ?? (working && block.index === newestRun)}
                onToggle={(open) => setToggled((current) => new Map(current).set(runKey(block.items), open))}
                working={working}
                clockOf={clockOf}
              />
            ),
          )}
        </ul>
      )}
    </>
  );
}

/** What names a run across rereads: its first row's time, tool and label. */
function runKey(items: GlanceItem[]): string {
  const first = items[0];
  return `${first.at ?? ''}|${first.tool ?? ''}|${first.label ?? ''}`;
}

/** A run of tool rows: one grey line with its counts, opening to each row. */
function RunBlock({
  items,
  open,
  onToggle,
  working,
  clockOf,
}: {
  items: GlanceItem[];
  open: boolean;
  onToggle: (open: boolean) => void;
  working: boolean;
  clockOf: (item: GlanceItem) => string | null;
}) {
  const words = runWords(items);
  return (
    <li className="ops-glance-run" data-open={open || undefined}>
      <button type="button" className="ops-glance-run-line" aria-expanded={open} onClick={() => onToggle(!open)}>
        {open ? <ChevronDownIcon size={17} /> : <ChevronIcon size={17} />}
        <span className="ops-glance-run-words">{words}</span>
        <span className="ops-glance-run-count">{`${items.length} ${items.length === 1 ? 'row' : 'rows'}`}</span>
      </button>
      {open && (
        <ul className="ops-glance-run-rows" aria-label={words}>
          {items.map((item, index) => (
            <ToolRow key={index} item={item} running={working && !item.done} clock={working && !item.done ? clockOf(item) : null} />
          ))}
        </ul>
      )}
    </li>
  );
}

/** A narration line or the reply, in a box the feed's full width; only its words are capped for reading (walk item 13). */
function FeedRow({ item }: { item: GlanceItem }) {
  switch (item.kind) {
    case 'prompt':
      // The prompt is in the header (walk item 11); the feed never shows it.
      return null;
    case 'narration':
    case 'reply':
      return (
        <li className="ops-glance-row" data-kind={item.kind}>
          <span className="ops-glance-row-text">{plainText(item.text ?? '')}</span>
        </li>
      );
    case 'tool':
      return <ToolRow item={item} running={false} clock={null} />;
  }
}

/** One tool row: its icon, then its label; while it runs, a spinner and its clock at the row's right end (walk item 12). */
function ToolRow({ item, running, clock }: { item: GlanceItem; running: boolean; clock: string | null }) {
  return (
    <li className="ops-glance-row" data-kind="tool" data-tool={item.tool ?? undefined} data-running={running || undefined}>
      <ToolIcon tool={item.tool ?? ''} size={17} />
      <span className="visually-hidden">{`${toolVerb(item.tool ?? '')} `}</span>
      <span className="ops-glance-tool-label">{item.label ?? toolWords(item.tool)}</span>
      {running && (
        <span className="ops-glance-tool-running">
          <RunningIcon size={15} />
          {clock}
          <span className="visually-hidden"> running</span>
        </span>
      )}
    </li>
  );
}

type ToolKind = 'command' | 'read' | 'edit' | 'search' | 'page' | 'agent' | 'other';

function toolKind(tool: string): ToolKind {
  if (tool === 'Bash' || tool === 'PowerShell') return 'command';
  if (tool === 'Read') return 'read';
  if (tool === 'Edit' || tool === 'Write' || tool === 'MultiEdit' || tool === 'NotebookEdit') return 'edit';
  if (tool === 'Grep' || tool === 'Glob' || tool === 'WebSearch') return 'search';
  if (tool === 'WebFetch' || tool.endsWith('__navigate') || tool.endsWith('preview_start')) return 'page';
  if (tool === 'Agent' || tool === 'Task') return 'agent';
  return 'other';
}

/** The word a screen reader hears before a row's label; the icon says it on screen. */
function toolVerb(tool: string): string {
  switch (toolKind(tool)) {
    case 'command':
      return 'Ran';
    case 'read':
      return 'Read';
    case 'edit':
      return 'Edited';
    case 'search':
      return 'Searched';
    case 'page':
      return 'Opened';
    case 'agent':
      return 'Started';
    case 'other':
      return 'Used';
  }
}

function ToolIcon({ tool, size }: { tool: string; size: number }): ReactNode {
  switch (toolKind(tool)) {
    case 'command':
      return <TerminalIcon size={size} />;
    case 'read':
      return <FileIcon size={size} />;
    case 'edit':
      return <PencilIcon size={size} />;
    case 'search':
      return <SearchIcon size={size} />;
    case 'page':
      return <GlobeIcon size={size} />;
    case 'agent':
      return <BranchIcon size={size} />;
    case 'other':
      return <ArrowRightIcon size={size} />;
  }
}
