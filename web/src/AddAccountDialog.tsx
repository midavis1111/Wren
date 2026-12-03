import { useEffect, useRef, useState, type ClipboardEvent, type KeyboardEvent, type ReactNode } from 'react';
import { CheckIcon, CrossIcon, ExternalIcon, InfoIcon, KeyIcon, RefreshIcon, ArrowRightIcon } from './icons';
import { Button, CheckStepRow, Command, LinkButton, ProviderTile, SettingsDialog, Facts } from './SettingsParts';
import { settingsApi, followCheck } from './settingsApi';
import { formatClock } from './time';
import {
  EXPIRING_DAYS,
  PROVIDER_NAMES,
  ageOf,
  accountNamePlaceholder,
  formatAccountNumber,
  formatDay,
  formatDayTime,
  joinAnd,
  maskToken,
  pickHref,
  plural,
  signInCommand,
  untilOf,
  type Account,
  type AwsAccount,
  type AwsFailure,
  type AwsProfile,
  type CheckFailure,
  type CheckStep,
  type GitHubAccount,
  type GitHubFailure,
  type Provider,
  type Settings,
} from './settingsModel';
import './settings-accounts.css';

export interface AddAccountDialogProps {
  settings: Settings;
  now: Date;
  /** Which tab opens first; GitHub when not given. Ignored when replacing. */
  provider?: Provider;
  /** Replace this account's token (GitHub) or change its profile (AWS), in place of adding one. */
  replace?: Account;
  onClose: () => void;
}

/**
 * Add an account (or replace a token, or change a profile), from Design's boards set-add-A-*. The check runs on
 * the server and is polled, so closing the dialog doesn't stop it. The pasted token lives only in this component's
 * state: the field shows its first and last characters, never the whole, and no answer or address carries it.
 */

export const TOKEN_PAGE = 'https://github.com/settings/personal-access-tokens/new';

const REGION_NAMES: Record<string, string> = {
  'us-east-1': 'N. Virginia',
  'us-east-2': 'Ohio',
  'us-west-1': 'N. California',
  'us-west-2': 'Oregon',
  'ca-central-1': 'Canada',
  'eu-west-1': 'Ireland',
  'eu-west-2': 'London',
  'eu-central-1': 'Frankfurt',
  'ap-southeast-1': 'Singapore',
  'ap-southeast-2': 'Sydney',
  'ap-northeast-1': 'Tokyo',
};

/** "us-east-2 · Ohio"; a region this list doesn't know is shown as its code. */
export function regionLabel(code: string): string {
  const name = REGION_NAMES[code];
  return name ? `${code} · ${name}` : code;
}

/** "10:45 PM CT" when it's today, else with the day: "Dec 3, 6:00 AM CT". */
export function clockOrDay(iso: string, now: Date): string {
  const date = new Date(iso);
  return formatDay(iso, now) === formatDay(now.toISOString(), now) ? formatClock(date) : formatDayTime(iso, now);
}

/** How long until a token ends, in days while it is a day or more away ("88 days", as the boards say), else as untilOf. */
export function daysUntil(iso: string, now: Date): string {
  const days = Math.floor((new Date(iso).getTime() - now.getTime()) / 86_400_000);
  return days >= 1 ? plural(days, 'day') : untilOf(iso, now);
}

const joinOr = (items: string[]) => (items.length <= 1 ? items.join('') : `${items.slice(0, -1).join(', ')} or ${items[items.length - 1]}`);

/** What Ops would lose, by the permission it can't read. */
const LOSSES: Record<string, string> = { contents: 'branches', actions: 'CI runs', issues: 'tickets', deployments: 'deploys' };

const kindWords = (kind: AwsProfile['kind']) => (kind === 'sso' ? 'SSO' : 'Access keys');

type Phase =
  | { name: 'form' }
  | { name: 'checking'; steps: CheckStep[] }
  | { name: 'ok'; account: Account }
  | { name: 'failed'; failure: CheckFailure | 'server' };

export function AddAccountDialog({ settings, now, provider: first = 'github', replace, onClose }: AddAccountDialogProps) {
  const replacing = replace !== undefined;
  const [provider, setProvider] = useState<Provider>(replace?.provider ?? first);
  // Empty until Mike types one; the server names an unnamed account from what its check finds.
  const [name, setName] = useState('');
  const [token, setToken] = useState('');
  const [profiles, setProfiles] = useState<AwsProfile[] | null>(null);
  const [profile, setProfile] = useState(replace?.provider === 'aws' ? replace.profile : '');
  const [region, setRegion] = useState(replace?.provider === 'aws' ? replace.region : '');
  const [phase, setPhase] = useState<Phase>({ name: 'form' });
  const [showMissing, setShowMissing] = useState(false);
  const mounted = useRef(true);
  const tokenField = useRef<HTMLInputElement>(null);
  // Stops following the check on screen (the check goes on, on the server), so a stale answer can't land.
  const stopFollowing = useRef<() => void>(() => {});

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      stopFollowing.current();
    };
  }, []);

  // The profiles on this PC, read the first time AWS is shown.
  useEffect(() => {
    if (provider !== 'aws' || profiles !== null) return;
    let current = true;
    settingsApi.awsProfiles().then(
      (list) => {
        if (!current) return;
        setProfiles(list);
        const chosen = list.find((candidate) => candidate.name === profile) ?? list[0];
        if (chosen && !profile) {
          setProfile(chosen.name);
          setRegion(chosen.region);
        }
      },
      () => current && setProfiles([]),
    );
    return () => {
      current = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [provider, profiles]);

  function chooseProvider(next: Provider) {
    if (next === provider) return;
    stopFollowing.current();
    setProvider(next);
    setPhase({ name: 'form' });
  }

  function chooseProfile(value: string) {
    setProfile(value);
    const found = profiles?.find((candidate) => candidate.name === value);
    if (found) setRegion(found.region);
  }

  async function submit(regionOverride?: string) {
    const useRegion = regionOverride ?? region;
    if (regionOverride) setRegion(regionOverride);
    stopFollowing.current();
    // This submit's own stop: a submit made after it, or a switch or paste, makes its answers stale.
    let stale = false;
    stopFollowing.current = () => {
      stale = true;
    };
    setPhase({ name: 'checking', steps: [] });
    setShowMissing(false);
    try {
      const started =
        provider === 'github'
          ? replace
            ? await settingsApi.replaceToken(replace.id, token)
            : await settingsApi.addGitHub(name.trim(), token)
          : replace
            ? await settingsApi.changeAws(replace.id, profile, useRegion)
            : await settingsApi.addAws(name.trim(), profile, useRegion);
      if (stale || !mounted.current) return;
      stopFollowing.current = followCheck(
        started.checkId,
        (result) => {
          if (!mounted.current) return;
          if (result.state === 'running') setPhase({ name: 'checking', steps: result.steps });
          else if (result.state === 'ok') setPhase({ name: 'ok', account: result.account });
          else setPhase({ name: 'failed', failure: result.failure });
        },
        () => mounted.current && setPhase({ name: 'failed', failure: 'server' }),
      );
    } catch {
      if (!stale && mounted.current) setPhase({ name: 'failed', failure: 'server' });
    }
  }

  function pasteAgain() {
    stopFollowing.current();
    setToken('');
    setPhase({ name: 'form' });
    tokenField.current?.focus();
  }

  function onPaste(event: ClipboardEvent<HTMLInputElement>) {
    event.preventDefault();
    const text = event.clipboardData.getData('text').trim();
    if (text) setToken(text);
  }

  function onTokenKey(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'Backspace' || event.key === 'Delete') {
      event.preventDefault();
      setToken('');
    }
  }

  const title = replacing ? (provider === 'github' ? 'Replace the token' : 'Change the profile') : 'Add an account';
  const locked = phase.name === 'checking' || phase.name === 'ok';
  const noProfiles = provider === 'aws' && profiles !== null && profiles.length === 0;
  const canSubmit = provider === 'github' ? token !== '' : profile !== '' && region !== '';
  // Once connected, a name left empty shows the one the check gave it.
  const shownName = phase.name === 'ok' && name.trim() === '' ? phase.account.name : name;

  const tokenValue = phase.name === 'ok' && phase.account.provider === 'github' ? `Token ending …${phase.account.tokenLast4} · saved` : token ? maskToken(token) : '';

  const profileOptions = [...(profiles ?? [])];
  if (profile && !profileOptions.some((candidate) => candidate.name === profile)) profileOptions.push({ name: profile, kind: 'sso', account: '', region });
  const regionCodes = Object.keys(REGION_NAMES);
  if (region && !regionCodes.includes(region)) regionCodes.push(region);

  const footer =
    phase.name === 'ok' ? (
      <>
        <Button onClick={onClose}>Done</Button>
        {!replacing && (
          <LinkButton kind="primary" href={provider === 'github' ? pickHref() : '/settings/watched-repos'} icon={<ArrowRightIcon size={15} />}>
            {provider === 'github' ? 'Pick repos to watch' : 'Match pipelines to repos'}
          </LinkButton>
        )}
      </>
    ) : (
      <>
        <Button kind="ghost" onClick={onClose}>
          Cancel
        </Button>
        {phase.name === 'checking' ? (
          <Button disabled icon={<RefreshIcon size={15} />}>
            Checking…
          </Button>
        ) : phase.name === 'failed' ? (
          <Button kind="primary" icon={<RefreshIcon size={15} />} onClick={() => void submit()}>
            Check again
          </Button>
        ) : (
          <Button kind="primary" disabled={!canSubmit || noProfiles} onClick={() => void submit()}>
            Check and save
          </Button>
        )}
      </>
    );

  return (
    <SettingsDialog label={title} onClose={onClose} width={640} footer={footer}>
      <h2 className="sa-title">{title}</h2>

      {!replacing && (
        <div className="sa-choices" role="group" aria-label="What to connect">
          {(['github', 'aws'] as const).map((choice) => (
            <button key={choice} type="button" className="sa-choice" aria-pressed={provider === choice} disabled={locked} onClick={() => chooseProvider(choice)}>
              <ProviderTile provider={choice} />
              <span className="sa-choice-text">
                <span className="sa-choice-name">{PROVIDER_NAMES[choice]}</span>
                <span className="sa-choice-sub">{choice === 'github' ? 'A read-only token' : 'A profile already on this PC'}</span>
              </span>
            </button>
          ))}
        </div>
      )}

      {!replacing && (
        <div className="sa-field">
          <label className="sa-label" htmlFor="sa-name">
            Name
          </label>
          <input
            id="sa-name"
            className="sa-input"
            value={shownName}
            placeholder={accountNamePlaceholder(provider, settings.accounts)}
            disabled={locked}
            onChange={(event) => setName(event.target.value)}
          />
          <span className="sa-hint">Shown in Ops and here. Use “work” and “personal” if you have two.</span>
        </div>
      )}

      {provider === 'github' ? (
        <>
          <div className="sa-field">
            <label className="sa-label" htmlFor="sa-token">
              {replacing ? 'New read-only token' : 'Read-only token'}
            </label>
            <input
              id="sa-token"
              ref={tokenField}
              className="sa-input sa-mono"
              readOnly
              disabled={locked}
              autoComplete="off"
              spellCheck={false}
              placeholder="Paste the token here"
              value={tokenValue}
              onPaste={onPaste}
              onKeyDown={onTokenKey}
            />
          </div>
          {phase.name === 'form' && <PermissionsBox />}
        </>
      ) : (
        <>
          <div className="sa-field">
            <label className="sa-label" htmlFor="sa-profile">
              Profile
            </label>
            <select id="sa-profile" className="sa-input" disabled={locked || profiles === null} value={profile} onChange={(event) => chooseProfile(event.target.value)}>
              {profiles === null && <option value="">Reading profiles…</option>}
              {profiles !== null && profileOptions.length === 0 && <option value="">No profiles found</option>}
              {profileOptions.map((candidate) => (
                <option key={candidate.name} value={candidate.name}>
                  {candidate.account ? `${candidate.name} · ${candidate.kind === 'sso' ? 'SSO' : 'access keys'}, account ${candidate.account.slice(0, 4)}…` : candidate.name}
                </option>
              ))}
            </select>
            <span className="sa-hint">From ~/.aws/config on this PC. Wren uses the AWS CLI’s sign-in and keeps no keys.</span>
          </div>
          <div className="sa-field">
            <label className="sa-label" htmlFor="sa-region">
              Region
            </label>
            <select id="sa-region" className="sa-input" disabled={locked} value={region} onChange={(event) => setRegion(event.target.value)}>
              {region === '' && <option value="">Choose a region</option>}
              {regionCodes.map((code) => (
                <option key={code} value={code}>
                  {regionLabel(code)}
                </option>
              ))}
            </select>
          </div>
          {phase.name === 'form' && !noProfiles && profiles !== null && (
            <div className="sa-field">
              <span className="sa-label">Profiles found on this PC</span>
              <ul className="sa-profiles">
                {profiles.map((candidate) => (
                  <li key={candidate.name}>
                    <span className="sa-mono">{candidate.name}</span>
                    <span className="sa-hint">
                      {kindWords(candidate.kind)} · account {formatAccountNumber(candidate.account)}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </>
      )}

      {phase.name === 'checking' && (
        <div className="sa-steps">
          <ul>
            {phase.steps.length === 0 && <CheckStepRow state="running">Starting the check…</CheckStepRow>}
            {phase.steps.map((step) => (
              <CheckStepRow key={step.text} state={step.state}>
                {step.text}
              </CheckStepRow>
            ))}
          </ul>
          <span className="sa-hint">
            {provider === 'github' ? 'Usually a few seconds. You can close this; Wren finishes the check and shows the result in Settings.' : 'Usually a few seconds.'}
          </span>
        </div>
      )}

      {phase.name === 'ok' &&
        (phase.account.provider === 'github' ? <GitHubOk account={phase.account} now={now} /> : <AwsOk account={phase.account} now={now} />)}

      {phase.name === 'failed' && (
        <Failure
          provider={provider}
          failure={phase.failure}
          now={now}
          showMissing={showMissing}
          onToggleMissing={() => setShowMissing((value) => !value)}
          onPasteAgain={pasteAgain}
          onUseRegion={(code) => void submit(code)}
        />
      )}
      {phase.name === 'form' && noProfiles && <Failure provider="aws" failure={{ kind: 'noProfiles' }} now={now} />}

      {/* Once connected, the Token row says it. */}
      {provider === 'github' && phase.name !== 'checking' && phase.name !== 'ok' && (
        <div className="sa-note">
          <InfoIcon size={16} />
          <span>
            Wren keeps the token on this PC and won’t show it again, not even to you. To change it later, paste a new one. Nothing leaves this PC except calls to GitHub.
          </span>
        </div>
      )}
    </SettingsDialog>
  );
}

function TokenPageLink() {
  return (
    <a className="sa-link" href={TOKEN_PAGE} target="_blank" rel="noreferrer noopener">
      Open GitHub’s token page
      <ExternalIcon size={13} />
    </a>
  );
}

function PermissionsBox() {
  return (
    <div className="sa-box">
      <div className="sa-box-title">
        <KeyIcon size={16} />
        Make a fine-grained token on GitHub with only these, all read:
      </div>
      <div className="sa-chips">
        {['Contents: read', 'Metadata: read', 'Actions: read', 'Issues: read', 'Deployments: read'].map((permission) => (
          <span key={permission} className="sa-chip">
            {permission}
          </span>
        ))}
      </div>
      <TokenPageLink />
    </div>
  );
}

function OkBox({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="sa-ok-box" role="status">
      <div className="sa-ok-title">
        <CheckIcon size={16} />
        {title}
      </div>
      {children}
    </div>
  );
}

function GitHubOk({ account, now }: { account: GitHubAccount; now: Date }) {
  const expires = account.expiresAt
    ? `${formatDay(account.expiresAt, now)} · in ${daysUntil(account.expiresAt, now)}. Wren reminds you ${EXPIRING_DAYS} days before.`
    : 'It doesn’t expire.';
  return (
    <OkBox title={`Connected as ${account.login}`}>
      <Facts
        rows={[
          ['Can see', `${plural(account.repoCount, 'repo')} in ${account.owner}`],
          ['Read-only', `Yes: ${account.permissions.join(', ')}`],
          ['Expires', expires],
          ['Token', `Saved on this PC, ending …${account.tokenLast4}. Wren won’t show it again.`],
        ]}
      />
    </OkBox>
  );
}

function AwsOk({ account, now }: { account: AwsAccount; now: Date }) {
  const rows: [string, ReactNode][] = [
    ['Pipelines', `${account.pipelineCount} in ${account.region} · ${plural(account.pipelinesOnWatched, 'build repo')} you watch`],
    ['Signed in as', `${account.signedInAs} (read-only role)`],
  ];
  if (account.signInEndsAt) rows.push(['Sign-in lasts', `Until ${clockOrDay(account.signInEndsAt, now)}. When it ends, Settings shows the command to sign in again.`]);
  return (
    <OkBox title={`Connected to account ${formatAccountNumber(account.accountNumber)}`}>
      <Facts rows={rows} />
    </OkBox>
  );
}

interface FailureProps {
  provider: Provider;
  failure: CheckFailure | 'server';
  now: Date;
  showMissing?: boolean;
  onToggleMissing?: () => void;
  onPasteAgain?: () => void;
  onUseRegion?: (region: string) => void;
}

/**
 * The one reason a check failed, in Design's words for it, with its own action. A retry is the footer's
 * Check again button alone, never a link beside it.
 */
function Failure({ provider, failure, now, showMissing = false, onToggleMissing, onPasteAgain, onUseRegion }: FailureProps) {
  const box = (title: string, children: ReactNode) => (
    <div className="sa-fail" role="alert">
      <div className="sa-fail-title">
        <CrossIcon size={14} />
        {title}
      </div>
      {children}
    </div>
  );
  const text = (words: ReactNode) => <span className="sa-hint">{words}</span>;
  const action = (label: string, onClick?: () => void) => (
    <button type="button" className="sa-link" onClick={onClick}>
      {label}
    </button>
  );

  if (failure === 'server') {
    return box('Wren couldn’t run the check', text('Wren’s own server didn’t answer. Nothing was changed.'));
  }

  if (provider === 'github') {
    const github = failure as GitHubFailure;
    switch (github.kind) {
      case 'badToken':
        return box('Not a token GitHub knows', <>{text('GitHub said 401. It may be mistyped, or it was deleted on GitHub.')}{action('Paste it again', onPasteAgain)}</>);
      case 'expired':
        return box('This token has expired', <>{text(`It ended ${formatDay(github.endedAt, now)}. Make a new one with the same permissions.`)}<TokenPageLink /></>);
      case 'missingPermissions': {
        const names = github.missing.map((item) => item.split(':')[0].trim());
        const losses = names.map((item) => LOSSES[item.toLowerCase()]).filter((item): item is string => Boolean(item));
        const loss = losses.length > 0 ? `Ops would show ${joinAnd(losses.map((item) => `no ${item}`))}.` : 'parts of Ops would be empty.';
        return box(
          'Missing read permissions',
          <>
            {text(`It can’t read ${joinOr(names)}, so ${loss}`)}
            {action(showMissing ? 'Hide the list' : 'See the list', onToggleMissing)}
            {showMissing && (
              <div className="sa-chips">
                {github.missing.map((item) => (
                  <span key={item} className="sa-chip">
                    {item}
                  </span>
                ))}
              </div>
            )}
            <TokenPageLink />
          </>,
        );
      }
      case 'canWrite':
        return box('This token can write', <>{text(`It has ${joinAnd(github.write)}. Wren only takes read-only tokens, so nothing here can change a repo.`)}<TokenPageLink /></>);
      case 'unreachable':
        return box('Can’t reach GitHub', text('No answer from api.github.com in 10 sec. The token is kept; Wren will try again.'));
    }
  }

  const aws = failure as AwsFailure;
  switch (aws.kind) {
    case 'noProfiles':
      return box('No AWS profiles on this PC', <>{text('Wren reads ~/.aws/config and found none. Set one up with the AWS CLI first.')}<Command>aws configure sso</Command></>);
    case 'profileNotFound':
      return box(`No profile ${aws.profile} on this PC`, <>{text('It isn’t in ~/.aws/config. Add it with the AWS CLI, then check again.')}<Command>{`aws configure --profile ${aws.profile}`}</Command></>);
    case 'signedOut':
      return box(`Sign-in ended for ${aws.profile}`, <>{text(`The SSO session ended ${ageOf(aws.since, now)} ago. Sign in, then check again.`)}<Command>{signInCommand(aws.profile)}</Command></>);
    case 'accessDenied':
      return box('Not allowed to read pipelines', text(`AccessDenied on ${aws.action}. The role needs read access to CodePipeline.`));
    case 'noPipelines':
      return box(
        `No pipelines in ${aws.region}`,
        <>
          {text(`The profile works, but this region has none.${aws.other ? ` ${aws.other.region} has ${aws.other.count}.` : ''}`)}
          {aws.other && action(`Use ${aws.other.region}`, () => onUseRegion?.(aws.other!.region))}
        </>,
      );
    case 'unreachable':
      return box('Can’t reach AWS', text('No answer from AWS in 10 sec. Wren will try again.'));
  }
}
