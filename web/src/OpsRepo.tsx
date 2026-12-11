import type { ReactNode } from 'react';
import { AskStack, useOpenGlance, usePopupRepo } from './OpsAsks';
import { AreaIcon, BackIcon, CheckIcon, CrossIcon, RunningIcon } from './icons';
import { taskProgress, type Board, type TaskStep } from './sessionBoard';
import type { Layout } from './layout';
import type { OpsPointer } from './settingsModel';
import {
  SHOWN_LABELS,
  feedFor,
  hasNoPipelines,
  NO_PIPELINES,
  localGitFor,
  nestedOrder,
  planOps,
  repoHref,
  lastPromptLine,
  sessionTitle,
  shownSessions,
  type OpsFeeds,
  type ShownSession,
  type ShownState,
} from './opsModel';
import {
  ActionsSection,
  NeedLine,
  OnThisPcSection,
  PipelineSection,
  RequestBlock,
  SectionHead,
  SessionRow,
  SessionsFreshness,
  SourceNotices,
  SourcePills,
  StateBadge,
  WorkLinks,
} from './OpsParts';
import { branchesInPlay, pathOfWork } from './opsPath';

interface RepoPageProps {
  board: Board;
  repo: string;
  layout: Layout;
  now: Date;
  streamDown: boolean;
  lostSince: Date | null;
  feeds: OpsFeeds;
  pointer: OpsPointer | null;
}

interface BranchGroup {
  branch: string;
  issue: number | null;
  sessions: ShownSession[];
}

/** The repo's sessions by branch, the branch with the most urgent session first. */
function byBranch(sessions: ShownSession[]): BranchGroup[] {
  const groups = new Map<string, BranchGroup>();
  for (const item of sessions) {
    const group = groups.get(item.session.branch) ?? { branch: item.session.branch, issue: item.session.issue, sessions: [] };
    group.sessions.push(item);
    groups.set(item.session.branch, group);
  }
  return [...groups.values()];
}

const COUNTED: ShownState[] = ['needsYou', 'failed', 'yourTurn'];

/** "4 sessions · 1 needs you · 1 your turn". */
function countsLine(sessions: ShownSession[]): string {
  const parts = [`${sessions.length} ${sessions.length === 1 ? 'session' : 'sessions'}`];
  for (const state of COUNTED) {
    const count = sessions.filter((item) => item.shown === state).length;
    if (count > 0) parts.push(`${count} ${SHOWN_LABELS[state].toLowerCase()}`);
  }
  return parts.join(' · ');
}

/** One repo, everything Ops knows about it: from Design's "a page of its own" boards, normal and strip. */
export function RepoPage({ board, repo, layout, now, streamDown, lostSince, feeds, pointer }: RepoPageProps) {
  const plan = planOps(board);
  const activity = plan.active.find((candidate) => candidate.repo === repo) ?? null;
  const row = board.repos.find((candidate) => candidate.repo === repo);
  const sessions = row ? shownSessions(row, board.failures) : [];
  const groups = byBranch(sessions);
  const popup = usePopupRepo() === repo;
  const openGlance = useOpenGlance();

  const sessionsSection = (
    <section className="ops-section" aria-label="Claude sessions">
      <SectionHead label="Claude sessions">
        <span className="ops-fresh">
          {groups.length} {groups.length === 1 ? 'branch' : 'branches'}, {sessions.length} {sessions.length === 1 ? 'session' : 'sessions'} ·
        </span>
        <SessionsFreshness source={board.source} lostSince={lostSince} />
      </SectionHead>
      {sessions.length === 0 && <p className="ops-none">No sessions on the board for this repo now. They show here once they report.</p>}
      {groups.map((group) => (
        <div key={group.branch} className="ops-branch-group">
          <WorkLinks repo={repo} work={{ branch: group.branch, issue: group.issue, airtable: null }} />
          <ul className="ops-sessions" data-detail="true">
            {nestedOrder(group.sessions).map((item) => (
              <SessionRow key={item.session.id} item={item} now={now} onOpen={openGlance ? () => openGlance(item.session.id, repo) : undefined}>
                <SessionExtra item={item} />
              </SessionRow>
            ))}
          </ul>
        </div>
      ))}
    </section>
  );

  const cantRead = pointer?.repos.get(repo);
  const actions = <ActionsSection feed={feedFor(feeds.github, repo, { runs: [], passed: null })} now={now} cantRead={cantRead?.github} />;
  const pipeline = <PipelineSection feed={feedFor(feeds.aws, repo, NO_PIPELINES)} now={now} cantRead={cantRead?.aws} noPipelines={hasNoPipelines(feeds, repo)} />;
  const inFlight = <WorkInFlight groups={groups} repo={repo} compact={layout === 'strip'} feeds={feeds} now={now} />;
  const sessionBranches = new Set(sessions.filter((item) => item.shown !== 'ended').map((item) => item.session.branch));
  const onThisPc = <OnThisPcSection feed={localGitFor(feeds, repo)} now={now} sessionBranches={sessionBranches} />;

  if (layout === 'strip') {
    const others = [...plan.active.map((candidate) => candidate.repo), ...plan.quiet].filter((name) => name !== repo);
    return (
      <div className="ops-repo-page" data-layout="strip">
        <nav className="ops-switcher" aria-label="Repos">
          <a href="/ops" className="ops-all">
            <BackIcon size={22} />
            All repos
          </a>
          {others.map((name) => (
            <RepoSwitch key={name} board={board} repo={name} />
          ))}
        </nav>
        <div className="ops-repo-panel" data-need={activity?.need ?? 'none'} data-popup={popup || undefined}>
          <div className="ops-repo-col">
            <div className="ops-repo-title">
              <h1>{repo}</h1>
              {activity && <NeedLine activity={activity} now={now} />}
            </div>
            <SourceNotices source={board.source} streamDown={streamDown} />
            <AskStack asks={row?.asks ?? []} repo={repo} now={now} />
            {sessionsSection}
          </div>
          <div className="ops-repo-col">
            {actions}
            {pipeline}
          </div>
          <div className="ops-repo-col">
            {inFlight}
            {onThisPc}
            <NotConnectedSection label="What’s deployed" />
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="ops-repo-page" data-layout="normal">
      <div className="ops-crumbs">
        <a href="/ops" className="ops-crumb">
          <AreaIcon area="ops" size={16} />
          Ops
        </a>
        <span className="ops-crumb-sep">/</span>
        <h1>{repo}</h1>
        {activity && <StateBadge shown={activity.need} />}
        <span className="ops-repo-counts">{countsLine(sessions)}</span>
        <div className="spacer" />
        <SourcePills board={board} lostSince={lostSince} feeds={feeds} now={now} pointer={pointer} />
      </div>
      <div className="ops-repo-grid">
        <div className="ops-repo-col">
          <SourceNotices source={board.source} streamDown={streamDown} />
          <AskStack asks={row?.asks ?? []} repo={repo} now={now} />
          {sessionsSection}
          {actions}
        </div>
        <div className="ops-repo-col">
          {pipeline}
          {inFlight}
          <NotConnectedSection label="What’s deployed" />
          {onThisPc}
        </div>
      </div>
    </div>
  );
}

/** Under a session in the drill-down: what it was last asked, its whole task list, and what it asks to run. */
function SessionExtra({ item }: { item: ShownSession }) {
  const { session } = item;
  // Raw system text never shows (#53): another session's message is named as one.
  const line = lastPromptLine(session);
  const showPrompt = line && !(line.kind === 'you' && line.text === sessionTitle(session));
  const showTasks = session.tasks && session.tasks.length > 0;
  return (
    <>
      {(showPrompt || showTasks) && (
        // Under its own row, starting at the title, so it reads as this session's.
        <div className="ops-session-extra">
          {showPrompt &&
            (line.kind === 'peer' ? (
              <span className="ops-last-prompt" data-kind="peer">
                Last prompt: <em>Message from another session</em>
              </span>
            ) : (
              <span className="ops-last-prompt" title={line.text}>
                Last prompt: “{line.text}”
              </span>
            ))}
          {showTasks && <TaskList tasks={session.tasks!} ended={item.shown === 'ended'} />}
        </div>
      )}
      <RequestBlock item={item} />
    </>
  );
}

// An ended session runs nothing (walk item 10): the step it stopped on is an open circle, dim, never the spinner.
function TaskList({ tasks, ended }: { tasks: TaskStep[]; ended: boolean }) {
  return (
    <ol className="ops-task-list" aria-label="Task list">
      {tasks.map((task, index) => (
        <li key={index} className="ops-task" data-status={task.status} data-ended={ended && task.status === 'in_progress' ? 'true' : undefined}>
          {task.status === 'completed' ? <CheckIcon size={13} /> : task.status === 'in_progress' && !ended ? <RunningIcon size={13} /> : <span className="ops-hollow" />}
          {task.content}
        </li>
      ))}
    </ol>
  );
}

/**
 * Each piece of work's path from Claude to live: the sessions on its branch, then pushed, its CI run and one step per
 * deploy branch, from Local git, GitHub and AWS. Branches with unpushed work or a recent run show too, without a session.
 */
function WorkInFlight({ groups, repo, compact, feeds, now }: { groups: BranchGroup[]; repo: string; compact: boolean; feeds: OpsFeeds; now: Date }) {
  const live = groups.filter((group) => group.sessions.some((item) => item.shown !== 'ended'));
  const others = branchesInPlay(feeds, repo, now, new Set(live.map((group) => group.branch)));
  return (
    <section className="ops-section" aria-label="Work in flight">
      <SectionHead label="Work in flight">
        <span className="ops-fresh">from Claude to live</span>
      </SectionHead>
      {live.length === 0 && others.length === 0 && <p className="ops-none">No work in flight</p>}
      {live.map((group) => {
        const lead = group.sessions[0];
        const progress = taskProgress(lead.session.tasks);
        const count = group.sessions.length;
        const leadWords = lead.shown === 'working' ? (progress ? `${progress.done} of ${progress.total} steps` : 'working') : `1 ${SHOWN_LABELS[lead.shown].toLowerCase()}`;
        return (
          <FlightRow key={group.branch} repo={repo} branch={group.branch} issue={group.issue} compact={compact} feeds={feeds}>
            <div className="ops-stage-box" data-state={lead.shown === 'needsYou' ? 'waiting' : lead.shown === 'failed' ? 'failed' : 'running'}>
              <span>
                {count} {count === 1 ? 'session' : 'sessions'} · {leadWords}
              </span>
            </div>
          </FlightRow>
        );
      })}
      {others.map((branch) => (
        <FlightRow key={branch} repo={repo} branch={branch} issue={null} compact={compact} feeds={feeds}>
          <div className="ops-stage-box" data-state="notStarted">
            <span>No session</span>
          </div>
        </FlightRow>
      ))}
    </section>
  );
}

/** One branch's path: the Claude step given, then the steps every source adds. */
function FlightRow({
  repo,
  branch,
  issue,
  compact,
  feeds,
  children,
}: {
  repo: string;
  branch: string;
  issue: number | null;
  compact: boolean;
  feeds: OpsFeeds;
  children: ReactNode;
}) {
  return (
    <div className="ops-flight" aria-label={`Path of ${branch}`} role="group">
      {!compact && <WorkLinks repo={repo} work={{ branch, issue, airtable: null }} />}
      <div className="ops-path" data-compact={compact || undefined}>
        <div className="ops-path-step">
          <span className="ops-path-name">Claude</span>
          {children}
        </div>
        {pathOfWork(feeds, repo, branch).map((step) => (
          <div key={step.name} className="ops-path-step" data-step={step.name}>
            <span className="ops-path-name">{step.name}</span>
            <div className="ops-stage-box" data-state={step.state}>
              {step.state === 'done' && <CheckIcon size={13} />}
              {step.state === 'running' && <RunningIcon size={13} />}
              {step.state === 'failed' && <CrossIcon size={13} />}
              {step.state === 'waiting' && <span className="ops-dot" />}
              {(step.state === 'notStarted' || step.state === 'notReached' || step.state === 'work') && <span className="ops-hollow" />}
              <span>{step.words}</span>
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}

function NotConnectedSection({ label }: { label: string }) {
  return (
    <section className="ops-section" aria-label={label}>
      <SectionHead label={label} />
      <p className="ops-not-connected">Not connected yet</p>
    </section>
  );
}

/** Another repo on the strip's switcher: its name and a count per state that matters. */
function RepoSwitch({ board, repo }: { board: Board; repo: string }) {
  const row = board.repos.find((candidate) => candidate.repo === repo);
  const sessions = row ? shownSessions(row, board.failures) : [];
  const states = (['needsYou', 'failed', 'yourTurn', 'working', 'ended'] as ShownState[])
    .map((state) => ({ state, count: sessions.filter((item) => item.shown === state).length }))
    .filter((entry) => entry.count > 0);
  const live = sessions.some((item) => item.shown !== 'ended');
  return (
    <a href={repoHref(repo)} className="ops-switch">
      <span className="ops-switch-name">{repo}</span>
      {live ? (
        <span className="ops-switch-counts">
          {states.map(({ state, count }) => (
            <span key={state} className="ops-switch-count">
              <span className="ops-switch-number">{count}</span>
              <StateBadge shown={state} />
            </span>
          ))}
        </span>
      ) : (
        <span className="ops-switch-quiet">No live sessions</span>
      )}
    </a>
  );
}
