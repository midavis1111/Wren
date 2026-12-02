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
A repo Wren has been told to follow. Ops and Work show only watched repos.
_Avoid_: Project, tracked repo

**Account**:
One sign-in Wren reads a provider with, such as GitHub work or GitHub personal. Every watched repo
belongs to one account.
_Avoid_: Connection, profile, login

**Session**:
One running Claude Code conversation on this machine, belonging to the watched repo whose folder it
runs in.
_Avoid_: Agent, chat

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
