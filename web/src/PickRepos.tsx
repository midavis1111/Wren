import { useEffect, useMemo, useState } from 'react';
import type { SettingsPageProps } from './Settings';
import { CheckIcon } from './icons';
import { settingsApi } from './settingsApi';
import {
  SETTINGS_HREF,
  ageOf,
  findAccount,
  formatDay,
  isBroken,
  plural,
  repoSettingsHref,
  splitByAge,
  type Candidate,
  type CandidateGroup,
  type Settings,
} from './settingsModel';
import { BackLink, Button, ProviderIcon, SettingsFrame } from './SettingsParts';
import './settings-repos.css';

/** Where Save goes. An object so a test can watch it: jsdom can't navigate. */
export const pageNav = { go: (href: string) => window.location.assign(href) };

/** "pushed 2 h ago". */
const pushedAgo = (iso: string, now: Date) => `pushed ${ageOf(iso, now)} ago`;

/** What an account's group header says it last read: only said when the account is broken, as on the board. */
function readNote(group: CandidateGroup, settings: Settings, now: Date): string | null {
  const account = findAccount(settings, group.accountId);
  if (!account || !isBroken(account) || !group.readAt) return null;
  const why = account.health.state === 'expired' ? 'before the token expired' : 'before it stopped working';
  return `read ${formatDay(group.readAt, now)}, ${why}`;
}

function CandidateRow({ repo, ticked, now, onToggle }: { repo: Candidate; ticked: boolean; now: Date; onToggle: () => void }) {
  return (
    <label className="pick-row" data-ticked={ticked || undefined}>
      <input type="checkbox" className="pick-input" checked={ticked} onChange={onToggle} aria-label={repo.repo} />
      <span className="pick-box" aria-hidden="true">
        {ticked && <CheckIcon size={14} />}
      </span>
      <span className="pick-name">{repo.repo}</span>
      <span className="pick-pushed">{pushedAgo(repo.pushedAt, now)}</span>
      <span className="pick-facts">
        <span data-on-pc={repo.onThisPc || undefined}>{repo.onThisPc ? 'on this PC' : 'not on this PC'}</span>
        {repo.pipelines > 0 && <span>{plural(repo.pipelines, 'pipeline')}</span>}
      </span>
    </label>
  );
}

function Group({
  group,
  settings,
  now,
  visible,
  filtering,
  ticked,
  toggle,
  tickNone,
}: {
  group: CandidateGroup;
  settings: Settings;
  now: Date;
  /** The repos that pass the filter. */
  visible: Candidate[];
  filtering: boolean;
  ticked: Set<string>;
  toggle: (fullName: string) => void;
  tickNone: (repos: Candidate[]) => void;
}) {
  const [expanded, setExpanded] = useState(false);
  const account = findAccount(settings, group.accountId);
  const { recent, older } = splitByAge(visible, now);
  // A filter looks through everything, old repos included.
  const shown = filtering || expanded ? [...recent, ...older] : recent;
  const hidden = filtering || expanded ? 0 : older.length;
  const read = readNote(group, settings, now);
  const details = [group.owner, plural(group.repos.length, 'repo'), read].filter(Boolean).join(' · ');

  return (
    <section className="pick-group" aria-label={account?.name ?? group.owner}>
      <div className="pick-group-head">
        <ProviderIcon provider="github" size={18} />
        <span className="pick-group-name">{account?.name ?? group.owner}</span>
        <span className="pick-group-sub">{details}</span>
        <span className="spacer" />
        <button type="button" className="pick-link" onClick={() => tickNone(group.repos)}>
          Tick none
        </button>
      </div>
      {shown.map((repo) => (
        <CandidateRow key={repo.fullName} repo={repo} ticked={ticked.has(repo.fullName)} now={now} onToggle={() => toggle(repo.fullName)} />
      ))}
      {shown.length === 0 && hidden === 0 && <p className="pick-none">No repos match.</p>}
      {!filtering && older.length > 0 && (
        <button type="button" className="pick-more" aria-expanded={expanded} onClick={() => setExpanded((value) => !value)}>
          {expanded ? 'Hide older repos' : `+ ${hidden} more pushed over 6 months ago`}
        </button>
      )}
    </section>
  );
}

/**
 * Pick repos to watch (set-pick-A): every repo each GitHub account can see, newest push first, with the ones
 * already watched ticked. Save sends the whole ticked list, then opens the first newly ticked repo (or goes back
 * to Settings when nothing new was ticked).
 */
export function PickRepos({ settings, now }: SettingsPageProps) {
  const [groups, setGroups] = useState<CandidateGroup[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [ticked, setTicked] = useState(() => new Set(settings.watched.map((repo) => repo.fullName)));
  const [filter, setFilter] = useState('');
  const [onlyPc, setOnlyPc] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveFailed, setSaveFailed] = useState(false);

  useEffect(() => {
    let current = true;
    settingsApi.candidates().then(
      (answer) => current && setGroups(answer.groups),
      () => current && setFailed(true),
    );
    return () => {
      current = false;
    };
  }, []);

  const total = useMemo(() => (groups ?? []).reduce((sum, group) => sum + group.repos.length, 0), [groups]);
  const needle = filter.trim().toLowerCase();

  const toggle = (fullName: string) =>
    setTicked((current) => {
      const next = new Set(current);
      if (!next.delete(fullName)) next.add(fullName);
      return next;
    });

  const tickNone = (repos: Candidate[]) =>
    setTicked((current) => {
      const next = new Set(current);
      for (const repo of repos) next.delete(repo.fullName);
      return next;
    });

  const save = async () => {
    setSaving(true);
    setSaveFailed(false);
    try {
      await settingsApi.setWatched([...ticked]);
      // A newly ticked repo opens its page, where the path Wren found gets checked. With several, the first
      // one ticked opens (the set keeps tick order); the rest are on Settings home.
      const watched = new Set(settings.watched.map((repo) => repo.fullName));
      const added = [...ticked].find((fullName) => !watched.has(fullName));
      const candidate = added ? (groups ?? []).flatMap((group) => group.repos).find((repo) => repo.fullName === added) : undefined;
      pageNav.go(candidate ? repoSettingsHref(candidate.repo) : SETTINGS_HREF);
    } catch {
      setSaving(false);
      setSaveFailed(true);
    }
  };

  return (
    <SettingsFrame narrow>
      <BackLink href={SETTINGS_HREF}>Settings</BackLink>
      <div className="pick-title">
        <h1>Pick repos to watch</h1>
        <span>Ops shows only repos you tick. Most recently pushed first.</span>
      </div>

      <div className="pick-bar">
        <input
          type="search"
          className="pick-filter"
          placeholder={`Filter ${plural(total, 'repo')}`}
          aria-label="Filter repos"
          value={filter}
          onChange={(event) => setFilter(event.target.value)}
        />
        <button type="button" className="pick-chip" aria-pressed={onlyPc} onClick={() => setOnlyPc((value) => !value)}>
          Only on this PC
        </button>
        <span className="spacer" />
        <span className="pick-count" aria-live="polite">
          {ticked.size} ticked
        </span>
        <Button kind="primary" onClick={save} disabled={saving || groups === null}>
          Save
        </Button>
      </div>
      {saveFailed && (
        <p className="pick-error" role="alert">
          Wren couldn’t save the list. Try again.
        </p>
      )}

      {failed && (
        <p className="pick-error" role="alert">
          Wren couldn’t read the repos your accounts can see.
        </p>
      )}
      {!failed && groups === null && <p className="set-loading">Reading repos…</p>}
      {groups?.map((group) => (
        <Group
          key={group.accountId}
          group={group}
          settings={settings}
          now={now}
          visible={group.repos.filter(
            (repo) => (!onlyPc || repo.onThisPc) && (needle === '' || repo.fullName.toLowerCase().includes(needle)),
          )}
          filtering={needle !== ''}
          ticked={ticked}
          toggle={toggle}
          tickNone={tickNone}
        />
      ))}
    </SettingsFrame>
  );
}
