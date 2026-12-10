import { useEffect, useRef, useState, type ReactNode } from 'react';
import { ArrowRightIcon, CheckIcon, CrossIcon, FileIcon, GlobeIcon, PencilIcon, RunningIcon, SearchIcon, TerminalIcon } from './icons';
import { readGlance, type GlanceFeed, type GlanceItem } from './opsApi';
import { plainText, sessionTitle } from './opsModel';
import { toolWords } from './asksModel';
import { STATE_LABELS, taskProgress, type SessionDoing, type SessionView } from './sessionBoard';
import { formatAge } from './time';

/** What the feed is while open: being read, read, unknown to Wren, or Wren couldn't be reached. */
type FeedState = 'loading' | GlanceFeed | 'gone' | 'failed';

/**
 * A session's glance (#70, board 1 of Design's pick): what it is doing, over the whole Ops window in the open card's
 * frame. At the top its title, repo, branch, state and age; the Now band with the tool running and Claude's latest
 * narration; the task list on the left and the current turn's feed beside it. The headline comes from the board
 * stream; the feed is read once from Wren, by session id. It answers nothing. Closes on X or Esc; focus starts on Close.
 */
export function Glance({ session, repo, now, onClose }: { session: SessionView; repo: string; now: Date; onClose: () => void }) {
  const card = useRef<HTMLElement>(null);
  const close = useRef<HTMLButtonElement>(null);
  const feed = useFeed(session.id);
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

  const items = typeof feed === 'object' ? feed.items : [];
  const said = [...items].reverse().find((item) => item.kind === 'narration' || item.kind === 'reply')?.text ?? null;

  return (
    <div className="ops-open-cover">
      <section ref={card} className="ops-glance" role="dialog" aria-modal="true" aria-label={`Glance: ${title}`} data-state={session.state}>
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
            <span className="ops-glance-branch">{session.branch || 'detached'}</span>
          </div>
        </header>
        <NowBand session={session} said={said} now={now} />
        <div className="ops-glance-body">
          <TaskList session={session} />
          <div className="ops-glance-feed" tabIndex={0} aria-label="Feed">
            <Feed feed={feed} />
          </div>
        </div>
      </section>
    </div>
  );
}

function ageOf(since: string, now: Date): string {
  return formatAge(now.getTime() - new Date(since).getTime());
}

/** The session's feed, read once when the glance opens (live rereads come with #72). */
function useFeed(sessionId: string): FeedState {
  const [feed, setFeed] = useState<FeedState>('loading');
  useEffect(() => {
    let current = true;
    setFeed('loading');
    void readGlance(sessionId).then((read) => {
      if (current) setFeed(read ?? 'failed');
    });
    return () => {
      current = false;
    };
  }, [sessionId]);
  return feed;
}

/** Now: the tool running and for how long, else what the session's state means; under it, Claude's latest words. */
function NowBand({ session, said, now }: { session: SessionView; said: string | null; now: Date }) {
  const doing = session.state === 'working' ? session.doing : null;
  return (
    <div className="ops-glance-now" role="group" aria-label="Now">
      <div className="ops-glance-now-line">
        <span className="ops-glance-now-label">Now</span>
        {doing ? (
          <>
            <ToolIcon tool={doing.tool} size={19} />
            <span className="ops-glance-now-what">{doingWords(doing)}</span>
            <span className="ops-glance-now-clock">
              <RunningIcon size={17} />
              {ageOf(doing.since, now)}
            </span>
          </>
        ) : (
          <span className="ops-glance-now-what" data-idle>
            {idleWords(session)}
          </span>
        )}
      </div>
      {said && (
        <div className="ops-glance-said">
          <span className="ops-glance-said-label">Said</span>
          <span className="ops-glance-said-text">“{plainText(said)}”</span>
        </div>
      )}
    </div>
  );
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
      return 'Finished its turn: your move';
    case 'ended':
      return 'Ended';
  }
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

function Feed({ feed }: { feed: FeedState }) {
  if (feed === 'loading') return <p className="ops-glance-none">Reading the transcript…</p>;
  if (feed === 'failed') return <p className="ops-glance-none">Couldn’t reach Wren to read this turn.</p>;
  if (feed === 'gone') return <p className="ops-glance-none">This session has left the board.</p>;
  if (feed.status === 'unreadable')
    return <p className="ops-glance-cant">Can’t read this session’s transcript, so its turn can’t show here.</p>;
  return (
    <>
      {feed.earlierCut && <p className="ops-glance-earlier">Earlier rows not shown</p>}
      {feed.items.length === 0 ? (
        <p className="ops-glance-none">Nothing in this turn yet.</p>
      ) : (
        <ul className="ops-glance-rows" aria-label="This turn">
          {feed.items.map((item, index) => (
            // Rows have no ids, and the feed is read whole each time: each keys on its place.
            <FeedRow key={index} item={item} />
          ))}
        </ul>
      )}
    </>
  );
}

function FeedRow({ item }: { item: GlanceItem }) {
  switch (item.kind) {
    case 'prompt':
      return (
        <li className="ops-glance-row" data-kind="prompt" data-quiet={item.quiet || undefined}>
          {item.quiet || item.text === null ? (
            'Message from another session'
          ) : (
            <>
              <span className="ops-glance-you">You:</span> {item.text}
            </>
          )}
        </li>
      );
    case 'narration':
    case 'reply':
      return (
        <li className="ops-glance-row" data-kind={item.kind}>
          {plainText(item.text ?? '')}
        </li>
      );
    case 'tool':
      return (
        <li className="ops-glance-row" data-kind="tool" data-tool={item.tool ?? undefined}>
          <ToolIcon tool={item.tool ?? ''} size={17} />
          <span className="visually-hidden">{`${toolVerb(item.tool ?? '')} `}</span>
          <span className="ops-glance-tool-label">{item.label ?? toolWords(item.tool)}</span>
        </li>
      );
  }
}

type ToolKind = 'command' | 'read' | 'edit' | 'search' | 'page' | 'other';

function toolKind(tool: string): ToolKind {
  if (tool === 'Bash' || tool === 'PowerShell') return 'command';
  if (tool === 'Read') return 'read';
  if (tool === 'Edit' || tool === 'Write' || tool === 'MultiEdit' || tool === 'NotebookEdit') return 'edit';
  if (tool === 'Grep' || tool === 'Glob' || tool === 'WebSearch') return 'search';
  if (tool === 'WebFetch' || tool.endsWith('__navigate') || tool.endsWith('preview_start')) return 'page';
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
    case 'other':
      return <ArrowRightIcon size={size} />;
  }
}
