import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { AddAccountDialog } from './AddAccountDialog';
import { AWS_PROFILES, NOW, busySettings } from './settingsFixtures';
import type { AwsAccount, CheckFailure, CheckResult, GitHubAccount, Provider } from './settingsModel';

const now = new Date(NOW);
const busy = busySettings(now);
/** The accounts are what the page was given; adding starts from none, so the name hint is "work". */
const settings = { ...busy, accounts: [] };
const github = busy.accounts.find((account) => account.id === 'gh-personal') as GitHubAccount;
const aws = busy.accounts.find((account) => account.id === 'aws-work') as AwsAccount;

/** A made-up token: long enough that its middle is hidden. It must never reach the DOM. */
const TOKEN = 'github_pat_11AXQ0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijkla7Q2';

interface Call {
  method: string;
  path: string;
  body: unknown;
}

let calls: Call[] = [];
let answers: CheckResult[] = [];

beforeEach(() => {
  calls = [];
  answers = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET';
      calls.push({ method, path: String(input), body: init?.body ? JSON.parse(String(init.body)) : undefined });
      const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
      if (String(input).startsWith('/api/settings/checks/')) return json(answers.length > 1 ? answers.shift() : answers[0]);
      if (String(input) === '/api/settings/aws/profiles') return json(AWS_PROFILES);
      return json({ checkId: 'c1' }, 202);
    }),
  );
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function show(provider?: Provider, replace?: GitHubAccount | AwsAccount) {
  const onClose = vi.fn();
  render(<AddAccountDialog settings={settings} now={now} provider={provider} replace={replace} onClose={onClose} />);
  return onClose;
}

function paste(text = TOKEN) {
  fireEvent.paste(screen.getByLabelText(/read-only token/i), { clipboardData: { getData: () => text } });
}

const failed = (failure: CheckFailure): CheckResult => ({ state: 'failed', failure });

async function fail(failure: CheckFailure, provider: Provider = 'github') {
  answers = [failed(failure)];
  show(provider);
  if (provider === 'github') paste();
  else await screen.findByRole('option', { name: /lh-ops/ });
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  await screen.findByRole('alert');
}

test('GitHub opens with the name empty, the next free name as its hint, and the permissions to grant', () => {
  show();
  const name = screen.getByLabelText('Name') as HTMLInputElement;
  expect(name.value).toBe('');
  expect(name.placeholder).toBe('GitHub · work');
  expect(screen.getByText('Contents: read')).toBeTruthy();
  const link = screen.getByRole('link', { name: /Open GitHub’s token page/ });
  expect(link.getAttribute('href')).toBe('https://github.com/settings/personal-access-tokens/new');
  expect(link.getAttribute('target')).toBe('_blank');
  expect((screen.getByRole('button', { name: 'Check and save' }) as HTMLButtonElement).disabled).toBe(true);
});

test('the name hint is never a name already in use, so with work and personal taken there is none', () => {
  render(<AddAccountDialog settings={busy} now={now} onClose={() => {}} />);
  expect((screen.getByLabelText('Name') as HTMLInputElement).placeholder).toBe('');
});

test('a pasted token shows only its first 16 and last 4 characters, and Backspace clears it', () => {
  const { baseElement } = render(<AddAccountDialog settings={settings} now={now} onClose={() => {}} />);
  paste();
  const field = screen.getByLabelText(/read-only token/i) as HTMLInputElement;
  expect(field.value).toBe(`${TOKEN.slice(0, 16)}…••••••••…a7Q2`);
  expect(baseElement.innerHTML).not.toContain(TOKEN);
  expect(baseElement.innerHTML).not.toContain(TOKEN.slice(20, 40));
  expect((screen.getByRole('button', { name: 'Check and save' }) as HTMLButtonElement).disabled).toBe(false);
  fireEvent.keyDown(field, { key: 'Backspace' });
  expect(field.value).toBe('');
  expect((screen.getByRole('button', { name: 'Check and save' }) as HTMLButtonElement).disabled).toBe(true);
});

test('the check shows its steps, then the green result with the facts and the way on', async () => {
  answers = [
    {
      state: 'running',
      steps: [
        { text: 'GitHub answered · mdavis-lh', state: 'done' },
        { text: 'The token is read-only', state: 'done' },
        { text: 'Reading what it can see in laurens-hope…', state: 'running' },
        { text: 'Checking when it expires', state: 'pending' },
      ],
    },
    { state: 'ok', account: { ...github, login: 'mdavis-lh', owner: 'laurens-hope', repoCount: 19, tokenLast4: 'a7Q2', expiresAt: new Date(now.getTime() + 88 * 86_400_000).toISOString() } },
  ];
  const { baseElement } = render(<AddAccountDialog settings={settings} now={now} onClose={() => {}} />);
  paste();
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));

  await screen.findByText('Checking when it expires');
  expect((screen.getByRole('button', { name: 'Checking…' }) as HTMLButtonElement).disabled).toBe(true);
  expect(screen.getByText(/You can close this; Wren finishes the check/)).toBeTruthy();
  // The name left empty goes empty; the server names it from the check.
  expect(calls.find((call) => call.method === 'POST')?.body).toEqual({ name: '', token: TOKEN });

  const status = await screen.findByRole('status', undefined, { timeout: 3000 });
  expect(within(status).getByText('Connected as mdavis-lh')).toBeTruthy();
  expect(within(status).getByText('19 repos in laurens-hope')).toBeTruthy();
  expect(within(status).getByText('Yes: contents, actions, issues, deployments')).toBeTruthy();
  expect(within(status).getByText(/in 88 days\. Wren reminds you 7 days before\./)).toBeTruthy();
  expect(within(status).getByText('Saved on this PC, ending …a7Q2. Wren won’t show it again.')).toBeTruthy();
  // Said once: the Token row, not again in the note under it.
  expect(screen.getAllByText(/won’t show it again/)).toHaveLength(1);
  expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe(github.name);
  expect((screen.getByLabelText(/read-only token/i) as HTMLInputElement).value).toBe('Token ending …a7Q2 · saved');
  expect(screen.getByRole('link', { name: /Pick repos to watch/ }).getAttribute('href')).toBe('/settings?pick');
  expect(screen.getByRole('button', { name: 'Done' })).toBeTruthy();
  expect(baseElement.innerHTML).not.toContain(TOKEN);
});

test.each([
  [{ kind: 'badToken' }, 'Not a token GitHub knows', /GitHub said 401/, 'Paste it again'],
  [{ kind: 'expired', endedAt: '2026-11-30T20:10:00.000Z' }, 'This token has expired', /It ended Nov 30\./, 'Open GitHub’s token page'],
  [{ kind: 'missingPermissions', missing: ['Actions: read', 'Issues: read'] }, 'Missing read permissions', /It can’t read Actions or Issues, so Ops would show no CI runs and no tickets\./, 'See the list'],
  [{ kind: 'canWrite', write: ['Contents: write'] }, 'This token can write', /It has Contents: write\. Wren only takes read-only tokens/, 'Open GitHub’s token page'],
  [{ kind: 'unreachable' }, 'Can’t reach GitHub', /No answer from api\.github\.com in 10 sec\. The token is kept/, null],
] as const)('a GitHub check that fails shows only %j', async (failure, title, words, actionName) => {
  await fail(failure as unknown as CheckFailure);
  const box = screen.getByRole('alert');
  expect(within(box).getByText(title)).toBeTruthy();
  expect(within(box).getByText(words)).toBeTruthy();
  if (actionName) expect(within(box).getByRole(actionName.startsWith('Open') ? 'link' : 'button', { name: new RegExp(actionName) })).toBeTruthy();
  expect(screen.getAllByRole('alert')).toHaveLength(1);
  expect(screen.getByRole('button', { name: 'Check again' })).toBeTruthy();
});

test.each([
  ['github', { kind: 'unreachable' }],
  ['aws', { kind: 'unreachable' }],
] as const)('when %s can’t be reached, Check again is the one retry: no Try again beside it', async (provider, failure) => {
  await fail(failure as unknown as CheckFailure, provider);
  expect(screen.queryByRole('button', { name: /Try again/ })).toBeNull();
  expect(screen.getAllByRole('button', { name: 'Check again' })).toHaveLength(1);
});

test('See the list shows the missing permissions, and Paste it again clears the token', async () => {
  await fail({ kind: 'missingPermissions', missing: ['Actions: read', 'Issues: read'] });
  expect(screen.queryByText('Issues: read', { selector: '.sa-fail .sa-chip' })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'See the list' }));
  expect(screen.getByText('Issues: read', { selector: '.sa-fail .sa-chip' })).toBeTruthy();
  cleanup();

  await fail({ kind: 'badToken' });
  fireEvent.click(screen.getByRole('button', { name: 'Paste it again' }));
  expect((screen.getByLabelText(/read-only token/i) as HTMLInputElement).value).toBe('');
  expect(screen.queryByRole('alert')).toBeNull();
});

test('AWS lists the profiles on this PC and starts with the first one’s region', async () => {
  show('aws');
  await screen.findByRole('option', { name: 'lh-ops · SSO, account 4821…' });
  expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe('');
  expect((screen.getByLabelText('Name') as HTMLInputElement).placeholder).toBe('AWS · work');
  expect((screen.getByLabelText('Profile') as HTMLSelectElement).value).toBe('lh-ops');
  expect((screen.getByLabelText('Region') as HTMLSelectElement).value).toBe('us-east-1');
  expect(screen.getByText('Profiles found on this PC')).toBeTruthy();
  expect(screen.getByText('SSO · account 7310 2208 4419')).toBeTruthy();

  fireEvent.change(screen.getByLabelText('Profile'), { target: { value: 'personal' } });
  expect((screen.getByLabelText('Region') as HTMLSelectElement).value).toBe('us-east-2');
  expect(screen.getByRole('option', { name: 'us-east-2 · Ohio' })).toBeTruthy();
});

test('an AWS check shows its steps, then the green result', async () => {
  answers = [
    { state: 'running', steps: [{ text: 'Signed in as WrenRead in account 4821 0937 1156', state: 'done' }, { text: 'Listing pipelines in us-east-1…', state: 'running' }] },
    { state: 'ok', account: aws },
  ];
  show('aws');
  await screen.findByRole('option', { name: /lh-ops/ });
  // A name Mike types goes as typed.
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'AWS · work' } });
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  await screen.findByText('Listing pipelines in us-east-1…');
  expect(calls.find((call) => call.method === 'POST')?.body).toEqual({ name: 'AWS · work', profile: 'lh-ops', region: 'us-east-1' });
  const status = await screen.findByRole('status', undefined, { timeout: 3000 });
  expect(within(status).getByText('Connected to account 4821 0937 1156')).toBeTruthy();
  expect(within(status).getByText('9 in us-east-1 · 6 build repos you watch')).toBeTruthy();
  expect(within(status).getByText('WrenRead (read-only role)')).toBeTruthy();
  expect(within(status).getByText(/^Until .* CT\. When it ends/)).toBeTruthy();
  expect(screen.getByRole('link', { name: /Match pipelines to repos/ }).getAttribute('href')).toBe('/settings/watched-repos');
});

test.each([
  [{ kind: 'signedOut', profile: 'personal', since: '2026-12-02T17:12:00.000Z' }, 'Sign-in ended for personal', /The SSO session ended 3 h ago\. Sign in, then check again\./, 'aws sso login --profile personal'],
  [{ kind: 'accessDenied', action: 'codepipeline:ListPipelines' }, 'Not allowed to read pipelines', /AccessDenied on codepipeline:ListPipelines\. The role needs read access to CodePipeline\./, null],
  [{ kind: 'noPipelines', region: 'us-east-2', other: { region: 'us-east-1', count: 9 } }, 'No pipelines in us-east-2', /The profile works, but this region has none\. us-east-1 has 9\./, null],
  [{ kind: 'unreachable' }, 'Can’t reach AWS', /No answer from AWS in 10 sec\. Wren will try again\./, null],
  [{ kind: 'profileNotFound', profile: 'wren-gone' }, 'No profile wren-gone on this PC', /It isn’t in ~\/\.aws\/config\. Add it with the AWS CLI, then check again\./, 'aws configure --profile wren-gone'],
] as const)('an AWS check that fails shows only %j', async (failure, title, words, command) => {
  await fail(failure as unknown as CheckFailure, 'aws');
  const box = screen.getByRole('alert');
  expect(within(box).getByText(title)).toBeTruthy();
  expect(within(box).getByText(words)).toBeTruthy();
  if (command) expect(within(box).getByText(command)).toBeTruthy();
  expect(screen.getAllByRole('alert')).toHaveLength(1);
});

test('with no profiles on this PC, AWS says so and offers the command that sets one up', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => new Response('[]')),
  );
  show('aws');
  const box = await screen.findByRole('alert');
  expect(within(box).getByText('No AWS profiles on this PC')).toBeTruthy();
  expect(within(box).getByText('aws configure sso')).toBeTruthy();
  expect((screen.getByRole('button', { name: 'Check and save' }) as HTMLButtonElement).disabled).toBe(true);
});

test('Use the other region checks again with it', async () => {
  answers = [{ state: 'failed', failure: { kind: 'noPipelines', region: 'us-east-2', other: { region: 'us-east-1', count: 9 } } }];
  show('aws');
  await screen.findByRole('option', { name: /lh-ops/ });
  fireEvent.change(screen.getByLabelText('Region'), { target: { value: 'us-east-2' } });
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Use us-east-1' }));
  await waitFor(() => expect(calls.filter((call) => call.method === 'POST')).toHaveLength(2));
  expect(calls.filter((call) => call.method === 'POST')[1].body).toEqual({ name: '', profile: 'lh-ops', region: 'us-east-1' });
});

test('replacing a token has no choice or name, and puts the new token to that account', async () => {
  answers = [{ state: 'ok', account: github }];
  show('github', github);
  expect(screen.getByRole('dialog', { name: 'Replace the token' })).toBeTruthy();
  expect(screen.queryByLabelText('Name')).toBeNull();
  expect(screen.queryByRole('button', { name: /^GitHub/ })).toBeNull();
  paste();
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  await screen.findByRole('status');
  const put = calls.find((call) => call.method === 'PUT');
  expect(put?.path).toBe('/api/settings/accounts/gh-personal/token');
  expect(put?.body).toEqual({ token: TOKEN });
  expect(screen.queryByRole('link', { name: /Pick repos to watch/ })).toBeNull();
});

test('changing a profile starts from the account’s own and puts to that account', async () => {
  answers = [{ state: 'ok', account: aws }];
  show('aws', aws);
  expect(screen.getByRole('dialog', { name: 'Change the profile' })).toBeTruthy();
  await screen.findByRole('option', { name: /personal/ });
  expect((screen.getByLabelText('Profile') as HTMLSelectElement).value).toBe('lh-ops');
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  await screen.findByRole('status');
  const put = calls.find((call) => call.method === 'PUT');
  expect(put?.path).toBe('/api/settings/accounts/aws-work/aws');
  expect(put?.body).toEqual({ profile: 'lh-ops', region: 'us-east-1' });
});

test('Cancel closes, even in the middle of a check', async () => {
  answers = [{ state: 'running', steps: [{ text: 'GitHub answered', state: 'running' }] }];
  const onClose = show();
  paste();
  fireEvent.click(screen.getByRole('button', { name: 'Check and save' }));
  await screen.findByText('GitHub answered');
  fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(onClose).toHaveBeenCalled();
});
