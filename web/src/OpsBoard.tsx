import { useEffect, useRef, useState, type ReactNode } from 'react';
import { taskProgress, useNow, waitingCount, type Board } from './sessionBoard';
import { useLayout, type Layout } from './layout';
import { AreaIcon, BackIcon, ChevronIcon, CrossIcon } from './icons';
import { formatClock } from './time';
import {
  NOT_CONNECTED,
  NO_PIPELINES,
  type Feed,
  type PipelineData,
  SHOWN_LABELS,
  SLIM_WIDTH,
  brokenAccountsKey,
  failedTurns,
  feedFor,
  feedsFrom,
  hasNoPipelines,
  hiddenAtStart,
  planOps,
  planStrip,
  repoHref,
  sessionTitle,
  shownSince,
  type OpsFeeds,
  type RepoActivity,
  type Sources,
} from './opsModel';
import {
  ActionsSection,
  NeedLine,
  PipelineSection,
  PointerLine,
  RequestBlock,
  SectionHead,
  SessionRow,
  SessionsFreshness,
  SourceNotices,
  SourcePills,
  StateBadge,
  WorkLinks,
  Age,
  sessionAnchor,
} from './OpsParts';
import { AskOverlays, AskStack, usePopupRepo } from './OpsAsks';
import { RepoPage } from './OpsRepo';
import { planWatched } from './opsPath';
import { useSettings } from './settingsApi';
import { opsPointer, type OpsPointer } from './settingsModel';
import { testApi } from './testApi';

export { sessionAnchor };

/**
 * The Ops page, from Design's chosen boards: the dashboard, grouped by repo, or one repo's drill-down at
 * /ops?repo=owner%2Fname. Claude sessions and the polled sources (Local git, GitHub, AWS) come on the board stream.
 * In test mode both are simulated, and nothing is taken from Settings: its accounts and watched repos are real.
 */
export function OpsBoard({
  board,
  sources = null,
  streamDown = false,
  testMode = false,
}: {
  board: Board | null;
  sources?: Sources | null;
  streamDown?: boolean;
  testMode?: boolean;
}) {
  const now = useNow();
  const layout = useLayout();
  const lostSince = useLostSince(streamDown);
  // Settings answers 404 until its server side exists, which reads as nothing broken: no pointer.
  const { settings, reload } = useSettings();
  // A reader that finds an account broken (or working again) updates its health on the server: read it again, so
  // the red pills and the pointer line follow.
  const broken = brokenAccountsKey(sources);
  const firstBroken = useRef(broken);
  useEffect(() => {
    if (broken !== firstBroken.current) reload();
    firstBroken.current = broken;
  }, [broken, reload]);
  const pointer = settings && !testMode ? opsPointer(settings, now) : null;
  const repo = new URLSearchParams(window.location.search).get('repo');
  return (
    <OpsView
      board={board}
      now={now}
      layout={layout}
      repo={repo}
      streamDown={streamDown}
      lostSince={lostSince}
      feeds={feedsFrom(sources)}
      pointer={pointer}
      testMode={testMode}
      onLeaveTestMode={leaveTestMode}
    />
  );
}

/** Turns test mode off for every window; the board stream then brings the real board back. */
function leaveTestMode() {
  void testApi.setMode(false).catch(() => undefined);
}

export interface OpsViewProps {
  /** Null until the first board arrives. */
  board: Board | null;
  now: Date;
  layout: Layout;
  /** The repo drilled into, or null for the dashboard. */
  repo: string | null;
  streamDown?: boolean;
  /** When the board stream went down, while it is down. */
  lostSince?: Date | null;
  feeds?: OpsFeeds;
  /** How Ops points to Settings while an account is broken; none by default. */
  pointer?: OpsPointer | null;
  /** Test mode is on: everything shown is simulated, and every Ops screen says so. */
  testMode?: boolean;
  /** The marker's way out of test mode. */
  onLeaveTestMode?: () => void;
  /** How long an Ask's card holds still before its buttons work; tests set 0. */
  armAfterMs?: number;
}

/**
 * Any Ops screen, with the pop-up and the open card over it (#46); in test mode, under the test-data marker. The open
 * card covers the board, not the rail.
 */
export function OpsView({ testMode = false, onLeaveTestMode, armAfterMs, ...screen }: OpsViewProps) {
  const overlays = (body: ReactNode) => (
    <AskOverlays board={screen.board} feeds={screen.feeds} now={screen.now} armAfterMs={armAfterMs}>
      {body}
    </AskOverlays>
  );
  if (!testMode) return overlays(<OpsScreen {...screen} />);
  return (
    <div className="ops-test" data-layout={screen.layout}>
      <TestDataMarker onTurnOff={onLeaveTestMode} />
      <div className="ops-test-body">{overlays(<OpsScreen {...screen} />)}</div>
    </div>
  );
}

/**
 * The test-data marker: across the top of every Ops screen in both layouts while test mode is on, large on the strip
 * so it reads from arm's length, with the way out. No board from Design yet: flagged for the walk.
 */
function TestDataMarker({ onTurnOff }: { onTurnOff?: () => void }) {
  return (
    <div className="ops-test-marker" role="status" aria-label="Test data">
      <strong className="ops-test-title">Test data</strong>
      <span className="ops-test-words">Nothing on this screen is real.</span>
      <span className="spacer" />
      <button type="button" className="ops-test-off" onClick={onTurnOff}>
        Turn off test mode
      </button>
    </div>
  );
}

function OpsScreen({ board, now, layout, repo, streamDown = false, lostSince = null, feeds = NOT_CONNECTED, pointer = null }: Omit<OpsViewProps, 'testMode' | 'onLeaveTestMode'>) {
  const linkedRepo = useLinkedSession(board);
  if (board === null) return <p className="ops-connecting">Connecting to the session board…</p>;
  const shared = { board, now, streamDown, lostSince, feeds, pointer };
  const drilled = repo ?? linkedRepo;
  if (drilled) return <RepoPage {...shared} repo={drilled} layout={layout} />;
  return layout === 'strip' ? <StripDashboard {...shared} /> : <NormalDashboard {...shared} />;
}

interface DashboardProps {
  board: Board;
  now: Date;
  streamDown: boolean;
  lostSince: Date | null;
  feeds: OpsFeeds;
  pointer: OpsPointer | null;
}

function Headline({ board, size }: { board: Board; size: 'large' | 'small' }) {
  const waiting = waitingCount(board);
  const failed = failedTurns(board);
  return (
    <>
      <div className="ops-count" data-size={size} data-zero={waiting === 0 || undefined}>
        <span className="ops-count-number">{waiting}</span>
        <span className="ops-count-label">waiting on you</span>
      </div>
      {failed > 0 && (
        <span className="ops-failed">
          <CrossIcon size={size === 'large' ? 18 : 15} />
          {/* The failed turns are among the waiting, not on top of them. */}
          {failed} of them {failed === 1 ? 'a failed turn' : 'failed turns'}
        </span>
      )}
    </>
  );
}

/**
 * Every repo without a live session: the busy ones (local work, or CI or a deploy in the last day) one per line, then
 * one "N quiet repos" line that opens to list the rest. Left out when there are none. No board of its own yet: flagged
 * for the walk.
 */
function OtherRepos({ board, feeds, now }: { board: Board; feeds: OpsFeeds; now: Date }) {
  const { busy, quiet } = planWatched(board, feeds, now);
  if (busy.length === 0 && quiet.length === 0) return null;
  return (
    <div className="ops-others">
      {busy.length > 0 && (
        <ul className="ops-busy" aria-label="Busy without a session">
          {busy.map(({ repo, reasons }) => (
            <li key={repo}>
              <a href={repoHref(repo)}>{repo}</a>
              <span className="ops-busy-why"> · {reasons.join(' · ')}</span>
            </li>
          ))}
        </ul>
      )}
      {quiet.length > 0 && (
        <details className="ops-quiet">
          <summary className="ops-quiet-label">
            {quiet.length} quiet {quiet.length === 1 ? 'repo' : 'repos'}
          </summary>
          <ul aria-label="Quiet repos">
            {quiet.map(({ repo, words }) => (
              <li key={repo}>
                <a href={repoHref(repo)}>{repo}</a> · {words}
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}

/** No live sessions anywhere: large and centered on the strip, so it reads from arm's length. */
function NothingActive() {
  return (
    <div className="ops-nothing">
      <p className="ops-nothing-title">No Claude sessions are running</p>
      <p className="ops-nothing-hint">Start a session in any repo and it shows here within a second.</p>
    </div>
  );
}

function StripDashboard({ board, now, streamDown, lostSince, feeds, pointer }: DashboardProps) {
  const { active } = planOps(board);
  return (
    <div className="ops" data-layout="strip">
      <aside className="ops-summary" aria-label="Ops summary">
        <h2 className="ops-heading">
          <AreaIcon area="ops" size={26} />
          Ops
        </h2>
        <Headline board={board} size="large" />
        {active.length > 0 && (
          <span className="ops-active">
            {active.length} {active.length === 1 ? 'repo' : 'repos'} active
          </span>
        )}
        <div className="spacer" />
        <OtherRepos board={board} feeds={feeds} now={now} />
        <span className="ops-clock">{formatClock(now)}</span>
        <SourcePills board={board} lostSince={lostSince} feeds={feeds} now={now} pointer={pointer} />
      </aside>
      <div className="ops-stage-area">
        <SourceNotices source={board.source} streamDown={streamDown} />
        {active.length === 0 ? <NothingActive /> : <StripColumns active={active} {...{ board, now, lostSince, feeds, pointer }} />}
      </div>
    </div>
  );
}

function NormalDashboard({ board, now, streamDown, lostSince, feeds, pointer }: DashboardProps) {
  const { active } = planOps(board);
  return (
    <div className="ops" data-layout="normal">
      <div className="ops-summary-bar" aria-label="Ops summary" role="group">
        <h2 className="visually-hidden">Ops</h2>
        <Headline board={board} size="small" />
        <div className="spacer" />
        <SourcePills board={board} lostSince={lostSince} feeds={feeds} now={now} pointer={pointer} />
      </div>
      <PointerLine pointer={pointer} now={now} />
      <div className="ops-cards">
        <SourceNotices source={board.source} streamDown={streamDown} />
        {active.length === 0 && <NothingActive />}
        {active.map((activity) => (
          <RepoCard key={activity.repo} activity={activity} wide {...{ board, now, lostSince, feeds, pointer }} />
        ))}
        <OtherRepos board={board} feeds={feeds} now={now} />
      </div>
    </div>
  );
}

interface CardProps {
  activity: RepoActivity;
  board: Board;
  now: Date;
  lostSince: Date | null;
  feeds: OpsFeeds;
  pointer: OpsPointer | null;
  wide?: boolean;
  width?: number;
}

/** A repo with something happening: what it needs, its work, its sessions, its CI and its pipeline. */
function RepoCard({ activity, board, now, lostSince, feeds, pointer, wide = false, width }: CardProps) {
  const { repo } = activity;
  const cantRead = pointer?.repos.get(repo);
  // The pop-up's Ask is in this repo: its column is amber while it shows.
  const popup = usePopupRepo() === repo;
  return (
    <section
      className="ops-repo"
      data-need={activity.need}
      data-popup={popup || undefined}
      data-wide={wide || undefined}
      aria-label={repo}
      style={width ? { width } : undefined}
    >
      <header className="ops-repo-head">
        <h3 className="ops-repo-name">
          <a href={repoHref(repo)}>{repo}</a>
        </h3>
        <NeedLine activity={activity} now={now} />
        <div className="spacer" />
        <a href={repoHref(repo)} className="ops-open" tabIndex={-1} aria-hidden="true">
          <ChevronIcon size={20} />
        </a>
      </header>
      {/* What waits on Mike sits at the top of its repo, as a stack (boards 3 and 5). */}
      <AskStack asks={board.repos.find((row) => row.repo === repo)?.asks ?? []} repo={repo} now={now} />
      {activity.work.map((work) => (
        <WorkLinks key={work.branch} repo={repo} work={work} />
      ))}
      <div className="ops-repo-body">
        <section className="ops-section" aria-label="Claude sessions">
          <SectionHead label="Claude sessions">
            <SessionsFreshness source={board.source} lostSince={lostSince} />
          </SectionHead>
          <ul className="ops-sessions">
            {activity.sessions.map((item) => (
              <SessionRow key={item.session.id} item={item} now={now}>
                <RequestBlock item={item} />
              </SessionRow>
            ))}
          </ul>
        </section>
        <ActionsSection feed={feedFor(feeds.github, repo, { runs: [], passed: null })} now={now} cantRead={cantRead?.github} />
        <PipelineSection feed={feedFor(feeds.aws, repo, NO_PIPELINES)} now={now} cantRead={cantRead?.aws} noPipelines={hasNoPipelines(feeds, repo)} />
      </div>
    </section>
  );
}

/**
 * A repo that is only Working, on a strip with four or more, or one of the least urgent when the full columns
 * don't all fit: one slim column with its state badge, tap to open.
 */
/** The slim card's pipeline line: what is deploying, waiting or failed, else that nothing is; none for a repo with no pipelines. */
function slimPipeline(aws: Feed<PipelineData>, noPipelines: boolean): string | null {
  if (noPipelines) return null;
  if (aws.status === 'notConnected') return 'Pipeline · not connected yet';
  if (aws.status === 'broken' || aws.data.status === 'broken') return 'Pipeline · can’t read';
  const runs = aws.data.pipelines;
  const failed = runs.find((run) => run.status === 'failed');
  if (failed) return `Pipeline failed${failed.failedStage ? ` at ${failed.failedStage}` : ''}`;
  const waiting = runs.find((run) => run.status === 'waiting');
  if (waiting) return `${waiting.name}: waiting on approval`;
  const running = runs.find((run) => run.status === 'running' || (!run.status && run.stages.some((stage) => stage.state === 'running')));
  if (running) {
    const stage = running.stages.find((candidate) => candidate.state === 'running');
    return `Deploying: ${stage?.name ?? running.name}${running.stageNumber ? `, ${running.stageNumber} of ${running.stages.length}` : ''}`;
  }
  return 'Nothing deploying';
}

function SlimCard({ activity, now, feeds, width }: CardProps) {
  const { repo, lead } = activity;
  const live = activity.sessions.filter((item) => item.shown !== 'ended');
  const progress = taskProgress(lead.session.tasks);
  const github = feedFor(feeds.github, repo, { runs: [], passed: null });
  const aws = feedFor(feeds.aws, repo, NO_PIPELINES);
  const ci =
    github.status === 'notConnected'
      ? 'CI · not connected yet'
      : github.status === 'broken' || github.data.status === 'broken'
        ? 'CI · can’t read'
        : github.data.runs[0]
          ? `CI ${github.data.runs[0].status}${github.data.runs[0].step ? `: ${github.data.runs[0].step.name}` : ''}`
          : github.data.passed
            ? 'CI passed'
            : 'No recent CI';
  const pipeline = slimPipeline(aws, hasNoPipelines(feeds, repo));

  return (
    <section className="ops-repo" data-slim="true" data-need={activity.need} data-popup={usePopupRepo() === repo || undefined} aria-label={repo} style={{ width }}>
      <a href={repoHref(repo)} className="ops-slim">
        <span className="ops-slim-name">{repo}</span>
        <span className="ops-slim-need">
          <StateBadge shown={activity.need} />
          <Age since={shownSince(lead)} now={now} className="ops-slim-age" />
          {lead.session.lastKnown && <span className="ops-slim-age">last known</span>}
        </span>
        <span className="ops-slim-rule" />
        <span className="ops-slim-line">
          {live.length} {live.length === 1 ? 'session' : 'sessions'}: {sessionTitle(lead.session)}
          {progress && `, ${progress.done} of ${progress.total} steps`}
        </span>
        <span className="ops-slim-line" data-muted="true">
          {ci}
        </span>
        {pipeline && (
          <span className="ops-slim-line" data-muted="true">
            {pipeline}
          </span>
        )}
        <span className="spacer" />
        <span className="ops-slim-open">
          Tap to open
          <ChevronIcon size={16} />
        </span>
      </a>
    </section>
  );
}

/**
 * The strip's columns: up to three full; with four or more, Working-only repos go slim. The full columns stay
 * put; slim ones that don't fit beside them sit in their own area, and "+N more" scrolls only that area, one
 * column per tap, then reads Back. With more full columns than fit, the least urgent go slim (planStrip).
 */
function StripColumns({ active, board, now, lostSince, feeds, pointer }: { active: RepoActivity[]; board: Board; now: Date; lostSince: Date | null; feeds: OpsFeeds; pointer: OpsPointer | null }) {
  const area = useRef<HTMLDivElement>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState<number | null>(null);
  const [view, setView] = useState({ offEdge: 0, scrolled: false });

  useEffect(() => {
    const element = area.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => setWidth(Math.floor(entry.contentRect.width)));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const plan = planStrip(active, width);
  const hidden = hiddenAtStart(plan);
  const split = plan.mode === 'split';

  const measure = () => {
    const box = scroller.current;
    if (!box) return;
    const right = box.scrollLeft + box.clientWidth + 1;
    const columns = [...box.children] as HTMLElement[];
    setView({ offEdge: columns.filter((column) => column.offsetLeft + column.offsetWidth > right).length, scrolled: box.scrollLeft > 0 });
  };
  useEffect(measure, [width, active.length, plan.mode]);

  const offEdge = width === null ? 0 : view.offEdge || (view.scrolled ? 0 : hidden);
  const showButton = hidden > 0;
  const hiddenRepos = active.slice(active.length - offEdge);
  const needs = [...new Set(hiddenRepos.map((repo) => SHOWN_LABELS[repo.need].toLowerCase()))].join(', ');

  const onMore = () => {
    const box = scroller.current;
    if (!box) return;
    if (offEdge === 0) {
      box.scrollTo({ left: 0, behavior: 'smooth' });
      return;
    }
    // Bring the first column past the edge fully into view, at the right.
    const right = box.scrollLeft + box.clientWidth + 1;
    const next = ([...box.children] as HTMLElement[]).find((column) => column.offsetLeft + column.offsetWidth > right);
    if (next) box.scrollTo({ left: next.offsetLeft + next.offsetWidth - box.clientWidth, behavior: 'smooth' });
  };

  const column = (activity: RepoActivity, index: number) => {
    const props = { activity, board, now, lostSince, feeds, pointer };
    return plan.kinds[index] === 'slim' ? (
      <SlimCard key={activity.repo} {...props} width={SLIM_WIDTH} />
    ) : (
      <RepoCard key={activity.repo} {...props} width={plan.fullWidth ?? undefined} />
    );
  };
  const columns = active.map(column);
  const fullColumns = columns.filter((_, index) => plan.kinds[index] === 'full');
  const slimColumns = columns.filter((_, index) => plan.kinds[index] === 'slim');

  return (
    <div className="ops-strip" ref={area} data-mode={plan.mode}>
      {/* Split: the full columns never move; only the slim area scrolls. */}
      {split && fullColumns}
      {(!split || slimColumns.length > 0) && (
        <div className="ops-columns" ref={scroller} onScroll={measure} style={split ? { width: plan.slimArea ?? undefined } : undefined}>
          {split ? slimColumns : columns}
        </div>
      )}
      {showButton && (
        <button
          type="button"
          className="ops-more"
          onClick={onMore}
          aria-label={offEdge === 0 ? 'Back to the first repos' : `Show ${offEdge} more ${offEdge === 1 ? 'repo' : 'repos'}`}
        >
          {offEdge === 0 ? (
            <>
              <BackIcon size={22} />
              <span className="ops-more-label">Back</span>
            </>
          ) : (
            <>
              <span className="ops-more-count">+{offEdge}</span>
              <span className="ops-more-label">
                more {offEdge === 1 ? 'repo' : 'repos'}, {needs}
              </span>
              <ChevronIcon size={20} />
            </>
          )}
        </button>
      )}
    </div>
  );
}

/** While the board stream is down, the time it went down; null while it's up. */
function useLostSince(streamDown: boolean): Date | null {
  const [since, setSince] = useState<Date | null>(null);
  useEffect(() => setSince(streamDown ? new Date() : null), [streamDown]);
  return since;
}

/**
 * Opening /ops#session-<id> (from a failure pop-up) brings that session into view once the board arrives. On
 * the strip its repo may be a slim column, which has no session rows (item 21): then it opens that repo's
 * drill-down at the session instead, and returns the repo it opened.
 */
function useLinkedSession(board: Board | null): string | null {
  const [linkedRepo, setLinkedRepo] = useState<string | null>(null);
  const done = useRef(false);
  const ready = board !== null;

  useEffect(() => {
    if (!board || done.current) return;
    done.current = true;
    const id = decodeURIComponent(window.location.hash.slice(1));
    if (!id.startsWith('session-')) return;
    // After the strip has measured itself and sized its columns, or the target moves after the scroll.
    afterLayout(() => {
      if (bringIntoView(id)) return;
      const repo = board.repos.find((row) => row.sessions.some((session) => sessionAnchor(session.id) === id))?.repo;
      if (!repo || new URLSearchParams(window.location.search).get('repo')) return;
      window.history.replaceState(null, '', repoHref(repo) + window.location.hash);
      setLinkedRepo(repo);
    });
    // Once, when the first board arrives.
  }, [ready]);

  useEffect(() => {
    if (linkedRepo) afterLayout(() => bringIntoView(decodeURIComponent(window.location.hash.slice(1))));
  }, [linkedRepo]);

  return linkedRepo;
}

function afterLayout(run: () => void) {
  if (typeof requestAnimationFrame === 'undefined') run();
  else requestAnimationFrame(() => requestAnimationFrame(run));
}

function bringIntoView(id: string): boolean {
  const target = document.getElementById(id);
  if (!target) return false;
  target.scrollIntoView?.({ block: 'center', inline: 'center' });
  target.focus({ preventScroll: true });
  return true;
}
