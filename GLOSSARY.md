# Wren

One developer's private, local-only toolbox: offline utilities, a live view of what's running, and a
planning view of work across his repos.

## Areas

**Ops**:
The live view of what is happening right now across the watched repos: Claude sessions, CI runs and
deploys. Shown in any window; the Xeneon Edge is one place it's shown.
_Avoid_: Dashboard, status board

**Work**:
The planning view of what there is to do across the watched repos: issues, specs and their
sub-issues.
_Avoid_: Backlog, board

## Language

**Watched repo**:
A repo Mike has picked in Settings, from the repos a GitHub account can see, for Wren to follow. Ops
and Work show only watched repos. It may be cloned on this PC or not; folders that share its origin
(the clone and its worktrees) all belong to it.
_Avoid_: Project, tracked repo

**Deploy branch**:
A branch of a watched repo where a merge or push releases it somewhere, such as `staging`,
`production-admin` or `production`. A repo's deploy branches, in order, are its path.
_Avoid_: Release branch, environment

**Path of work**:
How far one branch's commits have got along its repo's deploy branches, and whether each step has
built and deployed.
_Avoid_: Pipeline, timeline

**Account**:
One read-only sign-in Wren reads a provider with, made for Wren alone: GitHub personal, GitHub work,
AWS Lauren's Hope, AWS Morning Word. A watched repo belongs to at most one account per provider.
_Avoid_: Connection, profile, login

**Source**:
One place Ops reads from: Sessions, Local git, GitHub or AWS. Each is fresh, stale or broken on its
own, and says since when.
_Avoid_: Feed, integration, provider

**Session**:
One running Claude Code conversation on this machine, belonging to the watched repo whose folder it
runs in.
_Avoid_: Agent, chat

**Test mode**:
Ops and Work show simulated data only, never mixed with real, with a marker saying so. Simulated
sessions, repos, accounts and sources are the same things with made-up contents, fired from the Test
page. It is off whenever Wren starts.
_Avoid_: Demo mode, sandbox, fake data

**Ask**:
One thing a session is waiting on Mike for, held open by the session's hook so Mike can answer it from Ops: a
permission ask, when Claude wants to run a tool (a Needs you card), or a question, when Claude's turn ended on one (a
Your turn card, with buttons read from the question's final sentence and a Reply…). It is open until Mike answers it, it is
released (Mike answered in the session), it times out (after 10 minutes for a permission ask, 2 for a question,
whose card stays until the session's next event), or it is let go (no Wren page was open to show it). Only the first
answer counts.
_Avoid_: Prompt, request, approval

## Session states

**Working**:
Claude is busy on the session's turn.
_Avoid_: Busy, running

**Your turn**:
Claude has finished and the session waits for Mike's next message.
_Avoid_: Idle, done

**Needs you**:
Claude is stopped partway through, waiting on Mike to approve something or answer a question.
_Avoid_: Blocked, waiting

**Waiting**:
A session that is either Your turn or Needs you.
