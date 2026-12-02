import { useState, type ReactNode } from 'react';
import { CheckIcon, ChevronIcon, CrossIcon, ExternalIcon, InfoIcon, RunningIcon, StaleIcon } from './icons';
import {
  SHOWN_LABELS,
  STAGES,
  isStale,
  issueUrl,
  sessionTitle,
  shownSince,
  type ActionsData,
  type ActionsRun,
  type Feed,
  type OpsFeeds,
  type PipelineRun,
  type PipelineStage,
  type RepoActivity,
  type ShownSession,
  type ShownState,
  type WorkItem,
} from './opsModel';
import { taskProgress, type Board, type SourceView } from './sessionBoard';
import { accountHref, type OpsCantRead, type OpsPointer, type Provider } from './settingsModel';
import { TIME_ZONE, formatAge, formatClock } from './time';

/** The anchor a failure pop-up links to: /ops#session-<id>. */
export function sessionAnchor(sessionId: string): string {
  return `session-${sessionId}`;
}

const ageSince = (iso: string, now: Date) => formatAge(now.getTime() - new Date(iso).getTime());

/** A relative age with the exact Central time on hover. */
export function Age({ since, now, suffix = '', className = 'ops-age' }: { since: string; now: Date; suffix?: string; className?: string }) {
  return (
    <time className={className} dateTime={since} title={`Since ${formatClock(new Date(since))}`}>
      {ageSince(since, now)}
      {suffix}
    </time>
  );
}

export function StateBadge({ shown }: { shown: ShownState }) {
  return (
    <span className="ops-badge" data-state={shown}>
      {shown === 'working' && <RunningIcon size={13} />}
      {shown === 'failed' && <CrossIcon size={13} />}
      {SHOWN_LABELS[shown]}
    </span>
  );
}

/** What the repo needs, and for how long: "Needs you · 14 min", "Turn failed · 2 min ago". */
export function NeedLine({ activity, now }: { activity: RepoActivity; now: Date }) {
  const { lead, need } = activity;
  const since = shownSince(lead);
  return (
    <span className="ops-need" data-need={need}>
      {SHOWN_LABELS[need]} · <Age since={since} now={now} className="ops-need-age" suffix={need === 'failed' ? ' ago' : ''} />
      {lead.session.lastKnown && ', last known'}
    </span>
  );
}

/** The line under a session's title: what it asks, what failed, what Claude said, or its branch. */
function sessionDetail(item: ShownSession, now: Date): string {
  const { session, shown, failure } = item;
  if (shown === 'needsYou') {
    const ask = session.request;
    // The command itself is in the amber box under the row, so it is shown once.
    if (!ask?.tool) return 'Asks permission';
    return `Wants to use ${ask.tool}${ask.detail ? ':' : ''}`;
  }
  if (shown === 'failed') return failure?.message ?? failure?.error ?? 'The turn stopped on an error.';
  const said = shown === 'yourTurn' && session.lastMessage ? `“${session.lastMessage}”` : session.branch || 'detached';
  return session.lastKnown ? `Last known, ${ageSince(session.lastEventAt, now)} ago · ${said}` : said;
}

/** One session: its state, what it's called, its detail line, and on the right its age, steps and subagents. */
export function SessionRow({ item, now, children }: { item: ShownSession; now: Date; children?: ReactNode }) {
  const { session, shown } = item;
  const progress = taskProgress(session.tasks);
  const title = sessionTitle(session);
  const detail = sessionDetail(item, now);

  return (
    <li id={sessionAnchor(session.id)} className="ops-session" data-state={shown} data-last-known={session.lastKnown || undefined} tabIndex={-1}>
      <div className="ops-session-line">
        <StateBadge shown={shown} />
        <div className="ops-session-text">
          <span className="ops-session-title" title={title}>
            {title}
          </span>
          <span className="ops-session-detail" title={detail}>
            {detail}
          </span>
        </div>
        <div className="ops-session-meta">
          <Age since={shownSince(item)} now={now} />
          {progress && (
            <span className="ops-steps">
              {progress.done} of {progress.total} steps
            </span>
          )}
          {session.subagents > 0 && (
            <span className="ops-subagents">
              {session.subagents} {session.subagents === 1 ? 'subagent' : 'subagents'}
            </span>
          )}
        </div>
      </div>
      {children}
    </li>
  );
}

/** The command a Needs you session asks to run, whole, in an amber box. */
export function RequestBlock({ item }: { item: ShownSession }) {
  const detail = item.shown === 'needsYou' ? item.session.request?.detail : null;
  if (!detail) return null;
  return <div className="ops-request">{detail}</div>;
}

/** A piece of work: its branch, its GitHub issue, and its Airtable ticket when the issue names one. */
export function WorkLinks({ repo, work, showBranch = true }: { repo: string; work: WorkItem; showBranch?: boolean }) {
  return (
    <div className="ops-work">
      {showBranch && <span className="ops-branch">{work.branch || 'detached'}</span>}
      {(work.issue !== null || work.airtable) && (
        <div className="ops-links">
          {work.issue !== null && (
            <a className="ops-link" href={issueUrl(repo, work.issue)} target="_blank" rel="noreferrer" title="From the branch name">
              <span className="ops-link-kind">GitHub issue</span>#{work.issue}
              <ExternalIcon size={13} />
            </a>
          )}
          {work.airtable && (
            <a className="ops-link" href={work.airtable.url} target="_blank" rel="noreferrer">
              <span className="ops-link-kind">Airtable</span>
              {work.airtable.id}
              {work.airtable.fromParent !== null && <span className="ops-link-from">from parent #{work.airtable.fromParent}</span>}
              <ExternalIcon size={13} />
            </a>
          )}
        </div>
      )}
    </div>
  );
}

/** A section's small caps label and how fresh its source is. */
export function SectionHead({ label, children }: { label: string; children?: ReactNode }) {
  return (
    <div className="ops-section-head">
      <h4 className="ops-section-label">{label}</h4>
      {children}
    </div>
  );
}

/** "live", or how the session source is off: degraded, broken, or the stream lost. */
export function SessionsFreshness({ source, lostSince }: { source: SourceView; lostSince: Date | null }) {
  if (lostSince) return <span className="ops-fresh" data-fresh="stale">lost at {formatClock(lostSince)}</span>;
  if (source.status === 'ok') return <span className="ops-fresh">live</span>;
  return (
    <span className="ops-fresh" data-fresh="stale">
      {source.status}
    </span>
  );
}

export function FeedFreshness({ feed, now, prefix = 'read' }: { feed: Feed<unknown>; now: Date; prefix?: string }) {
  if (feed.status === 'notConnected') return <span className="ops-fresh" data-fresh="none">Not connected yet</span>;
  const stale = isStale(feed, now);
  return (
    <span className="ops-fresh" data-fresh={stale ? 'stale' : undefined} title={`Read at ${formatClock(new Date(feed.readAt))}`}>
      {prefix} {ageSince(feed.readAt, now)} ago
    </span>
  );
}

/** A section whose source isn't built yet: the layout, saying so, never sample data. */
function NotConnected() {
  return <p className="ops-not-connected">Not connected yet</p>;
}

const steps = (run: ActionsRun) => (run.step ? `${run.step.name}, step ${run.step.number} of ${run.step.total}` : run.workflow);
const seconds = (value: number) => {
  const minutes = Math.floor(value / 60);
  const rest = value % 60;
  return minutes === 0 ? `${rest} sec` : rest === 0 ? `${minutes} min` : `${minutes} min ${rest} sec`;
};

/** One GitHub Actions run: failed (with its message), running or queued. */
function ActionsRunRow({ run, now }: { run: ActionsRun; now: Date }) {
  const started = ageSince(run.startedAt, now);
  const elapsed = (now.getTime() - new Date(run.startedAt).getTime()) / 1000;
  const slow = run.status === 'running' && run.usualSeconds && elapsed > run.usualSeconds * 2 ? Math.floor(elapsed / run.usualSeconds) : 0;
  const branch = run.branch.match(/^issue-\d+/)?.[0] ?? run.branch;

  return (
    <li className="ops-run" data-status={run.status}>
      <span className="ops-run-icon">
        {run.status === 'failed' ? <CrossIcon size={15} /> : run.status === 'running' ? <RunningIcon size={15} /> : <span className="ops-hollow" />}
      </span>
      <div className="ops-run-text">
        <span className="ops-run-title">
          {run.status === 'failed' ? `Failed at ${steps(run)}` : run.status === 'queued' ? 'Queued, waiting for a runner' : steps(run)}
        </span>
        <span className="ops-run-meta">
          {run.workflow} · {branch} ·{' '}
          {run.status === 'failed'
            ? `${started} ago${run.ranSeconds !== null ? ` · ran ${seconds(run.ranSeconds)}` : ''}`
            : run.status === 'queued'
              ? `queued ${started} ago`
              : `started ${started} ago${run.usualSeconds ? ` · usually ${seconds(run.usualSeconds)}` : ''}`}
        </span>
        {slow > 1 && <span className="ops-run-slow">{slow}× slower than usual</span>}
      </div>
      {run.status === 'failed' && run.failure && <div className="ops-run-failure">{run.failure}</div>}
    </li>
  );
}

/** The red status a section shows in its head when its account is broken, so Ops can't read it. */
function CantReadHead({ cantRead }: { cantRead: OpsCantRead }) {
  return (
    <span className="ops-cant-read">
      <CrossIcon size={12} />
      {cantRead.status}
    </span>
  );
}

export function ActionsSection({ feed, now, cantRead }: { feed: Feed<ActionsData>; now: Date; cantRead?: OpsCantRead }) {
  if (cantRead) {
    return (
      <section className="ops-section" aria-label="GitHub Actions">
        <SectionHead label="GitHub Actions">
          <CantReadHead cantRead={cantRead} />
        </SectionHead>
        <p className="ops-cant-read-detail">{cantRead.detail}</p>
      </section>
    );
  }
  return (
    <section className="ops-section" aria-label="GitHub Actions">
      <SectionHead label="GitHub Actions">
        {/* Not connected says so once, in the section's body. */}
        {feed.status === 'connected' && <FeedFreshness feed={feed} now={now} />}
      </SectionHead>
      {feed.status === 'notConnected' ? (
        <NotConnected />
      ) : (
        <ul className="ops-runs">
          {feed.data.runs.map((run) => (
            <ActionsRunRow key={`${run.workflow}-${run.branch}-${run.startedAt}`} run={run} now={now} />
          ))}
          {feed.data.passed && (
            <li className="ops-run" data-status="passed">
              <span className="ops-run-icon">
                <CheckIcon size={14} />
              </span>
              <div className="ops-run-text">
                <span className="ops-run-title">
                  {feed.data.passed.count} {feed.data.passed.count === 1 ? 'run' : 'runs'} passed
                </span>
                <span className="ops-run-meta">{feed.data.passed.branch}</span>
              </div>
            </li>
          )}
          {feed.data.runs.length === 0 && !feed.data.passed && <li className="ops-none">No recent runs</li>}
        </ul>
      )}
    </section>
  );
}

const STAGE_WORDS: Record<PipelineStage['state'], string> = {
  done: 'Done',
  running: 'Deploying',
  waiting: 'Waiting on you',
  failed: 'Failed',
  notStarted: 'Not started',
  notReached: 'Not reached',
};

function StageCell({ stage }: { stage: PipelineStage }) {
  const time = stage.seconds !== null ? formatAge(stage.seconds * 1000) : null;
  const words = stage.state === 'done' ? (time ?? 'Done') : time && ['running', 'waiting', 'failed'].includes(stage.state) ? `${STAGE_WORDS[stage.state]}, ${time}` : STAGE_WORDS[stage.state];
  return (
    <div className="ops-stage">
      <span className="ops-stage-name">{stage.name}</span>
      <div className="ops-stage-box" data-state={stage.state}>
        {stage.state === 'done' && <CheckIcon size={13} />}
        {stage.state === 'running' && <RunningIcon size={13} />}
        {stage.state === 'failed' && <CrossIcon size={13} />}
        {stage.state === 'waiting' && <span className="ops-dot" />}
        {(stage.state === 'notStarted' || stage.state === 'notReached') && <span className="ops-hollow" />}
        <span>{words}</span>
      </div>
    </div>
  );
}

/** One pipeline run: its name, change and commit, then its five stages. */
export function PipelineRunView({ run, now }: { run: PipelineRun; now: Date }) {
  const byName = new Map(run.stages.map((stage) => [stage.name, stage]));
  return (
    <div className="ops-pipeline">
      <span className="ops-pipeline-name">{run.name}</span>
      <span className="ops-pipeline-meta">
        {run.title} · {run.commit} · started {ageSince(run.startedAt, now)} ago
      </span>
      <div className="ops-stages">
        {STAGES.map((name) => (
          <StageCell key={name} stage={byName.get(name) ?? { name, state: 'notReached', seconds: null }} />
        ))}
      </div>
    </div>
  );
}

export function PipelineSection({ feed, now, cantRead }: { feed: Feed<PipelineRun[]>; now: Date; cantRead?: OpsCantRead }) {
  if (cantRead) {
    return (
      <section className="ops-section" aria-label="Pipeline">
        <SectionHead label="Pipeline">
          <CantReadHead cantRead={cantRead} />
        </SectionHead>
        <p className="ops-cant-read-detail">{cantRead.detail}</p>
      </section>
    );
  }
  return (
    <section className="ops-section" aria-label="Pipeline">
      <SectionHead label="Pipeline">
        {feed.status === 'connected' && <FeedFreshness feed={feed} now={now} prefix="AWS," />}
      </SectionHead>
      {feed.status === 'notConnected' ? (
        <NotConnected />
      ) : feed.data.length === 0 ? (
        <p className="ops-none">Nothing deploying</p>
      ) : (
        feed.data.map((run) => <PipelineRunView key={run.name} run={run} now={now} />)
      )}
    </section>
  );
}

/** One pill per source and how fresh it is; a stale one is drawn dashed with the clock. */
export function SourcePills({ board, lostSince, feeds, now, pointer }: { board: Board; lostSince: Date | null; feeds: OpsFeeds; now: Date; pointer?: OpsPointer | null }) {
  const sessionsOff = lostSince !== null || board.source.status !== 'ok';
  const sessionsText = lostSince ? `lost at ${formatClock(lostSince)}` : board.source.status === 'ok' ? 'live' : board.source.status;
  const pills: { name: string; text: string; tone: 'live' | 'stale' | 'none' }[] = [
    { name: 'Sessions', text: sessionsText, tone: sessionsOff ? 'stale' : 'live' },
    ...(
      [
        ['Local git', feeds.localGit, 'live'],
        ['GitHub', feeds.github, 'read'],
        ['AWS', feeds.aws, ''],
      ] as const
    ).map(([name, feed, word]) => {
      if (feed.status === 'notConnected') return { name, text: 'not connected yet', tone: 'none' as const };
      const age = `${ageSince(feed.readAt, now)} ago`;
      return { name, text: word === 'read' ? `read ${age}` : age, tone: isStale(feed, now) ? ('stale' as const) : ('live' as const) };
    }),
  ];

  const brokenPills = (name: string) => {
    const provider: Provider | null = name === 'GitHub' ? 'github' : name === 'AWS' ? 'aws' : null;
    return provider ? (pointer?.pills.filter((pill) => pill.provider === provider) ?? []) : [];
  };

  return (
    <ul className="ops-sources" aria-label="Sources">
      {pills.flatMap((pill) => {
        const broken = brokenPills(pill.name);
        // A provider with a broken account has no freshness to show: one red pill per broken account, linking to it.
        if (broken.length > 0) {
          return broken.map((item) => (
            <li key={item.accountId} className="ops-source" data-tone="broken">
              <a href={accountHref(item.accountId)}>
                <CrossIcon size={13} />
                {item.text}
                <ChevronIcon size={13} />
              </a>
            </li>
          ));
        }
        return [
          <li key={pill.name} className="ops-source" data-tone={pill.tone}>
            {pill.tone === 'stale' ? <StaleIcon size={13} /> : <span className="ops-source-dot" />}
            {pill.name} · {pill.text}
          </li>,
        ];
      })}
    </ul>
  );
}

/** Says when the board can't be fully trusted, never leaving it to look like "no sessions". */
export function SourceNotices({ source, streamDown }: { source: SourceView; streamDown: boolean }) {
  const since = source.since ? ` since ${formatClock(new Date(source.since))}` : '';
  return (
    <>
      {source.status === 'broken' && (
        <p role="alert" className="ops-notice" data-tone="broken">
          <strong>Session source broken{since}.</strong> Wren is getting session events it can’t read; the hook format may have changed.
          Sessions shown are as last understood.
        </p>
      )}
      {source.status === 'degraded' && (
        <p role="status" className="ops-notice" data-tone="degraded">
          <strong>Session source degraded{since}.</strong> Wren can’t read Claude Code’s session files, so crashed sessions only leave
          the board by time.
        </p>
      )}
      {streamDown && (
        <p role="status" className="ops-notice" data-tone="degraded">
          Lost the live session feed; showing the board as it was. Reconnecting…
        </p>
      )}
    </>
  );
}

/** Where "Hide for today" is remembered, in this browser only: the Central day it was pressed. */
export const POINTER_HIDDEN_KEY = 'wren:ops-pointer-hidden';

const centralDay = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit', timeZone: TIME_ZONE });

// Storage can be missing or blocked (a private window, cleared site data); the line then just comes back.
function hiddenToday(now: Date): boolean {
  try {
    return localStorage.getItem(POINTER_HIDDEN_KEY) === centralDay.format(now);
  } catch {
    return false;
  }
}

function hideForToday(now: Date) {
  try {
    localStorage.setItem(POINTER_HIDDEN_KEY, centralDay.format(now));
  } catch {
    // Nothing to do: it is hidden until the page is read again.
  }
}

/**
 * One line under the summary bar when an account is broken: what Ops can't show and where to fix it. "Hide for
 * today" holds until midnight in Central, so a broken account is mentioned again tomorrow.
 */
export function PointerLine({ pointer, now }: { pointer: OpsPointer | null; now: Date }) {
  const [hidden, setHidden] = useState(() => hiddenToday(now));
  if (!pointer?.line || hidden) return null;
  return (
    <div className="ops-pointer" role="status">
      <InfoIcon size={16} />
      <span className="ops-pointer-text">{pointer.line.text}</span>
      <div className="spacer" />
      <a href={accountHref(pointer.line.accountId)} className="ops-pointer-open">
        Open Settings
      </a>
      <button
        type="button"
        className="ops-pointer-hide"
        onClick={() => {
          hideForToday(now);
          setHidden(true);
        }}
      >
        Hide for today
      </button>
    </div>
  );
}
