import { useState, type ReactNode } from 'react';
import type { SettingsPageProps } from './Settings';
import { ArrowRightIcon, BackIcon, ChevronDownIcon, ChevronIcon, ChevronUpIcon, CloudIcon, PencilIcon, PlusIcon, RefreshIcon, TrashIcon } from './icons';
import { pageNav } from './PickRepos';
import { settingsApi } from './settingsApi';
import {
  SETTINGS_HREF,
  accountHref,
  ageOf,
  brokenSince,
  brokenWord,
  findAccount,
  formatDay,
  isBroken,
  joinAnd,
  moveItem,
  pipelineCount,
  plural,
  repoStatus,
  signInCommand,
  type Account,
  type DeployBranch,
  type FailingReason,
  type PipelineCheckFailure,
  type Settings,
  type WatchedRepo,
} from './settingsModel';
import { BackLink, Button, LinkButton, Notice, SettingsFrame, StatusPill } from './SettingsParts';
import './settings-repos.css';

export const WATCHED_REPOS_HREF = '/settings/watched-repos';

/** Takes the item at `from` out and puts it at `to`. */
export function reorder<T>(items: T[], from: number, to: number): T[] {
  if (from === to || from < 0 || to < 0 || from >= items.length || to >= items.length) return items;
  const next = [...items];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}

/** "Branch exists · last push 2 h ago · runs ci.yml, e2e.yml", or "Branch not found on GitHub". */
export function branchFacts(branch: DeployBranch, now: Date): string {
  if (!branch.exists) return 'Branch not found on GitHub';
  const parts = ['Branch exists'];
  if (branch.lastPushAt) parts.push(`last push ${ageOf(branch.lastPushAt, now)} ago`);
  parts.push(branch.workflows.length > 0 ? `runs ${branch.workflows.join(', ')}` : 'no workflows run here');
  return parts.join(' · ');
}

/** What a branch's pipeline watches: "Watches staging · 4 stages", "... 5 stages, one waits for your approval". */
function pipelineFacts(branch: DeployBranch): string {
  const pipeline = branch.pipeline!;
  const stages = plural(pipeline.stages, 'stage');
  return `Watches ${branch.name} · ${stages}${pipeline.approval ? ', one waits for your approval' : ''}`;
}

/** The AWS broken-or-not read of one repo, shared by the notice, the facts and both layouts. */
interface RepoView {
  repo: WatchedRepo;
  settings: Settings;
  now: Date;
  github: Account | undefined;
  aws: Account | undefined;
  /** Saves a new list of deploy branch names, in order. */
  save: (names: string[]) => void;
  /** The repo's AWS account, or none. */
  setAws: (awsAccountId: string | null) => void;
  /** Stops matching a folder on this PC to the repo. */
  clearFolder: (path: string) => void;
  /** Saves every pipeline left out of the repo, by name. */
  setLeftOut: (names: string[]) => void;
}

// ---------- The notice at the top, by status ----------

function RepoNotice({ view, onLookAgain, size = 'normal' }: { view: RepoView; onLookAgain: () => void; size?: 'normal' | 'large' }) {
  const { repo, settings, now, github, aws } = view;
  const status = repoStatus(repo, settings);

  if (status === 'cantRead' && github && !isBroken(github)) {
    return (
      <Notice
        tone="failed"
        role="alert"
        title={`${github.name} no longer lists this repo`}
        actions={
          <LinkButton href={accountHref(github.id)} kind="primary" size={size}>
            Open the account
          </LinkButton>
        }
      >
        {repo.readAt ? `Branches, pushes and workflows below are from ${formatDay(repo.readAt, now)}, the last time Wren could read them.` : 'Wren has not been able to read it.'}
      </Notice>
    );
  }

  if (status === 'cantRead' && github) {
    const since = brokenSince(github)!;
    const lastRead = github.lastGoodAt ?? repo.readAt;
    const awsReadable = aws && !isBroken(aws);
    const detail = [
      lastRead ? `Branches, pushes and workflows below are from ${formatDay(lastRead, now)}, the last time Wren could read them.` : null,
      awsReadable ? `Pipelines still come from ${aws.name}.` : null,
    ]
      .filter(Boolean)
      .join(' ');
    const replaceable = github.health.state === 'expired' || (github.health.state === 'failing' && github.health.reason === 'badToken');
    return (
      <Notice
        tone="failed"
        role="alert"
        title={`${github.name} ${brokenWord(github)} ${ageOf(since, now)} ago`}
        actions={
          <LinkButton href={accountHref(github.id)} kind="primary" size={size}>
            {replaceable ? 'Replace the token' : 'Open the account'}
          </LinkButton>
        }
      >
        {detail}
      </Notice>
    );
  }

  if (status === 'notOnPc') {
    const cleared = clearedFolders(repo).length > 0;
    return (
      <Notice
        tone="neutral"
        title={cleared ? 'No folder on this PC' : 'Not on this PC'}
        actions={
          <>
            <Button icon={<RefreshIcon size={16} />} size={size} onClick={onLookAgain}>
              Look again
            </Button>
            <Button icon={<PlusIcon size={16} />} size={size} disabled title="Not in this version of Wren yet">
              Add a folder Wren looks in
            </Button>
          </>
        }
      >
        {cleared
          ? 'You cleared this repo’s folders. Ops shows its GitHub work and pipelines, but not Claude sessions. Clone it again into a folder Wren looks in, or add a folder.'
          : 'Ops can show its GitHub work and pipelines, but not Claude sessions or uncommitted changes. Clone it into a folder Wren looks in, or add a folder.'}
      </Notice>
    );
  }

  if (status === 'pipelineCantRead' && aws) {
    const since = brokenSince(aws)!;
    const signedOut = brokenWord(aws) === 'signed out' && aws.provider === 'aws';
    return (
      <Notice
        tone="failed"
        role="alert"
        title={`Pipeline can’t be read · ${aws.name} ${brokenWord(aws)} ${ageOf(since, now)} ago`}
        actions={
          <LinkButton href={accountHref(aws.id)} kind="primary" size={size}>
            Open the account
          </LinkButton>
        }
      >
        {signedOut && aws.provider === 'aws'
          ? `Pipelines below are from the last time Wren could read them. Run ${signInCommand(aws.profile)} to read them again.`
          : 'Pipelines below are from the last time Wren could read them.'}
      </Notice>
    );
  }

  return null;
}

// ---------- The three facts ----------

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="repo-fact">
      <span className="repo-fact-label">{label}</span>
      {children}
    </div>
  );
}

function ClearFolder({ path, clear }: { path: string; clear: (path: string) => void }) {
  return (
    <button type="button" className="repo-link-button" aria-label={`Clear ${path}`} onClick={() => clear(path)}>
      Clear
    </button>
  );
}

function ChangeAws({ view }: { view: RepoView }) {
  const { repo, settings, setAws } = view;
  const [open, setOpen] = useState(false);
  if (!open) {
    return (
      <button type="button" className="repo-link-button" onClick={() => setOpen(true)}>
        Change AWS account
      </button>
    );
  }
  return (
    <select
      className="repo-select"
      aria-label="AWS account"
      value={repo.awsAccountId ?? ''}
      onChange={(event) => {
        setAws(event.target.value || null);
        setOpen(false);
      }}
    >
      <option value="">None</option>
      {awsAccounts(settings).map((account) => (
        <option key={account.id} value={account.id}>
          {account.name}
        </option>
      ))}
    </select>
  );
}

function RepoFacts({ view }: { view: RepoView }) {
  const { repo, settings, github, aws, clearFolder } = view;
  const pipelines = pipelineCount(repo);
  const roots = settings.onThisPc.roots;
  const cleared = clearedFolders(repo);
  return (
    <div className="repo-facts">
      <Fact label="GitHub">
        <span className="repo-fact-main">{github?.name ?? 'No GitHub account'}</span>
        <span className="repo-fact-sub">{repo.fullName}</span>
      </Fact>
      <Fact label="AWS">
        <span className="repo-fact-main">{aws?.name ?? 'None'}</span>
        <span className="repo-fact-sub">
          {aws ? `${plural(pipelines, 'pipeline')} on this repo` : noAwsChosen(repo) ? 'You chose no AWS account for this repo' : noPipelineIn(awsAccounts(settings))}
        </span>
        {awsAccounts(settings).length > 0 && <ChangeAws view={view} />}
      </Fact>
      <Fact label="On this PC">
        {repo.folder ? (
          <>
            <span className="repo-fact-main">{repo.folder.path}</span>
            <span className="repo-fact-sub">Found by Wren · on branch {repo.folder.branch}</span>
            <ClearFolder path={repo.folder.path} clear={clearFolder} />
            {(repo.worktrees ?? []).map((tree) => (
              <span key={tree.path} className="repo-worktree">
                <span className="repo-fact-main">{tree.path}</span>
                <span className="repo-fact-sub">Worktree · on branch {tree.branch}</span>
                <ClearFolder path={tree.path} clear={clearFolder} />
              </span>
            ))}
          </>
        ) : cleared.length > 0 ? (
          <>
            <span>
              <StatusPill tone="neutral">Cleared</StatusPill>
            </span>
            <span className="repo-fact-sub">
              {cleared.length === 1 ? `You cleared ${cleared[0]}.` : `You cleared ${plural(cleared.length, 'folder')}. Wren won’t match them again.`}
            </span>
          </>
        ) : (
          <>
            <span>
              <StatusPill tone="neutral">Not on this PC</StatusPill>
            </span>
            <span className="repo-fact-sub">{roots.length > 0 ? `Wren looked in ${joinAnd(roots)}` : 'Wren has no folders to look in yet'}</span>
          </>
        )}
      </Fact>
    </div>
  );
}

function awsAccounts(settings: Settings): Account[] {
  return settings.accounts.filter((account) => account.provider === 'aws');
}

/** "No pipeline in either AWS account", or in the one there is, or none connected. */
function noPipelineIn(accounts: Account[]): string {
  if (accounts.length === 0) return 'No AWS account connected';
  if (accounts.length === 1) return `No pipeline in ${accounts[0].name}`;
  return accounts.length === 2 ? 'No pipeline in either AWS account' : 'No pipeline in any AWS account';
}

/** Mike chose None for AWS: Wren doesn't look for this repo's pipelines (not "looked and found none"). */
const noAwsChosen = (repo: WatchedRepo) => !repo.awsAccountId && repo.awsChosen === true;

const clearedFolders = (repo: WatchedRepo) => repo.clearedFolders ?? [];

/** The pipeline Mike left out that builds a branch with none bound, so the branch can say so. */
function leftOutFor(repo: WatchedRepo, branch: DeployBranch) {
  if (branch.pipeline) return undefined;
  return foundPipelines(repo).find((pipeline) => pipeline.leftOut && pipeline.branch === branch.name);
}

/** What a path box says under the branch name: its pipeline (in full), CI only, or neither. */
function stepWords(branch: DeployBranch): { kind: string; sub: string } {
  if (branch.pipeline) return { kind: branch.pipeline.name, sub: `Watches ${branch.name}` };
  if (branch.workflows.length > 0) return { kind: 'CI only', sub: branch.workflows.join(', ') };
  return { kind: 'No CI · no pipeline', sub: 'Ops shows branches and sessions only' };
}

// ---------- Path of work ----------

function PathOfWork({ repo }: { repo: WatchedRepo }) {
  return (
    <section className="repo-section" aria-labelledby="repo-path">
      <div className="repo-section-head">
        <h2 id="repo-path">Path of work</h2>
        <span className="repo-hint">Work moves left to right. Ops shows each piece of work on the furthest branch it has reached.</span>
      </div>
      <ol className="repo-path">
        <li className="repo-step" data-kind="work">
          <span className="repo-step-name">{repo.workBranches}</span>
          <span className="repo-step-kind">Work branches</span>
          <span className="repo-step-sub">Sessions work here</span>
        </li>
        {repo.deployBranches.map((branch) => {
          const words = stepWords(branch);
          const leftOut = leftOutFor(repo, branch);
          return (
            <li key={branch.name} className="repo-step">
              <span className="repo-arrow" aria-hidden="true">
                <ArrowRightIcon size={16} />
              </span>
              <span className="repo-step-name">{branch.name}</span>
              <span className="repo-step-kind">{words.kind}</span>
              <span className="repo-step-sub">{words.sub}</span>
              {leftOut && <span className="repo-step-sub">Left out: {leftOut.name}</span>}
            </li>
          );
        })}
      </ol>
    </section>
  );
}

// ---------- Deploy branches ----------

function AddBranch({ names, save, size, onDone }: { names: string[]; save: (names: string[]) => void; size: 'normal' | 'large'; onDone: () => void }) {
  const [name, setName] = useState('');
  const trimmed = name.trim();
  const taken = names.includes(trimmed);
  const add = () => {
    if (!trimmed || taken) return;
    save([...names, trimmed]);
    setName('');
    onDone();
  };
  return (
    <form
      className="repo-add"
      onSubmit={(event) => {
        event.preventDefault();
        add();
      }}
    >
      <input
        className="repo-add-input"
        data-size={size}
        aria-label="Branch name"
        placeholder="Branch name, such as production"
        value={name}
        autoFocus
        onChange={(event) => setName(event.target.value)}
      />
      <Button type="submit" kind="primary" size={size} disabled={!trimmed || taken}>
        Add
      </Button>
      {taken && <span className="repo-add-note">Already on the list</span>}
    </form>
  );
}

/**
 * A branch's name as a field, in its place: Enter saves the list with the new name where the old one was, Escape
 * (or an unchanged or empty name) leaves it as it was, and a name already on the list is refused.
 */
function RenameBranch({ name, names, save, size, onDone }: { name: string; names: string[]; save: (names: string[]) => void; size: 'normal' | 'large'; onDone: () => void }) {
  const [value, setValue] = useState(name);
  const trimmed = value.trim();
  const taken = trimmed !== name && names.includes(trimmed);
  const finish = () => {
    if (taken) return;
    if (trimmed && trimmed !== name) save(names.map((each) => (each === name ? trimmed : each)));
    onDone();
  };
  return (
    <span className="repo-rename">
      <input
        className="repo-add-input repo-rename-input"
        data-size={size}
        aria-label={`New name for ${name}`}
        value={value}
        autoFocus
        onChange={(event) => setValue(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            event.preventDefault();
            finish();
          } else if (event.key === 'Escape') {
            onDone();
          }
        }}
      />
      {taken && <span className="repo-add-note">Already on the list</span>}
    </span>
  );
}

function BranchPipeline({ repo, branch }: { repo: WatchedRepo; branch: DeployBranch }) {
  const leftOut = leftOutFor(repo, branch);
  if (leftOut) {
    return (
      <>
        <span className="repo-pipeline-none">No pipeline</span>
        <span className="repo-row-sub repo-left-out-line">You left out {leftOut.name}</span>
      </>
    );
  }
  if (branch.pipeline) {
    return (
      <>
        <span className="repo-pipeline-name">
          <CloudIcon size={15} />
          {branch.pipeline.name}
        </span>
        <span className="repo-row-sub">{pipelineFacts(branch)}</span>
      </>
    );
  }
  return (
    <>
      <span className="repo-pipeline-none">No pipeline</span>
      <span className="repo-row-sub">
        {branch.workflows.length > 0 ? `CI only: nothing deploys from ${branch.name}` : `Nothing deploys from ${branch.name}`}
      </span>
    </>
  );
}

function DeployBranches({ view }: { view: RepoView }) {
  const { repo, now, save } = view;
  const names = repo.deployBranches.map((branch) => branch.name);
  const [adding, setAdding] = useState(false);
  const [dragging, setDragging] = useState<number | null>(null);
  const [renaming, setRenaming] = useState<string | null>(null);

  return (
    <section className="repo-section" aria-labelledby="repo-branches">
      <div className="repo-section-head">
        <h2 id="repo-branches">Deploy branches, in order</h2>
        <span className="repo-hint">Drag, or use the arrows. Wren checks each branch and finds the pipeline that watches it.</span>
        <span className="spacer" />
        <Button icon={<PlusIcon size={16} />} onClick={() => setAdding((value) => !value)} aria-expanded={adding}>
          Add a branch
        </Button>
      </div>
      {adding && <AddBranch names={names} save={save} size="normal" onDone={() => setAdding(false)} />}
      <ol className="repo-rows">
        {repo.deployBranches.map((branch, index) => (
          <li
            key={branch.name}
            className="repo-row"
            data-dragging={dragging === index || undefined}
            data-missing={!branch.exists || undefined}
            draggable={renaming !== branch.name}
            onDragStart={(event) => {
              setDragging(index);
              event.dataTransfer.effectAllowed = 'move';
              event.dataTransfer.setData('text/plain', branch.name);
            }}
            onDragOver={(event) => {
              if (dragging !== null) event.preventDefault();
            }}
            onDrop={(event) => {
              event.preventDefault();
              if (dragging !== null && dragging !== index) save(reorder(names, dragging, index));
              setDragging(null);
            }}
            onDragEnd={() => setDragging(null)}
          >
            <span className="repo-grip" aria-hidden="true" />
            <span className="repo-number" aria-hidden="true">
              {index + 1}
            </span>
            <div className="repo-row-main">
              {renaming === branch.name ? (
                <RenameBranch name={branch.name} names={names} save={save} size="normal" onDone={() => setRenaming(null)} />
              ) : (
                <span className="repo-branch-name">{branch.name}</span>
              )}
              <span className="repo-row-sub" data-warn={!branch.exists || undefined}>
                {branchFacts(branch, now)}
              </span>
            </div>
            <div className="repo-row-pipeline">
              <BranchPipeline repo={repo} branch={branch} />
            </div>
            <div className="repo-row-buttons">
              <button type="button" className="repo-icon-button" data-bare aria-label={`Rename ${branch.name}`} onClick={() => setRenaming(branch.name)}>
                <PencilIcon size={16} />
              </button>
              <button type="button" className="repo-icon-button" aria-label="Move up" disabled={index === 0} onClick={() => save(moveItem(names, index, -1))}>
                <ChevronUpIcon size={16} />
              </button>
              <button type="button" className="repo-icon-button" aria-label="Move down" disabled={index === names.length - 1} onClick={() => save(moveItem(names, index, 1))}>
                <ChevronDownIcon size={16} />
              </button>
              <button type="button" className="repo-icon-button" data-bare aria-label="Remove" onClick={() => save(names.filter((name) => name !== branch.name))}>
                <TrashIcon size={16} />
              </button>
            </div>
          </li>
        ))}
      </ol>
      {repo.deployBranches.length === 0 && <p className="repo-empty">No deploy branches. Add one, such as production.</p>}
    </section>
  );
}

function EmptyBox({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="repo-empty-box">
      <span className="repo-empty-box-title">{title}</span>
      <span className="repo-row-sub">{children}</span>
    </div>
  );
}

/** set-repo-A-no-ci: when no AWS account has a pipeline for this repo, say where Wren looked. */
function NoPipelines({ view, idPrefix = '' }: { view: RepoView; idPrefix?: string }) {
  if (pipelineCount(view.repo) > 0 || foundPipelines(view.repo).length > 0) return null;
  const accounts = awsAccounts(view.settings);
  if (noAwsChosen(view.repo)) {
    return (
      <section className="repo-workflows" aria-labelledby={`${idPrefix}repo-pipelines`}>
        <h2 id={`${idPrefix}repo-pipelines`} className="repo-eyebrow">
          Pipelines
        </h2>
        <EmptyBox title="No AWS account chosen">Wren doesn’t look for pipelines for this repo. Ops leaves out its Pipeline section.</EmptyBox>
      </section>
    );
  }
  return (
    <section className="repo-workflows" aria-labelledby={`${idPrefix}repo-pipelines`}>
      <h2 id={`${idPrefix}repo-pipelines`} className="repo-eyebrow">
        Pipelines
      </h2>
      <EmptyBox title="No pipeline builds this repo">
        {accounts.length > 0
          ? `Checked ${joinAnd(accounts.map((account) => account.name))}. That’s fine for a repo that runs only on this PC; Ops leaves out its Pipeline section.`
          : 'No AWS account is connected, so Wren had nowhere to look. Ops leaves out its Pipeline section.'}
      </EmptyBox>
    </section>
  );
}

const foundPipelines = (repo: WatchedRepo) => repo.pipelines ?? [];

/**
 * Item 10: pipelines in the order of the branches they build on the path, left-out ones in their place; pipelines
 * building a branch not on the path come last, by name.
 */
export function pipelinesInPathOrder<T extends { name: string; branch: string }>(pipelines: T[], branchNames: string[]): T[] {
  const place = (pipeline: T) => {
    const index = branchNames.indexOf(pipeline.branch);
    return index < 0 ? branchNames.length : index;
  };
  return [...pipelines].sort((a, b) => place(a) - place(b) || a.name.localeCompare(b.name));
}

/**
 * Why the last pipeline check failed, in plain words as the account pages say it. The AWS action shows only for a
 * refused permission, in brackets after the words.
 */
export function checkFailedWords(failed: PipelineCheckFailure, aws: Account | undefined): string {
  const account = aws?.name ?? 'the AWS account';
  const words: Record<FailingReason, string> = {
    signedOut: `${account} is signed out`,
    unreachable: 'Wren couldn’t reach AWS',
    accessDenied: 'not allowed to read pipelines',
    badToken: `${account} wasn’t accepted`,
    profileNotFound: aws?.provider === 'aws' ? `there’s no profile ${aws.profile} on this PC` : 'its AWS profile isn’t on this PC',
  };
  return failed.reason === 'accessDenied' && failed.action ? `${words.accessDenied} (${failed.action})` : words[failed.reason];
}

/** The pipelines the last check found, each of which can be left out (it then binds to no deploy branch). */
function Pipelines({ view, idPrefix = '', large = false }: { view: RepoView; idPrefix?: string; large?: boolean }) {
  const { repo, now, aws, setLeftOut } = view;
  const found = pipelinesInPathOrder(
    foundPipelines(repo),
    repo.deployBranches.map((branch) => branch.name),
  );
  if (found.length === 0) return null;
  const leftOut = found.filter((pipeline) => pipeline.leftOut).map((pipeline) => pipeline.name);
  const failed = repo.pipelineCheckFailed;
  return (
    <section className="repo-workflows" aria-labelledby={`${idPrefix}repo-pipelines`}>
      <h2 id={`${idPrefix}repo-pipelines`} className="repo-eyebrow">
        Pipelines
      </h2>
      <p className="repo-row-sub">
        {repo.pipelinesCheckedAt ? `Checked ${ageOf(repo.pipelinesCheckedAt, now)} ago` : 'Not checked yet'}
        {failed &&
          ` · The last check failed ${ageOf(failed.at, now)} ago: ${checkFailedWords(failed, aws)}. These are from the last check that passed.`}
      </p>
      {/* Each name gets a line of its own, in full: pipeline names run long, unlike workflow files. */}
      <ul className="repo-found-list">
        {found.map((pipeline) => {
          const label = pipeline.leftOut ? 'Include' : 'Leave out';
          const toggle = () => setLeftOut(pipeline.leftOut ? leftOut.filter((name) => name !== pipeline.name) : [...leftOut, pipeline.name]);
          return (
            <li key={pipeline.name} data-left-out={pipeline.leftOut || undefined}>
              <span className="repo-found-name">{pipeline.name}</span>
              <span className="repo-found-line">
                <span className="repo-row-sub">
                  {`Builds ${pipeline.branch} · ${plural(pipeline.stages, 'stage')}${pipeline.approval ? ', one waits for your approval' : ''}`}
                </span>
                {pipeline.leftOut && <StatusPill tone="neutral">Left out</StatusPill>}
                {/* On the strip it's a 48px button, like every tap target there; the normal layout keeps a text link. */}
                {large ? (
                  <Button size="large" aria-label={`${label} ${pipeline.name}`} onClick={toggle}>
                    {label}
                  </Button>
                ) : (
                  <button type="button" className="repo-link-button" aria-label={`${label} ${pipeline.name}`} onClick={toggle}>
                    {label}
                  </button>
                )}
              </span>
            </li>
          );
        })}
      </ul>
    </section>
  );
}

/** No CI: the server says so once it has listed the workflows; an older answer without the field falls back to the empty list. */
function hasNoCi(repo: WatchedRepo): boolean {
  return repo.noCi ?? repo.workflows.length === 0;
}

function NoWorkflows({ repo }: { repo: WatchedRepo }) {
  const branch = repo.deployBranches[0]?.name;
  if (!hasNoCi(repo)) return <p className="repo-strip-muted">Wren hasn’t listed this repo’s workflows yet.</p>;
  return (
    <EmptyBox title="No workflows in this repo">
      {`Wren looked in .github/workflows${branch ? ` on ${branch}` : ''}. Ops won’t show CI runs for it; add a workflow on GitHub and Wren finds it at the next check.`}
    </EmptyBox>
  );
}

function Workflows({ repo }: { repo: WatchedRepo }) {
  return (
    <section className="repo-workflows" aria-labelledby="repo-workflows">
      <h2 id="repo-workflows" className="repo-eyebrow">
        GitHub Actions workflows{repo.workflows.length > 0 ? ' · found, nothing to set' : ''}
      </h2>
      {repo.workflows.length === 0 ? (
        <NoWorkflows repo={repo} />
      ) : (
        <ul className="repo-workflow-list">
          {repo.workflows.map((workflow) => (
            <li key={workflow.file}>
              <span className="repo-workflow-file">{workflow.file}</span>
              <span className="repo-workflow-name">{workflow.name}</span>
              <span className="repo-row-sub">{workflow.runsOn}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

// ---------- The page ----------

function useRepoActions(repo: WatchedRepo) {
  const [busy, setBusy] = useState<'check' | 'look' | null>(null);
  const [error, setError] = useState<string | null>(null);

  const run = async (what: () => Promise<unknown>, message: string) => {
    setError(null);
    try {
      await what();
    } catch {
      setError(message);
    }
  };

  return {
    busy,
    error,
    save: (names: string[]) => void run(() => settingsApi.setBranches(repo.fullName, names), 'Wren couldn’t save the branches. Try again.'),
    setAws: (awsAccountId: string | null) => void run(() => settingsApi.setRepoAws(repo.fullName, awsAccountId), 'Wren couldn’t change the AWS account. Try again.'),
    clearFolder: (path: string) => void run(() => settingsApi.clearFolder(repo.fullName, path), 'Wren couldn’t clear that folder. Try again.'),
    setLeftOut: (names: string[]) => void run(() => settingsApi.setLeftOut(repo.fullName, names), 'Wren couldn’t save the pipelines left out. Try again.'),
    check: async () => {
      setBusy('check');
      await run(() => settingsApi.checkRepo(repo.fullName), 'Wren couldn’t check this repo. Try again.');
      setBusy(null);
    },
    lookAgain: async () => {
      setBusy('look');
      await run(() => settingsApi.lookAgain(), 'Wren couldn’t look again. Try again.');
      setBusy(null);
    },
    stop: () => void run(async () => {
      await settingsApi.stopWatching(repo.fullName);
      pageNav.go(SETTINGS_HREF);
    }, 'Wren couldn’t stop watching this repo. Try again.'),
  };
}

/** A watched repo's page (set-repo-A and its states): its accounts, folder, path of work and deploy branches. */
export function WatchedRepoPage({ settings, now, layout, repo }: SettingsPageProps & { repo: WatchedRepo }) {
  const actions = useRepoActions(repo);
  const view: RepoView = {
    repo,
    settings,
    now,
    github: findAccount(settings, repo.githubAccountId),
    aws: findAccount(settings, repo.awsAccountId),
    save: actions.save,
    setAws: actions.setAws,
    clearFolder: actions.clearFolder,
    setLeftOut: actions.setLeftOut,
  };
  return layout === 'strip' ? <StripRepo view={view} actions={actions} /> : <NormalRepo view={view} actions={actions} />;
}

type Actions = ReturnType<typeof useRepoActions>;

function NormalRepo({ view, actions }: { view: RepoView; actions: Actions }) {
  const { repo } = view;
  return (
    <SettingsFrame narrow>
      <div className="repo-header">
        <BackLink href={WATCHED_REPOS_HREF}>Watched repos</BackLink>
        <h1>{repo.repo}</h1>
        {/* Plain words, no dot: a green dot would read as OK beside a "can't be read" notice. */}
        <span className="repo-watched">Watched</span>
        <span className="spacer" />
        <Button icon={<RefreshIcon size={16} />} onClick={actions.check} disabled={actions.busy === 'check'}>
          {actions.busy === 'check' ? 'Checking…' : 'Check now'}
        </Button>
        <Button kind="ghost" onClick={actions.stop}>
          Stop watching
        </Button>
      </div>
      {actions.error && (
        <p className="repo-error" role="alert">
          {actions.error}
        </p>
      )}
      <RepoNotice view={view} onLookAgain={actions.lookAgain} />
      <RepoFacts view={view} />
      <hr className="repo-rule" />
      <PathOfWork repo={repo} />
      <DeployBranches view={view} />
      <div className="repo-bottom" data-two={pipelineCount(repo) === 0 || foundPipelines(repo).length > 0 || undefined}>
        <NoPipelines view={view} />
        <Pipelines view={view} />
        <Workflows repo={repo} />
      </div>
    </SettingsFrame>
  );
}

// ---------- The strip ----------

function StripRepo({ view, actions }: { view: RepoView; actions: Actions }) {
  const { repo, now, github, aws, save } = view;
  const names = repo.deployBranches.map((branch) => branch.name);
  const [adding, setAdding] = useState(false);
  const [renaming, setRenaming] = useState<string | null>(null);
  const where =[github?.name, aws?.name, repo.folder ? 'on this PC' : 'not on this PC'].filter(Boolean).join(' · ');

  return (
    <div className="repo-strip">
      <div className="repo-strip-header">
        <a href={WATCHED_REPOS_HREF} className="repo-strip-back">
          <BackIcon size={22} />
          Watched repos
        </a>
        <h1>{repo.repo}</h1>
        <span className="repo-strip-where">{where}</span>
        <span className="spacer" />
        <Button size="large" icon={<PlusIcon size={20} />} onClick={() => setAdding((value) => !value)} aria-expanded={adding}>
          Add a branch
        </Button>
        <Button size="large" icon={<RefreshIcon size={20} />} onClick={actions.check} disabled={actions.busy === 'check'}>
          {actions.busy === 'check' ? 'Checking…' : 'Check now'}
        </Button>
      </div>
      {adding && <AddBranch names={names} save={save} size="large" onDone={() => setAdding(false)} />}
      {actions.error && (
        <p className="repo-error" role="alert">
          {actions.error}
        </p>
      )}
      <RepoNotice view={view} onLookAgain={actions.lookAgain} size="large" />
      <div className="repo-strip-path">
        <div className="repo-strip-work">
          <span className="repo-strip-mono">{repo.workBranches}</span>
          <span className="repo-strip-muted">
            Work branches. {repo.workflows.length > 0 ? 'Sessions and CI live' : 'Sessions live'} here until work reaches {names[0] ?? 'a deploy branch'}.
          </span>
        </div>
        {repo.deployBranches.map((branch, index) => (
          <div key={branch.name} className="repo-strip-item">
            <span className="repo-arrow" aria-hidden="true">
              <ArrowRightIcon size={24} />
            </span>
            <article className="repo-strip-card" aria-label={branch.name}>
              <div className="repo-strip-card-head">
                <span className="repo-number" data-large aria-hidden="true">
                  {index + 1}
                </span>
                {renaming === branch.name ? (
                  <RenameBranch name={branch.name} names={names} save={save} size="large" onDone={() => setRenaming(null)} />
                ) : (
                  <span className="repo-strip-mono">{branch.name}</span>
                )}
              </div>
              <span className="repo-strip-fact" data-warn={!branch.exists || undefined}>
                {branch.exists ? `Branch exists${branch.lastPushAt ? ` · last push ${ageOf(branch.lastPushAt, now)} ago` : ''}` : 'Branch not found on GitHub'}
              </span>
              <hr className="repo-rule" />
              {branch.pipeline ? (
                <>
                  <span className="repo-strip-pipeline">{branch.pipeline.name}</span>
                  <span className="repo-strip-fact">
                    <CloudIcon size={16} /> {pipelineFacts(branch)}
                  </span>
                </>
              ) : (
                <>
                  <span className="repo-strip-pipeline">{branch.workflows.length > 0 ? 'No pipeline · CI only' : 'No CI · no pipeline'}</span>
                  <span className="repo-strip-fact">{branch.workflows.length > 0 ? branch.workflows.join(', ') : `No workflows run here · nothing deploys from ${branch.name}`}</span>
                  {leftOutFor(repo, branch) && <span className="repo-strip-fact repo-left-out-line">You left out {leftOutFor(repo, branch)!.name}</span>}
                </>
              )}
              <span className="spacer" />
              <div className="repo-strip-buttons">
                <button type="button" className="repo-icon-button" data-large aria-label={`Rename ${branch.name}`} onClick={() => setRenaming(branch.name)}>
                  <PencilIcon size={22} />
                </button>
                <button type="button" className="repo-icon-button" data-large aria-label="Move left" disabled={index === 0} onClick={() => save(moveItem(names, index, -1))}>
                  <BackIcon size={22} />
                </button>
                <button type="button" className="repo-icon-button" data-large aria-label="Move right" disabled={index === names.length - 1} onClick={() => save(moveItem(names, index, 1))}>
                  <ChevronIcon size={22} />
                </button>
                <button type="button" className="repo-icon-button" data-large aria-label="Remove" onClick={() => save(names.filter((name) => name !== branch.name))}>
                  <TrashIcon size={22} />
                </button>
              </div>
            </article>
          </div>
        ))}
      </div>
      {repo.deployBranches.length === 0 && <p className="repo-empty">No deploy branches. Add one, such as production.</p>}
      <NoPipelines view={view} idPrefix="strip-" />
      <Pipelines view={view} idPrefix="strip-" large />
      {/* Item 31: the same small label head as Pipelines above it. */}
      <section className="repo-workflows" aria-labelledby="strip-repo-workflows">
        <h2 id="strip-repo-workflows" className="repo-eyebrow">
          GitHub Actions workflows{repo.workflows.length > 0 ? ` · ${plural(repo.workflows.length, 'workflow')}` : ''}
        </h2>
        {repo.workflows.length === 0 ? (
          <NoWorkflows repo={repo} />
        ) : (
          <p className="repo-strip-muted">{repo.workflows.map((workflow) => workflow.file).join(', ')}</p>
        )}
      </section>
    </div>
  );
}
