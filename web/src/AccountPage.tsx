import { useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import type { SettingsPageProps } from './Settings';
import { AddAccountDialog, clockOrDay, daysUntil, regionLabel } from './AddAccountDialog';
import { CloudIcon, KeyIcon, RefreshIcon, TrashIcon } from './icons';
import { settingsApi } from './settingsApi';
import {
  Button,
  BackLink,
  Command,
  Facts,
  Notice,
  OkStatus,
  Panel,
  ProviderTile,
  SettingsDialog,
  SettingsFrame,
  StatusPill,
  WatchedRepoRow,
} from './SettingsParts';
import {
  SETTINGS_HREF,
  accountState,
  ageOf,
  brokenSince,
  expiresAt,
  findAccount,
  formatAccountNumber,
  formatDay,
  formatDayTime,
  joinAnd,
  plural,
  shortRepo,
  signInCommand,
  watchedOn,
  type Account,
  type AccountState,
  type AwsAccount,
  type GitHubAccount,
  type Settings,
} from './settingsModel';
import { formatClock } from './time';
import './settings-accounts.css';

/**
 * One account's own page, from Design's boards set-acc-A-{ok,expiring,expired,failing,remove}: its name and state,
 * what to do about it, the facts Wren holds (never the token), and what it feeds. Replace and Remove open dialogs.
 */

const REASON_BADGES = { signedOut: 'Sign-in ended', unreachable: 'Not answering', accessDenied: 'Access denied', badToken: 'Token not accepted', profileNotFound: 'Profile not found' };

/** The badge by the name. A broken account is a tinted red pill, an expiring token a solid amber one. */
function Badge({ account, state, now }: { account: Account; state: AccountState; now: Date }) {
  let badge: ReactNode;
  if (state === 'ok') {
    badge = <OkStatus />;
  } else if (state === 'expiringSoon') {
    badge = (
      <StatusPill tone="waiting" solid>
        Expires in {daysUntil(expiresAt(account)!, now)}
      </StatusPill>
    );
  } else if (account.health.state === 'expired') {
    badge = <StatusPill tone="failed">{account.provider === 'aws' ? 'Sign-in ended' : `Expired ${ageOf(account.health.since, now)} ago`}</StatusPill>;
  } else if (account.health.state === 'failing') {
    badge = <StatusPill tone="failed">{REASON_BADGES[account.health.reason]}</StatusPill>;
  }
  return <span className="sa-badge">{badge}</span>;
}

/** "Last good check": how long ago while fine, else the moment itself ("Today 11:52 AM CT", "Nov 30, 2:09 PM CT"). */
function lastGood(account: Account, state: AccountState, now: Date): string {
  if (!account.lastGoodAt) return 'Never';
  if (state === 'ok' || state === 'expiringSoon') return `${ageOf(account.lastGoodAt, now)} ago`;
  const sameDay = formatDay(account.lastGoodAt, now) === formatDay(now.toISOString(), now);
  return sameDay ? `Today ${formatClock(new Date(account.lastGoodAt))}` : formatDayTime(account.lastGoodAt, now);
}

function githubFacts(account: GitHubAccount, state: AccountState, now: Date): [string, ReactNode][] {
  let expires = 'Doesn’t expire';
  if (account.expiresAt) {
    const past = new Date(account.expiresAt).getTime() <= now.getTime();
    expires = `${formatDay(account.expiresAt, now)} · ${past ? `${ageOf(account.expiresAt, now)} ago` : `in ${daysUntil(account.expiresAt, now)}`}`;
  }
  return [
    ['Signed in as', account.login === account.owner ? account.login : `${account.login} in ${account.owner}`],
    ['Token', `Ends …${account.tokenLast4} · saved on this PC, never shown`],
    ['Permissions', `Read-only: ${account.permissions.join(', ')}`],
    ['Expires', expires],
    ['Last good check', lastGood(account, state, now)],
  ];
}

function awsFacts(account: AwsAccount, state: AccountState, now: Date): [string, ReactNode][] {
  const rows: [string, ReactNode][] = [
    ['Profile', `${account.profile} · ${account.profileKind === 'sso' ? 'SSO' : 'Access keys'}`],
    ['Region', regionLabel(account.region)],
    ['Account', formatAccountNumber(account.accountNumber)],
    ['Signed in as', account.signedInAs],
  ];
  if (state === 'ok' && account.signInEndsAt && new Date(account.signInEndsAt).getTime() > now.getTime()) {
    rows.push(['Sign-in lasts', `Until ${clockOrDay(account.signInEndsAt, now)}`]);
  }
  rows.push(['Last good check', lastGood(account, state, now)]);
  return rows;
}

export function AccountPage({ settings, now, account }: SettingsPageProps & { account: Account }) {
  const state = accountState(account, now);
  const repos = watchedOn(account, settings);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(account.name);
  const [checking, setChecking] = useState(false);
  const [replacing, setReplacing] = useState(false);
  const [removing, setRemoving] = useState(false);
  const [problem, setProblem] = useState(false);
  const saving = useRef(false);

  async function checkNow() {
    setChecking(true);
    setProblem(false);
    try {
      await settingsApi.checkAccount(account.id);
    } catch {
      setProblem(true);
    }
    setChecking(false);
  }

  function startRename() {
    setDraft(account.name);
    setEditing(true);
  }

  async function saveRename() {
    const name = draft.trim();
    if (!name || name === account.name) {
      setEditing(false);
      return;
    }
    saving.current = true;
    try {
      await settingsApi.rename(account.id, name);
      setEditing(false);
    } catch {
      setProblem(true);
    }
    saving.current = false;
  }

  function onRenameKey(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'Enter') {
      event.preventDefault();
      void saveRename();
    } else if (event.key === 'Escape') {
      event.stopPropagation();
      setEditing(false);
    }
  }

  const replaceLabel = account.provider === 'github' ? 'Replace the token' : 'Change profile or region';
  const replaceButton = (kind: 'secondary' | 'primary' | 'amber') => (
    <Button kind={kind} icon={<KeyIcon size={15} />} onClick={() => setReplacing(true)}>
      {replaceLabel}
    </Button>
  );
  const checkButton = (
    <Button icon={<RefreshIcon size={15} />} disabled={checking} onClick={() => void checkNow()}>
      Check now
    </Button>
  );

  return (
    <SettingsFrame narrow>
      <BackLink href={SETTINGS_HREF}>Settings</BackLink>

      <div className="sa-head">
        <ProviderTile provider={account.provider} size={47} />
        {editing ? (
          <input
            className="sa-input sa-rename"
            aria-label="Account name"
            autoFocus
            value={draft}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={onRenameKey}
            onBlur={() => !saving.current && setEditing(false)}
          />
        ) : (
          <h1 className="sa-name">{account.name}</h1>
        )}
        <Badge account={account} state={state} now={now} />
        <span className="sa-spacer" />
        {checkButton}
        <Button kind="ghost" disabled={editing} onClick={startRename}>
          Rename
        </Button>
        <Button kind="ghost" icon={<TrashIcon size={15} />} onClick={() => setRemoving(true)}>
          Remove
        </Button>
      </div>

      {problem && (
        <p className="sa-empty" role="alert">
          Wren couldn’t do that. Try again.
        </p>
      )}

      <StateNotice account={account} state={state} repoCount={repos.length} settings={settings} now={now} checkButton={checkButton} replaceButton={replaceButton} />

      <div className="sa-columns">
        <Panel className="sa-facts-panel">
          <Facts rows={account.provider === 'github' ? githubFacts(account, state, now) : awsFacts(account, state, now)} />
          <div className="sa-buttons">{replaceButton('secondary')}</div>
        </Panel>
        {account.provider === 'github' ? <FeedsRepos repos={repos} settings={settings} /> : <PipelinesRead account={account} settings={settings} />}
      </div>

      {replacing && <AddAccountDialog settings={settings} now={now} replace={account} onClose={() => setReplacing(false)} />}
      {removing && <RemoveDialog account={account} settings={settings} onClose={() => setRemoving(false)} />}
    </SettingsFrame>
  );
}

/** What to do about the state: a Notice for each way an account can need Mike; none while it's fine. */
function StateNotice({
  account,
  state,
  repoCount,
  settings,
  now,
  checkButton,
  replaceButton,
}: {
  account: Account;
  state: AccountState;
  repoCount: number;
  settings: Settings;
  now: Date;
  checkButton: ReactNode;
  replaceButton: (kind: 'secondary' | 'primary' | 'amber') => ReactNode;
}) {
  if (state === 'ok') return null;

  if (state === 'expiringSoon') {
    const ends = expiresAt(account)!;
    return (
      <Notice
        tone="waiting"
        title={`The token ends ${formatDay(ends, now)}, in ${daysUntil(ends, now)}`}
        actions={replaceButton('amber')}
      >
        Make a new one on GitHub with the same permissions and paste it here. Nothing stops until then.
      </Notice>
    );
  }

  const since = brokenSince(account)!;
  const reason = account.health.state === 'failing' ? account.health.reason : null;

  if (account.provider === 'github') {
    if (account.health.state === 'expired') {
      const reposWords = repoCount === 0 ? 'Ops can’t read it' : `Ops can’t read ${plural(repoCount, 'repo')}`;
      const feeds = watchedOn(account, settings).some((repo) => repo.awsAccountId !== null);
      return (
        <Notice
          tone="failed"
          role="alert"
          title={`The token expired ${ageOf(since, now)} ago, ${formatDay(since, now)} at ${formatClock(new Date(since))}`}
          actions={replaceButton('primary')}
        >
          Since then {reposWords}: no CI runs, branches or issues for {repoCount === 0 ? 'its repos' : 'them'}.{feeds ? ' Pipelines still show; they come from AWS.' : ''}
        </Notice>
      );
    }
    if (reason === 'badToken') {
      return (
        <Notice tone="failed" role="alert" title="GitHub doesn’t accept the token" actions={replaceButton('primary')}>
          It may have been deleted on GitHub. Make a new one with the same permissions and paste it here.
        </Notice>
      );
    }
    return (
      <Notice tone="failed" role="alert" title={reason === 'accessDenied' ? 'GitHub says the token can’t read' : 'Can’t reach GitHub'} actions={checkButton}>
        {reason === 'accessDenied' ? 'Check the token’s permissions on GitHub, or replace it.' : `No answer since ${formatDay(since, now)}. Wren keeps trying; press Check now to try right away.`}
      </Notice>
    );
  }

  // AWS: an ended sign-in is the usual one, and it has a command.
  if (account.health.state === 'expired' || reason === 'signedOut') {
    return (
      <Notice
        tone="failed"
        role="alert"
        title={`Sign-in ended ${ageOf(since, now)} ago`}
        actions={
          <>
            <Command>{signInCommand(account.profile)}</Command>
            {checkButton}
          </>
        }
      >
        Run this in a terminal, then press Check now. Wren keeps no AWS keys; it uses the AWS CLI’s sign-in.
      </Notice>
    );
  }
  if (reason === 'accessDenied') {
    return (
      <Notice tone="failed" role="alert" title="Not allowed to read pipelines" actions={checkButton}>
        The role needs read access to CodePipeline. Change it in AWS, then press Check now.
      </Notice>
    );
  }
  return (
    <Notice tone="failed" role="alert" title="Can’t reach AWS" actions={checkButton}>
      No answer since {formatDay(since, now)}. Wren keeps trying; press Check now to try right away.
    </Notice>
  );
}

function FeedsRepos({ repos, settings }: { repos: ReturnType<typeof watchedOn>; settings: Settings }) {
  return (
    <section className="sa-feeds" aria-label="Feeds these watched repos">
      <div className="sa-list-title">
        <h2>Feeds these watched repos</h2>
        <span className="set-count">{repos.length}</span>
      </div>
      {repos.length === 0 ? (
        <Panel>
          <p className="sa-empty">No watched repos use it yet.</p>
        </Panel>
      ) : (
        <Panel className="set-repo-list">
          {repos.map((repo) => (
            <WatchedRepoRow key={repo.fullName} repo={repo} settings={settings} />
          ))}
        </Panel>
      )}
    </section>
  );
}

/** An AWS account feeds pipelines, not repos: each one it reads, with the repo and branch it builds. */
function PipelinesRead({ account, settings }: { account: AwsAccount; settings: Settings }) {
  const broken = account.health.state === 'expired' || account.health.state === 'failing';
  const rows = watchedOn(account, settings).flatMap((repo) =>
    repo.deployBranches.flatMap((branch) => (branch.pipeline ? [{ key: `${repo.fullName}:${branch.name}`, name: branch.pipeline.name, where: `${repo.repo} · ${branch.name}` }] : [])),
  );
  return (
    <section className="sa-feeds" aria-label="Pipelines it reads">
      <div className="sa-list-title">
        <h2>Pipelines it reads</h2>
        <span className="set-count">{rows.length}</span>
      </div>
      {rows.length === 0 ? (
        <Panel>
          <p className="sa-empty">No watched repo has a pipeline here yet.</p>
        </Panel>
      ) : (
        <Panel className="set-repo-list">
          {rows.map((row) => (
            <div key={row.key} className="sa-pipeline">
              <CloudIcon size={18} />
              <span className="sa-pipeline-name">{row.name}</span>
              <span className="sa-pipeline-repo">{row.where}</span>
              {broken ? <StatusPill tone="failed">Can’t be read</StatusPill> : <OkStatus />}
            </div>
          ))}
        </Panel>
      )}
    </section>
  );
}

/** Remove, from set-acc-A-remove: what stops showing, and whether to stop watching those repos as well. */
function RemoveDialog({ account, settings, onClose }: { account: Account; settings: Settings; onClose: () => void }) {
  const repos = watchedOn(account, settings);
  const [unwatch, setUnwatch] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);

  // The other account that keeps feeding those repos: a GitHub account's repos still get pipelines from AWS, and the reverse.
  const others = [
    ...new Set(
      repos.flatMap((repo) => {
        const other = findAccount(settings, account.provider === 'github' ? repo.awsAccountId : repo.githubAccountId);
        return other ? [other.name] : [];
      }),
    ),
  ];

  async function remove() {
    setBusy(true);
    setFailed(false);
    try {
      await settingsApi.removeAccount(account.id, unwatch);
      window.location.assign(SETTINGS_HREF);
    } catch {
      setFailed(true);
      setBusy(false);
    }
  }

  const what = account.provider === 'github' ? 'GitHub work' : 'pipelines';
  return (
    <SettingsDialog
      label={`Remove ${account.name}?`}
      onClose={onClose}
      width={600}
      footer={
        <>
          <Button onClick={onClose}>Keep it</Button>
          <Button className="sa-danger" icon={<TrashIcon size={15} />} disabled={busy} onClick={() => void remove()}>
            Remove
          </Button>
        </>
      }
    >
      <h2 className="sa-title">Remove {account.name}?</h2>
      <p className="sa-remove-text">
        {account.provider === 'github'
          ? 'Wren deletes its token from this PC. Nothing changes on GitHub; delete the token there too if you no longer need it.'
          : 'Wren forgets this account. Nothing changes in AWS: the profile stays in ~/.aws/config.'}
      </p>
      {repos.length > 0 && (
        <>
          <div className="sa-remove-box">
            <strong>
              {repos.length === 1 ? 'This watched repo stops' : `These ${repos.length} watched repos stop`} showing {what} in Ops:
            </strong>
            <span>{repos.map((repo) => shortRepo(repo.repo)).join(', ')}</span>
          </div>
          <label className="sa-check">
            <input type="checkbox" checked={unwatch} onChange={(event) => setUnwatch(event.target.checked)} />
            Also stop watching {repos.length === 1 ? 'it' : 'them'}
          </label>
          {others.length > 0 && (
            <span className="sa-hint">
              {account.provider === 'github'
                ? `Their pipelines keep showing: those come from ${joinAnd(others)}.`
                : `Their GitHub work keeps showing: that comes from ${joinAnd(others)}.`}
            </span>
          )}
        </>
      )}
      {failed && (
        <span className="sa-hint" role="alert">
          Wren couldn’t remove it. Try again.
        </span>
      )}
    </SettingsDialog>
  );
}
