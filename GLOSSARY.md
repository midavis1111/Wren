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
answer counts. The Ops badge counts the open Asks.
_Avoid_: Prompt, request, approval

**Stack**:
A repo's Asks at the top of its column, oldest open Ask on top so nothing waits forever behind newer ones, with
"1 of 2" when there is more than one. Only the top card shows in full.
_Avoid_: Queue, list

**Pop-up**:
A new Ask shown large over the board for 8 seconds, answerable there, while it also sits on its stack. Never for an
Ask already there when the page loaded, nor while an open card is up.
_Avoid_: Toast, notification, alert

**Open card**:
One Ask opened over the board: Claude's whole message, its buttons, a reply box, the next card on its stack and what
is moving in its repo.
_Avoid_: Detail view, modal

**Run line**:
One Actions run, pipeline run or walk on the Edge, at the bottom of its repo's column: what it is, its state
word and how long. Failed, waiting on an approval or a decision, running (slow first), queued, then passed, deployed or
signed off in the last 10 minutes. Watch-only: a failed or waiting line opens the run's own page, and nothing on the Edge approves or writes.
A run is slow at twice its usual time or more, its usual time read from at least 3 passing runs.
_Avoid_: Row, status, job

**Walk**:
Design checking a phase of an issue from screenshots, round by round, as Workbench reports it: taking shots, Design
reviewing, Mike deciding, Code fixing, then signed off. One blue run line per repo, issue and phase, newest report
winning; amber while Mike decides, and gone 10 minutes after sign-off. Only for a repo Wren watches.
_Avoid_: Review, QA pass

**Doing now**:
What a Working session's own thread is doing at this moment, from the hook's PreToolUse: "Running dotnet test",
"Editing Reports/LowStockReport.cs", or Thinking between tools. Working when the hook doesn't send PreToolUse.
_Avoid_: Activity, current tool

**Quiet turn**:
A session's turn that Mike didn't start (a child's report, another session's message, a subagent handing back, a
scheduled run), which Ops leaves off the board unless it asks for a permission. Told apart by the prompt's opening once
the desktop app's system reminders in front of it are set aside.
_Avoid_: Background turn, system turn

**Nested session**:
A session that another session started (a coordinator's child, a review session, a side session), shown under its
parent's card on Ops with "from" and the parent's title. A subagent is not one: it stays a count on its session's card.
_Avoid_: Child card, subagent

**Idle status**:
The desktop app's own `idle` or `busy` for a session, read from its session file. A Working card whose session has been
idle for a minute becomes Your turn, or leaves the board if it never had a prompt.
_Avoid_: Liveness, activity

**Glance**:
What opens over Ops when Mike clicks a session's card, so he can tell at a look whether it is on track and whether he
needs to go back to it: its state, its task list by name and what it is doing now, then the current turn's narration
and tool rows under the prompt that started it.
_Avoid_: Pop-up, open card, session view, detail view

**Narration**:
The sentences Claude writes to Mike between its tool calls while it works ("Found the pattern. Checking how the front
end orders sessions."), as opposed to its final reply.
_Avoid_: Thinking, thoughts, log

**Tool row**:
One line in a glance for something Claude ran: a command by its description, a file it read or changed, a search, a
page it opened.
_Avoid_: Step, event, action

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
