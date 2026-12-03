import { expect, test } from 'vitest';
import {
  EMPTY_SETTINGS,
  accountHref,
  accountState,
  accountNamePlaceholder,
  nameFromCheck,
  formatAccountNumber,
  formatDay,
  formatDayTime,
  formatLongAge,
  isBroken,
  markExpired,
  maskToken,
  moveItem,
  opsPointer,
  pickHref,
  pipelineCount,
  pipelinesCantRead,
  possessives,
  problems,
  repoSettingsHref,
  repoStatus,
  settingsView,
  shortRepo,
  splitByAge,
  watchedOn,
  type Settings,
} from './settingsModel';
import { busySettings, dayOneSettings, NOW } from './settingsFixtures';

const now = new Date(NOW);
const busy = busySettings(now);
const byName = (settings: Settings, name: string) => settings.accounts.find((account) => account.name === name)!;
const repo = (settings: Settings, name: string) => settings.watched.find((watched) => watched.repo === name)!;

test('ages read sec, min, h, then days under two weeks, weeks under nine, then months', () => {
  const minute = 60_000;
  const hour = 60 * minute;
  const day = 24 * hour;
  expect(formatLongAge(12_000)).toBe('12 sec');
  expect(formatLongAge(2 * minute)).toBe('2 min');
  expect(formatLongAge(3 * hour + 40 * minute)).toBe('3 h');
  expect(formatLongAge(day)).toBe('1 day');
  expect(formatLongAge(13 * day)).toBe('13 days');
  expect(formatLongAge(14 * day)).toBe('2 weeks');
  expect(formatLongAge(8 * 7 * day)).toBe('8 weeks');
  expect(formatLongAge(9 * 7 * day)).toBe('2 months');
  expect(formatLongAge(-5)).toBe('0 sec');
});

test('days read "Nov 30" this year and carry the year otherwise; clock times carry CT', () => {
  expect(formatDay('2026-11-30T20:10:00Z', now)).toBe('Nov 30');
  expect(formatDay('2027-02-28T18:00:00Z', now)).toBe('Feb 28, 2027');
  expect(formatDayTime('2026-11-30T20:10:00Z', now)).toBe('Nov 30, 2:10 PM CT');
});

test('an AWS account number reads in groups of four', () => {
  expect(formatAccountNumber('482109371156')).toBe('4821 0937 1156');
});

test('a pasted token shows its first 16 and last 4 characters only', () => {
  expect(maskToken('github_pat_11AXQ9z8y7x6w5v4u3t2s1a7Q2')).toBe('github_pat_11AXQ…••••••••…a7Q2');
});

test('a new account’s name hint is "work", then "personal", never a name in use and never a number', () => {
  expect(accountNamePlaceholder('github', [])).toBe('GitHub · work');
  expect(accountNamePlaceholder('aws', [byName(busy, 'AWS · work')])).toBe('AWS · personal');
  expect(accountNamePlaceholder('github', busy.accounts)).toBe('');
});

test('an account left unnamed is named from its check, with the owner or region added if that name is in use', () => {
  expect(nameFromCheck({ provider: 'github', login: 'mdavis-lh', owner: 'laurens-hope' }, busy.accounts)).toBe('GitHub · mdavis-lh');
  expect(nameFromCheck({ provider: 'aws', profile: 'lh-prod', region: 'us-east-1' }, busy.accounts)).toBe('AWS · lh-prod');
  const taken = [{ ...byName(busy, 'GitHub · work'), name: 'GitHub · mdavis-lh' }];
  expect(nameFromCheck({ provider: 'github', login: 'mdavis-lh', owner: 'laurens-hope' }, taken)).toBe('GitHub · mdavis-lh in laurens-hope');
  const awsTaken = [{ ...byName(busy, 'AWS · work'), name: 'AWS · lh-prod' }];
  expect(nameFromCheck({ provider: 'aws', profile: 'lh-prod', region: 'us-east-2' }, awsTaken)).toBe('AWS · lh-prod in us-east-2');
});

test('expired and failing accounts are broken; expiring soon is not', () => {
  expect(isBroken(byName(busy, 'GitHub · work'))).toBe(true);
  expect(isBroken(byName(busy, 'AWS · personal'))).toBe(true);
  expect(isBroken(byName(busy, 'GitHub · personal'))).toBe(false);
});

test('an OK GitHub account that expires within 7 days reads as expiring soon, and not before', () => {
  const personal = byName(busy, 'GitHub · personal');
  expect(accountState(personal, now)).toBe('ok');
  const soon = { ...personal, expiresAt: new Date(now.getTime() + 5 * 86_400_000).toISOString() };
  expect(accountState(soon, now)).toBe('expiringSoon');
  const tenDays = { ...personal, expiresAt: new Date(now.getTime() + 10 * 86_400_000).toISOString() };
  expect(accountState(tenDays, now)).toBe('ok');
});

test('an OK GitHub token whose end has passed reads expired from its end, not expiring soon', () => {
  const personal = byName(busy, 'GitHub · personal');
  const ended = { ...personal, expiresAt: new Date(now.getTime() - 86_400_000).toISOString() };
  const settings = markExpired({ ...busy, accounts: [ended] }, now);
  expect(settings.accounts[0].health).toEqual({ state: 'expired', since: ended.expiresAt });
  expect(isBroken(settings.accounts[0])).toBe(true);
  expect(markExpired(busy, now)).toBe(busy);
});

test('an account feeds the watched repos it is set on', () => {
  expect(watchedOn(byName(busy, 'GitHub · work'), busy).map((watched) => watched.repo)).toEqual([
    'laurens-hope-site',
    'laurens-hope-inventory',
    'laurens-hope-media-site',
    'laurens-hope-shared',
    'laurens-hope-locket',
  ]);
  expect(watchedOn(byName(busy, 'AWS · personal'), busy).map((watched) => watched.repo)).toEqual(['midavis1111/MorningWord', 'midavis1111/Vermeer']);
});

test('pipelines count the deploy branches with one, and a broken AWS account sums them on its watched repos', () => {
  expect(pipelineCount(repo(busy, 'laurens-hope-inventory'))).toBe(2);
  expect(pipelineCount(repo(busy, 'laurens-hope-shared'))).toBe(0);
  expect(pipelinesCantRead(byName(busy, 'AWS · personal'), busy)).toBe(2);
});

test('repo status: can’t be read beats not on this PC, which beats pipeline can’t be read', () => {
  expect(repoStatus(repo(busy, 'laurens-hope-site'), busy)).toBe('cantRead');
  expect(repoStatus(repo(busy, 'midavis1111/Vermeer'), busy)).toBe('notOnPc');
  expect(repoStatus(repo(busy, 'midavis1111/MorningWord'), busy)).toBe('pipelineCantRead');
  expect(repoStatus(repo(busy, 'midavis1111/Wren'), busy)).toBe('ok');
});

test('a repo its account no longer lists reads can’t be read, even with a healthy account', () => {
  const flagged = { ...repo(busy, 'midavis1111/Wren'), cantRead: true };
  expect(repoStatus(flagged, busy)).toBe('cantRead');
});

test('short repo names drop the owner, and run together as possessives', () => {
  expect(shortRepo('midavis1111/MorningWord')).toBe('MorningWord');
  expect(shortRepo('laurens-hope-site')).toBe('laurens-hope-site');
  expect(possessives(['midavis1111/MorningWord', 'midavis1111/Vermeer'])).toBe('MorningWord’s and Vermeer’s');
  expect(possessives(['a', 'b', 'c'])).toBe('a’s, b’s and c’s');
});

test('problems: broken accounts first, then expiring soon, then watched repos not on this PC', () => {
  const soon = {
    ...byName(busy, 'GitHub · personal'),
    expiresAt: new Date(now.getTime() + 3 * 86_400_000).toISOString(),
  };
  const settings = { ...busy, accounts: busy.accounts.map((account) => (account.id === soon.id ? soon : account)) };

  const list = problems(settings, now);

  expect(list.map((problem) => (problem.kind === 'notOnPc' ? `notOnPc ${problem.repo.repo}` : `${problem.kind} ${problem.account.name}`))).toEqual([
    'broken GitHub · work',
    'broken AWS · personal',
    'expiring GitHub · personal',
    'notOnPc midavis1111/Vermeer',
  ]);
});

test('the busy fixture has the three things the board shows', () => {
  expect(problems(busy, now)).toHaveLength(3);
});

test('day one: nothing connected, no problems, and the empty answer is day one too', () => {
  expect(settingsView(dayOneSettings(now))).toBe('dayOne');
  expect(settingsView(EMPTY_SETTINGS)).toBe('dayOne');
  expect(settingsView(busy)).toBe('busy');
  expect(problems(EMPTY_SETTINGS, now)).toEqual([]);
});

test('Ops points at each broken account, the first one with a line', () => {
  const pointer = opsPointer(busy, now);

  expect(pointer.pills).toEqual([
    { accountId: 'gh-work', provider: 'github', text: 'GitHub · work expired' },
    { accountId: 'aws-personal', provider: 'aws', text: 'AWS · personal signed out' },
  ]);
  expect(pointer.line).toEqual({ accountId: 'gh-work', text: '5 repos have no GitHub work since Nov 30: GitHub · work expired 2 days ago.' });
  expect(pointer.repos.get('laurens-hope-inventory')).toEqual({
    github: { status: 'Can’t read · token expired', detail: 'Last read Nov 30, 2:09 PM CT. Replace the GitHub · work token in Settings.' },
  });
  expect(pointer.repos.get('midavis1111/MorningWord')).toEqual({
    aws: { status: 'Can’t read · signed out', detail: 'Run aws sso login --profile personal, or open Settings.' },
  });
  expect(pointer.repos.has('midavis1111/Wren')).toBe(false);
});

test('Ops points at nothing when every account is fine, or nothing is connected', () => {
  expect(opsPointer(EMPTY_SETTINGS, now)).toEqual({ pills: [], line: null, repos: new Map() });
});

test('the sub-page addresses', () => {
  expect(accountHref('gh-work')).toBe('/settings?account=gh-work');
  expect(pickHref()).toBe('/settings?pick');
  expect(repoSettingsHref('midavis1111/Wren')).toBe('/settings?repo=midavis1111%2FWren');
});

test('moving an item reorders, and stays put at either end', () => {
  expect(moveItem(['a', 'b', 'c'], 2, -1)).toEqual(['a', 'c', 'b']);
  expect(moveItem(['a', 'b', 'c'], 0, -1)).toEqual(['a', 'b', 'c']);
  expect(moveItem(['a', 'b', 'c'], 2, 1)).toEqual(['a', 'b', 'c']);
});

test('repos pushed over six months ago go behind "+ N more"', () => {
  const day = 86_400_000;
  const at = (days: number) => ({ pushedAt: new Date(now.getTime() - days * day).toISOString() });
  const { recent, older } = splitByAge([at(1), at(400), at(30), at(170), at(190)], now);
  expect(recent.length).toBe(3);
  expect(older.length).toBe(2);
  // Most recently pushed first.
  expect(recent.map((item) => item.pushedAt)).toEqual([at(1), at(30), at(170)].map((item) => item.pushedAt));
});
