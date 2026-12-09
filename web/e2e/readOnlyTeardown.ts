/**
 * Eval 13 (#48): across the whole browser run, Wren only read GitHub and AWS. The fake cloud (fakeCloud.mjs) records
 * every call; after the last test, any GitHub call that isn't a GET, or any AWS call that isn't a read operation (List*,
 * Get*, BatchGet*: STS GetCallerIdentity and Logs GetLogEvents among them), fails the run. AWS reads are POSTs, so for
 * AWS the operation is what counts, not the method.
 */
const READ_OPERATION = /^(List|Get|BatchGet)[A-Z]/;

interface Seen {
  to: 'github' | 'aws';
  method: string;
  path?: string;
  operation?: string | null;
}

export default async function readOnlyTeardown() {
  const port = Number(process.env.WREN_E2E_FAKE_PORT ?? 5198);
  const response = await fetch(`http://127.0.0.1:${port}/api/seen`);
  if (!response.ok) throw new Error(`Eval 13: the fake cloud didn't say what it saw (${response.status}).`);
  const seen = (await response.json()) as Seen[];
  const writes = seen.filter((call) => (call.to === 'github' ? call.method !== 'GET' : !READ_OPERATION.test(call.operation ?? '')));
  if (writes.length > 0) {
    const named = writes.map((call) => (call.to === 'github' ? `GitHub ${call.method} ${call.path}` : `AWS ${call.operation ?? 'an unnamed operation'}`));
    throw new Error(`Eval 13: Wren wrote to the cloud, which it must never do:\n${[...new Set(named)].join('\n')}`);
  }
  // A run that never reached the fake proves nothing about that provider. The full run reaches both (ops-sources and
  // settings-real add accounts); a run of a few files may not, so it only says so.
  for (const [to, name] of [['github', 'GitHub'], ['aws', 'AWS']] as const) {
    if (!seen.some((call) => call.to === to)) console.warn(`Eval 13: the fake cloud saw no ${name} calls, so this run proves nothing about ${name}.`);
  }
  console.log(`Eval 13: ${seen.length} calls to the fake GitHub and AWS, every one a read.`);
}
