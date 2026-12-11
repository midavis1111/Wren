import { useState, type ReactNode } from 'react';
import { DeployLine } from './DeployLine';
import { CheckIcon, ChevronIcon, CrossIcon, ExternalIcon, InfoIcon, RunningIcon, StaleIcon } from './icons';
import {
  SHOWN_LABELS,
  isStale,
  issueUrl,
  sessionTitle,
  shownSince,
  type ActionsData,
  type ActionsRun,
  type Feed,
  type LocalGitFolder,
  type LocalGitRepo,
  type OpsFeeds,
  type PipelineData,
  type PipelineRun,
  type PipelineStage,
  type RepoActivity,
  type ShownSession,
  type ShownState,
  type WorkItem,
  plainText,
} from './opsModel';
import { USER_QUESTION_TOOL, toolWords } from './asksModel';
import { taskProgress, type Board, type SourceView } from './sessionBoard';
import { accountHref, repoSettingsHref, type OpsCantRead, type OpsPointer, type Provider } from './settingsModel';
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
    if (ask.tool === USER_QUESTION_TOOL) return 'Has a question';
    return `${toolWords(ask.tool)}${ask.detail ? ':' : ''}`;
  }
  if (shown === 'failed') return failure?.message ? plainText(failure.message) : (failure?.error ?? 'The turn stopped on an error.');
  const said = shown === 'yourTurn' && session.lastMessage ? `“${plainText(session.lastMessage)}”` : session.branch || 'detached';
  return session.lastKnown ? `Last known, ${ageSince(session.lastEventAt, now)} ago · ${said}` : said;
}

/**
 * One session: its state, what it's called, its detail line, and on the right its age, steps and subagents. With
 * `onOpen`, a click anywhere on it (or Enter or Space on its line) opens its glance (#70).
 */
export function SessionRow({ item, now, onOpen, children }: { item: ShownSession; now: Date; onOpen?: () => void; children?: ReactNode }) {
  const { session, shown } = item;
  const progress = taskProgress(session.tasks);
  const title = sessionTitle(session);
  const detail = sessionDetail(item, now);

  return (
    <li
      id={sessionAnchor(session.id)}
      className={session.parent ? 'ops-session ops-session-nested' : 'ops-session'}
      data-state={shown}
      data-last-known={session.lastKnown || undefined}
      data-opens={onOpen ? true : undefined}
      tabIndex={-1}
      onClick={
        onOpen &&
        ((event) => {
          // A link or button of its own does its own thing.
          if ((event.target as HTMLElement).closest('a, button, input, textarea')) return;
          onOpen();
        })
      }
    >
      <div
        className="ops-session-line"
        data-glance-opener={onOpen ? true : undefined}
        role={onOpen ? 'button' : undefined}
        tabIndex={onOpen ? 0 : undefined}
        aria-label={onOpen ? `Glance at ${title}` : undefined}
        onKeyDown={
          onOpen &&
          ((event) => {
            if (event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) {
              event.preventDefault();
              onOpen();
            }
          })
        }
      >
        <StateBadge shown={shown} />
        <div className="ops-session-text">
          <span className="ops-session-title" title={title}>
            {title}
          </span>
          <span className="ops-session-detail" title={detail}>
            {detail}
          </span>
          {session.parent && <span className="ops-session-from">from {session.parent.title ?? 'another session'}</span>}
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

/**
 * The command a Needs you session asks to run, whole, in an amber box. A question Claude asks (#52) is its header and
 * question, folded to two lines.
 */
export function RequestBlock({ item }: { item: ShownSession }) {
  const request = item.shown === 'needsYou' ? item.session.request : null;
  if (!request?.detail) return null;
  if (request.tool !== USER_QUESTION_TOOL) return <div className="ops-request">{request.detail}</div>;
  // Folded inside the box's padding, so no sliver of a third line shows below the two.
  return (
    <div className="ops-request" data-kind="question">
      <span className="ops-request-words">{request.detail}</span>
    </div>
  );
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

/**
 * How fresh a polled source reads, the same words for every source, on its pill and its sections: "live" while
 * fresh (the read time on hover), "read 2 min ago" once the server says it is stale (two of its read intervals with
 * no good read). A broken source isn't drawn here: its sections say Can't read instead.
 */
function freshnessWords(feed: Exclude<Feed<unknown>, { status: 'notConnected' }>, now: Date): string {
  if (!feed.readAt) return 'not read yet';
  return isStale(feed) || feed.status === 'broken' ? `read ${ageSince(feed.readAt, now)} ago` : 'live';
}

export function FeedFreshness({ feed, now }: { feed: Feed<unknown>; now: Date }) {
  if (feed.status === 'notConnected') return <span className="ops-fresh" data-fresh="none">Not connected yet</span>;
  return (
    <span className="ops-fresh" data-fresh={feed.status === 'fresh' ? undefined : 'stale'} title={feed.readAt ? `Read at ${formatClock(new Date(feed.readAt))}` : undefined}>
      {freshnessWords(feed, now)}
    </span>
  );
}

/** A source's problem, as a sentence, then where to fix it. */
function checkSettings(problem: string | null, fallback: string): string {
  return `${(problem ?? fallback).replace(/\.$/, '')}. Check the account in Settings.`;
}

const plural = (count: number, one: string, many = `${one}s`) => `${count} ${count === 1 ? one : many}`;

/** "2 uncommitted · 1 unpushed · 3 ahead, 1 behind staging", or "Clean, even with main". */
function folderWork(folder: LocalGitFolder, against: string): string {
  const parts: string[] = [];
  if (folder.uncommitted > 0) parts.push(`${folder.uncommitted} uncommitted`);
  if (folder.unpushed > 0) parts.push(`${folder.unpushed} unpushed`);
  const ahead = folder.ahead ?? 0;
  const behind = folder.behind ?? 0;
  const versus =
    folder.ahead === null ? `${against} never fetched` : ahead === 0 && behind === 0 ? `even with ${against}` : `${ahead} ahead, ${behind} behind ${against}`;
  return parts.length === 0 ? `Clean, ${versus}` : [...parts, versus].join(' · ');
}

/**
 * One folder on this PC: its branch, whether a session is in it, and what's left in it. A folder that is gone (a
 * deleted worktree) is normal, not a failure: the empty ring, and where to clear it. Red is only for a folder that
 * is there but won't read.
 */
function FolderRow({ repo, folder, against, session }: { repo: string; folder: LocalGitFolder; against: string; session: boolean }) {
  if (folder.gone) {
    return (
      <li className="ops-run ops-folder" data-status="gone">
        <span className="ops-run-icon">
          <span className="ops-hollow" />
        </span>
        <div className="ops-run-text">
          <span className="ops-run-title">Folder missing</span>
          <span className="ops-folder-path" title={folder.path}>
            {folder.path}
          </span>
          <a className="ops-folder-clear" href={repoSettingsHref(repo)}>
            Clear it in Settings
          </a>
        </div>
      </li>
    );
  }
  const work = folder.uncommitted > 0 || folder.unpushed > 0;
  const status = folder.missing ? 'failed' : work ? 'work' : 'passed';
  return (
    <li className="ops-run ops-folder" data-status={status}>
      <span className="ops-run-icon">{folder.missing ? <CrossIcon size={15} /> : work ? <span className="ops-dot" /> : <CheckIcon size={14} />}</span>
      <div className="ops-run-text">
        <span className="ops-run-title">
          <span className="ops-branch">{folder.missing ? 'Can’t read' : folder.branch || 'detached'}</span>
          {!folder.isMain && !folder.missing && <span className="ops-folder-kind"> worktree</span>}
          {session && <span className="ops-folder-session">session here</span>}
        </span>
        {!folder.missing && <span className="ops-folder-work">{folderWork(folder, against)}</span>}
        <span className="ops-run-meta" title={folder.path}>
          {folder.path}
        </span>
      </div>
    </li>
  );
}

/**
 * What's on this PC for a repo, from Local git: each folder and worktree with its uncommitted files, unpushed
 * commits and ahead/behind its first deploy branch as of Mike's last fetch (Wren never fetches), which worktrees
 * have a session, and how many merged branches could be cleaned up. Drawn after the round 2 run lists; flagged
 * for the walk.
 */
export function OnThisPcSection({ feed, now, sessionBranches, label = 'On this PC' }: { feed: Feed<LocalGitRepo> | null; now: Date; sessionBranches: Set<string>; label?: string }) {
  const head = (children?: ReactNode) => <SectionHead label={label}>{children}</SectionHead>;
  if (feed === null) {
    return (
      <section className="ops-section" aria-label={label}>
        {head()}
        <p className="ops-none">Not a watched repo: Wren reads folders only for repos picked in Settings.</p>
      </section>
    );
  }
  if (feed.status === 'notConnected') {
    return (
      <section className="ops-section" aria-label={label}>
        {head()}
        <NotConnected />
      </section>
    );
  }
  const repo = feed.data;
  // The whole source can't run git: the red pill and why; the folders from its last read stay below, dimmed.
  const sourceBroken = feed.status === 'broken';
  return (
    <section className="ops-section" aria-label={label}>
      {head(
        sourceBroken ? (
          <CantReadHead cantRead={CANT_READ} />
        ) : repo.status === 'broken' ? (
          // Only for a folder that is there but won't read: a folder that is gone leaves the head as it is.
          <span className="ops-cant-read" title={repo.problem ?? undefined}>
            <CrossIcon size={12} />
            Can’t read · git failed
          </span>
        ) : (
          <FeedFreshness feed={feed} now={now} />
        ),
      )}
      {sourceBroken && <p className="ops-cant-read-detail">{brokenLine(feed, feed.problem ?? 'Local git can’t read this PC’s folders', false)}</p>}
      {repo.status === 'notOnPc' ? (
        <p className="ops-none">Not on this PC. Its CI and deploys still show; git state needs a folder Wren can find.</p>
      ) : (
        <LastRead dimmed={sourceBroken}>
          {!sourceBroken && repo.status === 'broken' && repo.problem && <p className="ops-cant-read-detail">{repo.problem}</p>}
          <ul className="ops-runs">
            {repo.folders.map((folder) => (
              <FolderRow key={folder.path} repo={repo.repo} folder={folder} against={repo.against} session={!folder.missing && sessionBranches.has(folder.branch)} />
            ))}
          </ul>
          <p className="ops-run-meta ops-folder-foot">
            {repo.lastFetchAt ? (
              <>
                Ahead and behind as of your last fetch, <Age since={repo.lastFetchAt} now={now} suffix=" ago" className="ops-folder-fetch" />
              </>
            ) : (
              'Never fetched: ahead and behind are unknown'
            )}
            {repo.mergedBranches !== null && repo.mergedBranches > 0 && ` · ${plural(repo.mergedBranches, 'merged branch', 'merged branches')} could be cleaned up`}
          </p>
        </LastRead>
      )}
    </section>
  );
}

const CANT_READ: OpsCantRead = { status: 'Can’t read', detail: '' };

type ConnectedFeed<T> = Exclude<Feed<T>, { status: 'notConnected' }>;

/**
 * Under a whole broken source's red pill: why, and when it last read ("No GitHub account can be read. Last read at
 * 8:09 AM CT."), then where to fix it when the fix is in Settings. On the page, not only on the pill's hover.
 */
function brokenLine(feed: ConnectedFeed<unknown>, problem: string, fixInSettings: boolean): string {
  const lastRead = feed.readAt ? `Last read at ${formatClock(new Date(feed.readAt))}.` : 'Never read.';
  return `${problem.replace(/\.$/, '')}. ${lastRead}${fixInSettings ? ' Check the account in Settings.' : ''}`;
}

/** What a section shows from its source's last read; dimmed while the source is broken, so it doesn't read as current. */
function LastRead({ dimmed, children }: { dimmed: boolean; children: ReactNode }) {
  return dimmed ? <div className="ops-last-read">{children}</div> : <>{children}</>;
}

/** A section whose source isn't built yet: the layout, saying so, never sample data. */
function NotConnected() {
  return <p className="ops-not-connected">Not connected yet</p>;
}

const steps = (run: ActionsRun) =>
  run.step ? `${run.job ? `${run.job} · ` : ''}${run.step.name}, step ${run.step.number} of ${run.step.total}` : run.job ?? run.workflow;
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
          {/* The branch in full, never a short form: a long name wraps. */}
          {run.workflow} · {run.branch} ·{' '}
          {run.status === 'failed'
            ? `${started} ago${run.ranSeconds !== null ? ` · ran ${seconds(run.ranSeconds)}` : ''}`
            : run.status === 'queued'
              ? `queued ${started} ago`
              : `started ${started} ago${slow > 1 && run.usualSeconds ? ` · usually ${seconds(run.usualSeconds)}` : ''}`}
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
  // The whole source is broken: it looks broken, not stale. The red pill, one line with the reason and when it last
  // read, and the runs from that read below, dimmed.
  const sourceBroken = feed.status === 'broken';
  // Only this repo (no access, or its account is broken) can't be read: say so, never its last runs.
  if (!cantRead && !sourceBroken && feed.status !== 'notConnected' && feed.data.status === 'broken') {
    cantRead = { status: 'Can’t read', detail: checkSettings(feed.data.problem ?? null, 'GitHub turned Wren away') };
  }
  if (cantRead && !sourceBroken) {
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
        {sourceBroken ? <CantReadHead cantRead={cantRead ?? CANT_READ} /> : feed.status !== 'notConnected' && <FeedFreshness feed={feed} now={now} />}
      </SectionHead>
      {sourceBroken && (
        <p className="ops-cant-read-detail">{cantRead?.detail || brokenLine(feed, feed.data.problem ?? feed.problem ?? 'GitHub can’t be read', true)}</p>
      )}
      {feed.status === 'notConnected' ? (
        <NotConnected />
      ) : (
        (!sourceBroken || feed.readAt) && (
          <LastRead dimmed={sourceBroken}>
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
                    <span className="ops-run-meta">{feed.data.passed.branches.join(', ')}</span>
                  </div>
                </li>
              )}
              {feed.data.runs.length === 0 && !feed.data.passed && <li className="ops-none">No recent runs</li>}
            </ul>
          </LastRead>
        )
      )}
    </section>
  );
}

const STAGE_WORDS: Record<PipelineStage['state'], string> = {
  done: 'Done',
  running: 'Running',
  waiting: 'Waiting on you',
  failed: 'Failed',
  notStarted: 'Not started',
  notReached: 'Not reached',
};

function StageCell({ stage }: { stage: PipelineStage }) {
  const time = stage.seconds !== null ? formatAge(stage.seconds * 1000) : null;
  // Running reads "Running · 25 min" on one line; a box too narrow for it drops "Running" and keeps the time (walk #62, 11).
  const words =
    stage.state === 'running' && time ? (
      <>
        <span className="ops-stage-word">Running · </span>
        {time}
      </>
    ) : stage.state === 'done' ? (
      (time ?? 'Done')
    ) : time && ['waiting', 'failed'].includes(stage.state) ? (
      `${STAGE_WORDS[stage.state]}, ${time}`
    ) : (
      STAGE_WORDS[stage.state]
    );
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

/** Where a run stands in a few words: "Stage 2 of 3", "Waiting on approval", "Failed at Build", "Deployed 4 min ago". */
function runStatus(run: PipelineRun, now: Date): string | null {
  const total = run.stages.length;
  switch (run.status) {
    case 'running':
      if (run.configUpdate) return 'Config update';
      // A run with the deploy progress line says Deploying: "Stage 5 of 5" above "Step 2 of 5" would be two counts (walk #62, 10).
      if (run.deploy) return 'Deploying';
      return run.stageNumber ? `Stage ${run.stageNumber} of ${total}` : 'Running';
    case 'waiting':
      return 'Waiting on approval';
    case 'failed':
      return run.failedStage ? `Failed at ${run.failedStage}` : 'Failed';
    case 'succeeded':
      return run.finishedAt ? `Deployed ${ageSince(run.finishedAt, now)} ago` : 'Deployed';
    case 'stopped':
      return 'Stopped';
    case 'superseded':
      return 'Superseded by a newer run';
    default:
      return null;
  }
}

/** A build log opens at its end: the lines that say why the build failed are the last ones. */
function openAtEnd(details: HTMLDetailsElement) {
  const log = details.querySelector('pre');
  if (details.open && log) log.scrollTop = log.scrollHeight;
}

/** One pipeline run: its name, where it stands, its change and commit, then its stages; a failed build shows its log's last lines. */
export function PipelineRunView({ run, now }: { run: PipelineRun; now: Date }) {
  const status = runStatus(run, now);
  const meta = [run.branch, run.title, run.commit, `started ${ageSince(run.startedAt, now)} ago`].filter(Boolean).join(' · ');
  return (
    <div className="ops-pipeline" data-status={run.status}>
      <span className="ops-pipeline-name">
        {run.name}
        {status && <span className="ops-pipeline-status"> · {status}</span>}
      </span>
      <span className="ops-pipeline-meta">{meta}</span>
      <div className="ops-stages">
        {run.stages.map((stage) => (
          <StageCell key={stage.name} stage={stage} />
        ))}
      </div>
      {run.deploy && <DeployLine deploy={run.deploy} size="normal" />}
      {/* A failed Beanstalk deploy says what failed on its own line, Beanstalk's words in place of the action's. */}
      {run.status === 'failed' && run.error && !run.deploy?.failed && <div className="ops-run-failure">{run.error}</div>}
      {run.logLines && run.logLines.length > 0 && (
        <details className="ops-log" onToggle={(event) => openAtEnd(event.currentTarget)}>
          <summary>Last {run.logLines.length} lines of the build log</summary>
          <pre aria-label={`${run.name} build log`}>{run.logLines.join('\n')}</pre>
        </details>
      )}
    </div>
  );
}

/**
 * A repo's pipelines. noPipelines: it has none (it never deploys, or has no AWS account), so the section is left out,
 * as Settings tells Mike it will be, rather than claim an AWS read for it.
 */
export function PipelineSection({ feed, now, cantRead, noPipelines = false }: { feed: Feed<PipelineData>; now: Date; cantRead?: OpsCantRead; noPipelines?: boolean }) {
  if (noPipelines) return null;
  // The whole source is broken: the red pill, the reason and when it last read, and that read's runs below, dimmed.
  const sourceBroken = feed.status === 'broken';
  // Only this repo's pipelines can't be read: say so, never its last runs.
  if (!cantRead && !sourceBroken && feed.status !== 'notConnected' && feed.data.status === 'broken') {
    cantRead = { status: 'Can’t read', detail: checkSettings(feed.data.problem ?? null, 'AWS turned Wren away') };
  }
  if (cantRead && !sourceBroken) {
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
        {sourceBroken ? <CantReadHead cantRead={cantRead ?? CANT_READ} /> : feed.status !== 'notConnected' && <FeedFreshness feed={feed} now={now} />}
      </SectionHead>
      {sourceBroken && (
        <p className="ops-cant-read-detail">{cantRead?.detail || brokenLine(feed, feed.data.problem ?? feed.problem ?? 'AWS can’t be read', true)}</p>
      )}
      {feed.status === 'notConnected' ? (
        <NotConnected />
      ) : (
        (!sourceBroken || feed.readAt) && (
          <LastRead dimmed={sourceBroken}>
            {feed.data.pipelines.length === 0 ? (
              <p className="ops-none">Nothing deploying</p>
            ) : (
              feed.data.pipelines.map((run) => <PipelineRunView key={run.name} run={run} now={now} />)
            )}
          </LastRead>
        )
      )}
    </section>
  );
}

/** One pill per source and how fresh it is; a stale one is drawn dashed with the clock. */
export function SourcePills({ board, lostSince, feeds, now, pointer }: { board: Board; lostSince: Date | null; feeds: OpsFeeds; now: Date; pointer?: OpsPointer | null }) {
  const sessionsOff = lostSince !== null || board.source.status !== 'ok';
  const sessionsText = lostSince ? `lost at ${formatClock(lostSince)}` : board.source.status === 'ok' ? 'live' : board.source.status;
  const pills: { name: string; text: string; tone: 'live' | 'stale' | 'none' | 'broken'; title?: string }[] = [
    { name: 'Sessions', text: sessionsText, tone: sessionsOff ? 'stale' : 'live' },
    ...(
      [
        ['Local git', feeds.localGit as Feed<unknown>],
        ['GitHub', feeds.github as Feed<unknown>],
        ['AWS', feeds.aws as Feed<unknown>],
      ] as const
    ).map(([name, feed]) => {
      if (feed.status === 'notConnected') return { name, text: 'not connected yet', tone: 'none' as const };
      if (feed.status === 'broken') return { name, text: 'broken', tone: 'broken' as const, title: feed.problem ?? undefined };
      // Every polled source in the same words: live while fresh, "read 3 min ago" once stale.
      const title = feed.readAt ? `Read at ${formatClock(new Date(feed.readAt))}` : undefined;
      return { name, text: freshnessWords(feed, now), tone: isStale(feed) ? ('stale' as const) : ('live' as const), title };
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
        if (pill.tone === 'broken') {
          return [
            <li key={pill.name} className="ops-source" data-tone="broken" title={pill.title}>
              <span className="ops-source-broken">
                <CrossIcon size={13} />
                {pill.name} {pill.text}
              </span>
            </li>,
          ];
        }
        return [
          <li key={pill.name} className="ops-source" data-tone={pill.tone} title={pill.title}>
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
