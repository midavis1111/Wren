import { useEffect, useState, type ReactNode } from 'react';
import { AreaIcon, BranchIcon, InfoIcon, KeyIcon, PlusIcon, RefreshIcon } from './icons';
import type { SettingsPageProps } from './Settings';
import { AddAccountDialog } from './AddAccountDialog';
import { settingsApi } from './settingsApi';
import {
  accountHref,
  accountState,
  ageOf,
  brokenSince,
  brokenWord,
  formatAccountNumber,
  formatDay,
  formatDayTime,
  isBroken,
  joinAnd,
  pickHref,
  pipelineCount,
  pipelinesCantRead,
  plural,
  possessives,
  problems,
  settingsView,
  shortRepo,
  signInCommand,
  untilOf,
  watchedOn,
  type Account,
  type Problem,
  type Provider,
  type Settings,
} from './settingsModel';
import {
  Button,
  Command,
  Dot,
  LinkButton,
  Notice,
  OkStatus,
  Panel,
  ProviderIcon,
  ProviderTile,
  RowChevron,
  SectionTitle,
  SettingsFrame,
  StatusPill,
  WatchedRepoRow,
} from './SettingsParts';
import './settings-home.css';
import './settings-test.css';

/** Where the Test page is (#34). */
const TEST_HREF = '/settings/test';

/** Which dialog is open over the page: adding an account (on a provider), or replacing one's token or profile. */
type DialogState = { provider?: Provider; replace?: Account } | null;

const capitalize = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** The ways an account can be shown, most urgent first. */
interface AccountView {
  tone: 'failed' | 'waiting' | 'ok';
  /** The pill's words; null when the account is OK (a green dot and "OK" instead). */
  pill: string | null;
  /** The small line under the status. */
  line: string;
}

/** What an account says at the right of its row, and on its strip tile. */
function accountView(account: Account, settings: Settings, now: Date): AccountView {
  const state = accountState(account, now);
  const checked = `checked ${ageOf(account.checkedAt, now)} ago`;
  if (state === 'expired' || state === 'failing') {
    const since = brokenSince(account)!;
    const left =
      account.provider === 'github'
        ? `${plural(watchedOn(account, settings).length, 'watched repo')} can’t be read`
        : `${plural(pipelinesCantRead(account, settings), 'pipeline')} can’t be read`;
    if (account.provider === 'github' && state === 'expired') return { tone: 'failed', pill: `Expired ${ageOf(since, now)} ago`, line: `${formatDay(since, now)} · ${left}` };
    const signedOut = account.provider === 'aws' && (state === 'expired' || (account.health.state === 'failing' && account.health.reason === 'signedOut'));
    return { tone: 'failed', pill: signedOut ? 'Sign-in ended' : capitalize(brokenWord(account)), line: `${ageOf(since, now)} ago · ${left}` };
  }
  if (state === 'expiringSoon') {
    const ends = account.health.state === 'expiringSoon' ? account.health.expiresAt : account.provider === 'github' ? account.expiresAt! : '';
    return { tone: 'waiting', pill: `Expires in ${untilOf(ends, now)}`, line: `${formatDay(ends, now)} · ${checked}` };
  }
  if (account.provider === 'github') {
    return { tone: 'ok', pill: null, line: `${account.expiresAt ? `Expires ${formatDay(account.expiresAt, now)}` : 'No expiry'} · ${checked}` };
  }
  return { tone: 'ok', pill: null, line: `${plural(account.pipelineCount, 'pipeline')} · ${checked}` };
}

/**
 * "mdavis-lh in laurens-hope · Token ending …a7Q2", or the profile, region and account number for AWS.
 * "Token ending …a7Q2" never breaks inside; on a narrow row the login takes its own line first.
 */
function accountSubtitle(account: Account): ReactNode {
  if (account.provider === 'github') {
    const who = account.login === account.owner ? account.login : `${account.login} in ${account.owner}`;
    return (
      <>
        {who} · <span className="sh-nowrap">Token ending …{account.tokenLast4}</span>
      </>
    );
  }
  return `Profile ${account.profile} · ${account.region} · Account ${formatAccountNumber(account.accountNumber)}`;
}

/**
 * Settings home, from Design's boards: what needs Mike, the accounts Ops reads with, what it found on this PC, and
 * the repos it watches. `section` is "accounts" or "watched-repos" when the address was one of those tools: that
 * section is scrolled into view.
 */
export function SettingsHome(props: SettingsPageProps & { section?: string }) {
  const [dialog, setDialog] = useState<DialogState>(null);
  // The dialog stays at one place in the tree: the first account connected on day one turns the page busy
  // under it, and it must keep showing its result rather than start over.
  return (
    <>
      <HomeBody {...props} open={setDialog} />
      {dialog && <AddAccountDialog settings={props.settings} now={props.now} provider={dialog.provider} replace={dialog.replace} onClose={() => setDialog(null)} />}
    </>
  );
}

function HomeBody({ settings, now, layout, section, open: setDialog }: SettingsPageProps & { section?: string; open: (dialog: DialogState) => void }) {
  const [error, setError] = useState<string | null>(null);
  const dayOne = settingsView(settings) === 'dayOne';

  useEffect(() => {
    if (section === 'accounts' || section === 'watched-repos') document.getElementById(section)?.scrollIntoView?.({ block: 'start' });
  }, [section]);

  /** Runs a call to the server; a failure is said once, on the page. */
  const run = async (call: () => Promise<unknown>) => {
    setError(null);
    try {
      await call();
    } catch {
      setError('Wren couldn’t start that. Try again.');
    }
  };

  const shared = { settings, now, open: setDialog, run };

  if (layout === 'strip') {
    return (
      <div className="sh-strip" data-day-one={dayOne || undefined}>
        <StripSummary {...shared} dayOne={dayOne} />
        {dayOne ? (
          <div className="sh-strip-steps">
            <DayOne settings={settings} large open={setDialog} />
          </div>
        ) : (
          <StripTiles {...shared} />
        )}
        {error && (
          <p className="sh-error" role="alert">
            {error}
          </p>
        )}
      </div>
    );
  }

  if (dayOne) {
    return (
      <div className="sh-day-one">
        <h1 className="sh-title">Settings</h1>
        <p className="sh-lead">Ops is empty because nothing is connected yet. Three steps, about five minutes. You only do this once.</p>
        <DayOne settings={settings} open={setDialog} />
        <TestEntry />
      </div>
    );
  }

  const needs = problems(settings, now);
  return (
    <SettingsFrame>
      <div className="sh-header">
        <h1 className="sh-title">Settings</h1>
        <span className="sh-sub">Where Ops gets its data.{settings.checkedAt && ` Last checked ${ageOf(settings.checkedAt, now)} ago.`}</span>
        <span className="spacer" />
        <CheckEverything run={run} />
      </div>
      {error && (
        <p className="sh-error" role="alert">
          {error}
        </p>
      )}
      {needs.length > 0 && (
        <section className="sh-needs" aria-label="Things that need you">
          <div className="sh-needs-head">
            <h2>{plural(needs.length, 'thing')} {needs.length === 1 ? 'needs' : 'need'} you</h2>
            <span className="sh-sub">These are why parts of Ops are empty.</span>
          </div>
          {needs.map((problem) => (
            <ProblemNotice key={problem.kind === 'notOnPc' ? problem.repo.repo : problem.account.id} problem={problem} {...shared} />
          ))}
        </section>
      )}
      <div className="sh-columns">
        <div className="sh-column">
          <AccountsSection {...shared} />
          <OnThisPc settings={settings} now={now} />
          <TestEntry />
        </div>
        <WatchedSection settings={settings} />
      </div>
    </SettingsFrame>
  );
}

interface Shared {
  settings: Settings;
  now: Date;
  open: (dialog: DialogState) => void;
  run: (call: () => Promise<unknown>) => Promise<void>;
}

/** Button that runs a server call and says "Checking…" until it answers. */
function CallButton({ run, call, children, busyText = 'Checking…', ...rest }: { run: Shared['run']; call: () => Promise<unknown>; children: ReactNode; busyText?: string } & Omit<Parameters<typeof Button>[0], 'onClick' | 'children'>) {
  const [busy, setBusy] = useState(false);
  return (
    <Button
      {...rest}
      disabled={busy}
      onClick={async () => {
        setBusy(true);
        await run(call);
        setBusy(false);
      }}
    >
      {busy ? busyText : children}
    </Button>
  );
}

function CheckEverything({ run, size }: { run: Shared['run']; size?: 'normal' | 'large' }) {
  return (
    <CallButton run={run} call={settingsApi.checkEverything} icon={<RefreshIcon size={16} />} size={size}>
      Check everything
    </CallButton>
  );
}

// ---------- What needs you ----------

function ProblemNotice({ problem, settings, now, open, run }: { problem: Problem } & Shared) {
  if (problem.kind === 'notOnPc') {
    return (
      <Notice
        tone="neutral"
        title={`${problem.repo.repo} isn’t on this PC`}
        actions={
          <CallButton run={run} call={settingsApi.lookAgain} icon={<RefreshIcon size={16} />} busyText="Looking…">
            Look again
          </CallButton>
        }
      >
        Ops shows its GitHub work and pipeline, but no Claude sessions.
      </Notice>
    );
  }

  const { account } = problem;
  if (problem.kind === 'expiring') {
    const ends = account.health.state === 'expiringSoon' ? account.health.expiresAt : account.provider === 'github' ? account.expiresAt! : '';
    return (
      <Notice
        tone="waiting"
        title={`${account.name} expires in ${untilOf(ends, now)}`}
        actions={
          <Button kind="amber" icon={<KeyIcon size={16} />} onClick={() => open({ replace: account })}>
            Replace the token
          </Button>
        }
      >
        {account.provider === 'github' ? `Replace it before ${formatDay(ends, now)} so Ops keeps reading its repos.` : `Its sign-in ends ${formatDay(ends, now)}.`}
      </Notice>
    );
  }

  const since = brokenSince(account)!;
  if (account.provider === 'github') {
    const count = watchedOn(account, settings).length;
    const word = account.health.state === 'expired' ? 'expired' : brokenWord(account);
    const unreachable = account.health.state === 'failing' && account.health.reason === 'unreachable';
    return (
      <Notice
        tone="failed"
        title={`${account.name} ${word} ${ageOf(since, now)} ago`}
        actions={
          unreachable ? (
            <CallButton run={run} call={() => settingsApi.checkAccount(account.id)} icon={<RefreshIcon size={16} />}>
              Check
            </CallButton>
          ) : (
            <Button kind="primary" icon={<KeyIcon size={16} />} onClick={() => open({ replace: account })}>
              Replace the token
            </Button>
          )
        }
      >
        {count === 0
          ? 'Ops can’t read anything with it.'
          : `${plural(count, 'watched repo')} can’t be read: no CI runs, issues or branches for ${count === 1 ? 'it' : 'them'} in Ops since ${formatDayTime(since, now)}.`}
      </Notice>
    );
  }

  const withPipelines = watchedOn(account, settings).filter((repo) => pipelineCount(repo) > 0);
  const signedOut = account.health.state === 'expired' || (account.health.state === 'failing' && account.health.reason === 'signedOut');
  const unread = withPipelines.length > 0 ? `${possessives(withPipelines.map((repo) => repo.repo))} pipelines can’t be read.` : 'Ops can’t read its pipelines.';
  return (
    <Notice
      tone="failed"
      title={signedOut ? `${account.name}: sign-in ended ${ageOf(since, now)} ago` : `${account.name} ${brokenWord(account)} ${ageOf(since, now)} ago`}
      actions={
        <>
          {signedOut && <Command>{signInCommand(account.profile)}</Command>}
          {!signedOut && (
            <Button icon={<KeyIcon size={16} />} onClick={() => open({ replace: account })}>
              Change the profile
            </Button>
          )}
          <CallButton run={run} call={() => settingsApi.checkAccount(account.id)} icon={<RefreshIcon size={16} />}>
            Check
          </CallButton>
        </>
      }
    >
      {signedOut ? `${unread} Run this, then press Check:` : unread}
    </Notice>
  );
}

// ---------- Accounts ----------

function AccountsSection({ settings, now, open }: Shared) {
  return (
    <section id="accounts" className="sh-section" aria-label="Accounts">
      <SectionTitle
        title="Accounts"
        count={settings.accounts.length}
        action={
          <Button size="small" icon={<PlusIcon size={16} />} onClick={() => open({})}>
            Add an account
          </Button>
        }
      />
      <Panel className="sh-list">
        {settings.accounts.map((account) => (
          <AccountRow key={account.id} account={account} settings={settings} now={now} />
        ))}
      </Panel>
    </section>
  );
}

function AccountRow({ account, settings, now }: { account: Account; settings: Settings; now: Date }) {
  const view = accountView(account, settings, now);
  return (
    <a href={accountHref(account.id)} className="sh-account">
      <ProviderTile provider={account.provider} />
      <span className="sh-account-name">
        <span className="sh-account-title">{account.name}</span>
        <span className="sh-faint">{accountSubtitle(account)}</span>
      </span>
      <span className="sh-account-status">
        {view.pill ? <StatusPill tone={view.tone === 'ok' ? 'neutral' : view.tone}>{view.pill}</StatusPill> : <OkStatus />}
        <span className="sh-faint">{view.line}</span>
      </span>
      <RowChevron />
    </a>
  );
}

// ---------- On this PC ----------

function OnThisPc({ settings, now }: { settings: Settings; now: Date }) {
  const { hookInstalledAt } = settings.onThisPc.sessions;
  const found = settings.watched.filter((repo) => repo.folder !== null).length;
  const roots = settings.onThisPc.roots;
  return (
    <section className="sh-section" aria-label="On this PC">
      <SectionTitle title="On this PC" />
      <Panel className="sh-pc">
        <div className="sh-pc-line">
          <Dot tone={hookInstalledAt ? 'ok' : 'neutral'} />
          <strong>{hookInstalledAt ? 'Claude sessions · live' : 'Claude sessions · waiting for the hook'}</strong>
          <span className="sh-faint">{hookInstalledAt ? `hook installed ${formatDay(hookInstalledAt, now)}` : 'sessions show once the hook is installed'}</span>
        </div>
        <div className="sh-pc-line">
          <Dot tone={roots.length > 0 ? 'ok' : 'neutral'} />
          <strong>
            Local git · {found} of {settings.watched.length} repos found
          </strong>
          <span className="spacer" />
          {/* Not in this round: the folders Wren looks in can't be changed yet. */}
          <Button kind="ghost" size="small" disabled title="Not built yet">
            Change folders
          </Button>
        </div>
        <span className="sh-faint">{roots.length > 0 ? `Wren looks in ${joinAnd(roots)}` : 'Wren looks for the folders of the repos you pick.'}</span>
      </Panel>
    </section>
  );
}

// ---------- Test ----------

/** The way to the Test page: Ops on simulated data. Listed here so Ops itself stays clean. */
function TestEntry() {
  return (
    <section className="sh-section" aria-label="Test">
      <SectionTitle title="Test" />
      <Panel className="st-entry">
        <span className="st-entry-text">
          <strong>Test mode</strong>
          <span className="sh-faint">See Ops working on simulated data: sessions, runs and deploys you fire yourself.</span>
        </span>
        <LinkButton href={TEST_HREF} size="small">
          Open Test
        </LinkButton>
      </Panel>
    </section>
  );
}

// ---------- Watched repos ----------

function WatchedSection({ settings }: { settings: Settings }) {
  return (
    <section id="watched-repos" className="sh-section" aria-label="Watched repos">
      <SectionTitle
        title="Watched repos"
        count={`${settings.watched.length} of ${settings.candidateCount}`}
        action={<LinkButton href={pickHref()} kind="secondary" size="small">Pick repos</LinkButton>}
      />
      <Panel className="set-repo-list">
        {settings.watched.length === 0 && <p className="sh-empty">No repos are watched yet. Pick repos to see their CI and pipelines in Ops.</p>}
        {settings.watched.map((repo) => (
          <WatchedRepoRow key={repo.repo} repo={repo} settings={settings} />
        ))}
      </Panel>
    </section>
  );
}

// ---------- Day one ----------

/** The three steps. Claude sessions come first, done when the hook is sending; then Connect GitHub, Connect AWS, Pick repos. */
function DayOne({ settings, large = false, open }: { settings: Settings; large?: boolean; open: (dialog: DialogState) => void }) {
  const live = settings.onThisPc.sessions.hookInstalledAt !== null;
  const size = large ? 'large' : 'normal';
  const roots = settings.onThisPc.roots;
  return (
    <>
      <div className="sh-step" data-done="true" data-large={large || undefined}>
        <span className="sh-step-mark" data-done={live || undefined}>
          {live ? '✓' : '–'}
        </span>
        <div className="sh-step-text">
          <span className="sh-step-title">Claude sessions</span>
          <span className="sh-sub">
            {live ? 'Live. The hook on this PC is sending sessions, so Ops already shows them.' : 'Sessions show in Ops once the hook is installed on this PC.'}
          </span>
        </div>
      </div>
      <div className="sh-step" data-current="true" data-large={large || undefined}>
        <span className="sh-step-mark">1</span>
        <div className="sh-step-text">
          <span className="sh-step-title">Connect GitHub</span>
          <span className="sh-sub">A read-only token for each account, work and personal. Ops then shows CI runs, branches and issues.</span>
        </div>
        <Button kind="primary" size={size} icon={<BranchIcon size={16} />} onClick={() => open({ provider: 'github' })}>
          Connect GitHub
        </Button>
      </div>
      <div className="sh-step" data-large={large || undefined}>
        <span className="sh-step-mark">2</span>
        <div className="sh-step-text">
          <span className="sh-step-title">Connect AWS</span>
          <span className="sh-sub">Pick a profile that’s already on this PC. Ops then shows pipelines and their stages.</span>
        </div>
        <Button size={size} icon={<ProviderIcon provider="aws" size={16} />} onClick={() => open({ provider: 'aws' })}>
          Connect AWS
        </Button>
      </div>
      <div className="sh-step" data-large={large || undefined}>
        <span className="sh-step-mark">3</span>
        <div className="sh-step-text">
          <span className="sh-step-title">Pick repos to watch</span>
          <span className="sh-sub">From the repos your accounts can see. Wren finds their folders on this PC and their pipelines.</span>
        </div>
        <LinkButton href={pickHref()} kind="ghost" size={size}>
          Pick repos
        </LinkButton>
      </div>
      {!large && (
        <div className="sh-note">
          <InfoIcon size={16} />
          <span className="sh-sub">
            {roots.length > 0 ? `Local git starts on its own: Wren looks in ${joinAnd(roots)} for the repos you pick.` : 'Local git starts on its own: Wren finds the folders of the repos you pick.'}
          </span>
        </div>
      )}
    </>
  );
}

// ---------- The strip ----------

/** The strip's left panel: its own header, the count, and the hint to use a window for the long jobs. */
function StripSummary({ settings, now, run, dayOne }: Shared & { dayOne: boolean }) {
  const needs = problems(settings, now);
  return (
    <aside className="sh-strip-summary" aria-label="Settings summary">
      <h1 className="sh-strip-heading">
        <AreaIcon area="settings" size={28} />
        Settings
      </h1>
      {dayOne ? (
        <p className="sh-strip-lead">Ops is empty because nothing is connected yet. Three steps, about five minutes.</p>
      ) : needs.length > 0 ? (
        <>
          <div className="sh-strip-count">
            <span className="sh-strip-number">{needs.length}</span>
            <span className="sh-strip-label">{needs.length === 1 ? 'thing needs you' : 'things need you'}</span>
          </div>
          <p className="sh-strip-lead">They’re why parts of Ops are empty.</p>
        </>
      ) : (
        <p className="sh-strip-lead">Nothing needs you. {settings.checkedAt && `Last checked ${ageOf(settings.checkedAt, now)} ago.`}</p>
      )}
      <span className="spacer" />
      {!dayOne && <CheckEverything run={run} size="large" />}
      <LinkButton href={TEST_HREF} kind="ghost" size="large">
        Test mode
      </LinkButton>
      <p className="sh-strip-hint">Picking repos and branches is easier at the desk: open Settings in a window.</p>
    </aside>
  );
}

function StripTiles({ settings, now, open, run }: Shared) {
  const found = settings.watched.filter((repo) => repo.folder !== null);
  const missing = settings.watched.filter((repo) => repo.folder === null);
  const brokenGitHub = settings.accounts.filter((account) => account.provider === 'github' && isBroken(account));
  return (
    <div className="sh-tiles">
      {settings.accounts.map((account) => (
        <AccountTile key={account.id} account={account} {...{ settings, now, open, run }} />
      ))}
      <section className="sh-tile sh-tile-wide" aria-label="Watched repos">
        <div className="sh-tile-head">
          <BranchIcon size={28} />
          <span className="sh-tile-title">Watched repos</span>
        </div>
        <span className="sh-tile-big">
          {settings.watched.length} watched · {found.length} on this PC
        </span>
        {brokenGitHub.map((account) => {
          const count = watchedOn(account, settings).length;
          return (
            count > 0 && (
              <span key={account.id} className="sh-tile-line">
                {count} can’t be read while {account.name} is {brokenWord(account)}
              </span>
            )
          );
        })}
        {missing.length > 0 && (
          <span className="sh-tile-line">
            {joinAnd(missing.map((repo) => shortRepo(repo.repo)))} {missing.length === 1 ? 'isn’t' : 'aren’t'} on this PC
          </span>
        )}
        <span className="spacer" />
        <CallButton run={run} call={settingsApi.lookAgain} icon={<RefreshIcon size={20} />} size="large" busyText="Looking…">
          Look again
        </CallButton>
      </section>
    </div>
  );
}

function AccountTile({ account, settings, now, open, run }: { account: Account } & Shared) {
  const [showCommand, setShowCommand] = useState(false);
  const view = accountView(account, settings, now);
  const signedOut = account.provider === 'aws' && (account.health.state === 'expired' || (account.health.state === 'failing' && account.health.reason === 'signedOut'));
  const bottom =
    account.provider === 'github'
      ? `${plural(account.repoCount, 'repo')} visible · ${watchedOn(account, settings).length} watched`
      : `${plural(account.pipelineCount, 'pipeline')} · ${account.pipelinesOnWatched} on watched repos`;

  return (
    <section className="sh-tile" data-tone={view.tone} aria-label={account.name}>
      <a href={accountHref(account.id)} className="sh-tile-head">
        <span className="sh-tile-icon">
          <ProviderIcon provider={account.provider} size={22} />
        </span>
        <span className="sh-tile-title">{account.name}</span>
      </a>
      {view.pill ? (
        <StatusPill tone={view.tone === 'ok' ? 'neutral' : view.tone}>{view.pill}</StatusPill>
      ) : (
        <span className="sh-tile-ok">
          <Dot tone="ok" />
          OK
        </span>
      )}
      <span className="sh-tile-line">{view.line}</span>
      <span className="spacer" />
      {view.tone === 'ok' && <span className="sh-tile-line">{bottom}</span>}
      {view.tone !== 'ok' && account.provider === 'github' && (
        <Button kind={view.tone === 'waiting' ? 'amber' : 'primary'} size="large" icon={<KeyIcon size={20} />} onClick={() => open({ replace: account })}>
          Replace the token
        </Button>
      )}
      {view.tone !== 'ok' && account.provider === 'aws' && (
        <>
          {signedOut && showCommand && <Command>{signInCommand(account.profile)}</Command>}
          {signedOut && !showCommand && (
            <Button size="large" icon={<KeyIcon size={20} />} onClick={() => setShowCommand(true)}>
              Show the sign-in command
            </Button>
          )}
          <CallButton run={run} call={() => settingsApi.checkAccount(account.id)} icon={<RefreshIcon size={20} />} size="large">
            Check
          </CallButton>
        </>
      )}
    </section>
  );
}
