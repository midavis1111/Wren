/**
 * Eval 13 (#48): across the whole browser run, Wren only read GitHub and AWS. The fake cloud (fakeCloud.mjs) records
 * every call; after the last test, any GitHub call that isn't a GET, or any AWS call that isn't a read operation (List*,
 * Get*, BatchGet*: STS GetCallerIdentity and Logs GetLogEvents among them), fails the run. AWS reads are POSTs, so for
 * AWS the operation is what counts, not the method.
 *
 * A run that never reached a provider's fake proves nothing about it, so the run also fails when a provider saw no
 * calls although a test that reaches it ran. Which tests reach which provider, each says itself, with `reaches` at its
 * start: the fake keeps the list. Playwright tells a global teardown nothing about the run's filters (its file
 * arguments, --grep, --project, --last-failed, --shard), so the run is not read for them. A full run always runs those
 * tests; a filtered one that left them all out may reach neither provider, and then it only warns.
 */
const READ_OPERATION = /^(List|Get|BatchGet)[A-Z]/;

type Provider = 'github' | 'aws';

interface Seen {
  to: Provider;
  method: string;
  path?: string;
  operation?: string | null;
}

const fakeCloud = () => `http://127.0.0.1:${Number(process.env.WREN_E2E_FAKE_PORT ?? 5198)}`;

/** Says this test reaches `to`'s fake, so eval 13 fails the run if that fake sees no calls. Call it as the test starts. */
export async function reaches(to: Provider) {
  const response = await fetch(`${fakeCloud()}/api/reaches?to=${to}`, { method: 'POST' });
  if (!response.ok) throw new Error(`Eval 13: the fake cloud didn't take "reaches ${to}" (${response.status}).`);
}

async function read<T>(path: string): Promise<T> {
  const response = await fetch(`${fakeCloud()}${path}`);
  if (!response.ok) throw new Error(`Eval 13: the fake cloud didn't say what it saw (${path}: ${response.status}).`);
  return (await response.json()) as T;
}

export default async function readOnlyTeardown() {
  const seen = await read<Seen[]>('/api/seen');
  const expected = new Set(await read<Provider[]>('/api/reaches'));
  const writes = seen.filter((call) => (call.to === 'github' ? call.method !== 'GET' : !READ_OPERATION.test(call.operation ?? '')));
  if (writes.length > 0) {
    const named = writes.map((call) => (call.to === 'github' ? `GitHub ${call.method} ${call.path}` : `AWS ${call.operation ?? 'an unnamed operation'}`));
    throw new Error(`Eval 13: Wren wrote to the cloud, which it must never do:\n${[...new Set(named)].join('\n')}`);
  }
  const unreached: string[] = [];
  for (const [to, name] of [['github', 'GitHub'], ['aws', 'AWS']] as const) {
    if (seen.some((call) => call.to === to)) continue;
    if (expected.has(to)) unreached.push(name);
    else console.warn(`Eval 13: this run ran no test that reaches ${name}, and the fake saw no ${name} calls, so it proves nothing about ${name}.`);
  }
  if (unreached.length > 0) {
    throw new Error(`Eval 13: tests that reach ${unreached.join(' and ')} ran, but the fake saw no calls to it, so Wren never reached it and the run proves nothing.`);
  }
  console.log(`Eval 13: ${seen.length} calls to the fake GitHub and AWS, every one a read.`);
}
