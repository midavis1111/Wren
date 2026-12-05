# Ops session hook

`ops_hook.py` tells Wren's Ops board whenever a Claude Code session changes. Claude Code runs it for each event
below, from Mike's global settings, so every session in every repo reports with no per-repo setup.

What it does with each event: reads the hook payload from stdin, works out the repo (owner/name, from the folder's
origin remote, so a worktree anywhere lands under its main repo) and the branch, and posts the payload plus those
two to `http://127.0.0.1:5170/api/ops/events` with a 1-second timeout. PermissionRequest is the exception: it
waits for Mike's answer from Ops (see "Answering from Ops" below). A folder that isn't a git repo with an
origin sends nothing. Every error is swallowed and it always exits 0, so Wren being off never slows or fails a
session. `WREN_PORT` changes the port.

## Installing it

This is a change to `C:\Users\midav\.claude\settings.json`, made only once Mike approves. Merge these entries
into its `"hooks"` object (it already has `SessionStart` and `PreToolUse` entries: add the `SessionStart` one
below beside the existing one, in the same array). Each continues on failure, like the existing hooks, and all but
PermissionRequest have a short timeout.

```json
"SessionStart": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"SessionEnd": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"UserPromptSubmit": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"Stop": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"StopFailure": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"PermissionRequest": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 660, "onFailure": "continue" }] }
],
"Notification": [
  { "matcher": "permission_prompt", "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"SubagentStart": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"SubagentStop": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"PostToolUse": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
],
"PostToolUseFailure": [
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
]
```

Why each one:

| Event | What Ops does with it |
|---|---|
| SessionStart | Puts the session on the board (Your turn; Working after an auto-compact). |
| SessionEnd | Marks it ended; it stays 30 minutes, looking ended. |
| UserPromptSubmit | Working, and the start of Mike's prompt. |
| Stop | Your turn, and the start of what Claude last said. |
| StopFailure | Your turn, and a failure pop-up in every Wren window. |
| PermissionRequest | Needs you, with the tool and command it's asking to run, and an Allow / Deny card on Ops. The hook waits for Mike's answer (see below). |
| Notification (`permission_prompt` only) | Needs you, when the request event didn't arrive. |
| SubagentStart / SubagentStop | The running-subagent count. |
| PostToolUse (every tool) | The task list (`mcp__ccd_turn__update_plan` in the desktop app, `TodoWrite` in the CLI), and the sign that a tool Wren was holding an ask for has run: Mike answered Yes in the session, so Ops releases its card. Every tool, so that release always comes; the hook adds a fraction of a second to each tool call. |
| PostToolUseFailure (every tool) | A tool Wren was holding an ask for ran and failed: Mike answered Yes in the session, so Ops releases its card. |

## Before installing: recheck the payload fields

The field names were checked against the Claude Code hooks reference while building Ops, but only the common
fields, PreToolUse and PermissionRequest were read word for word (see the comment on midavis1111/Wren#10).
Before installing, recheck `StopFailure` (`error`, `error_details`, `last_assistant_message`), `Notification`'s
matcher on `notification_type`, and `SubagentStart` / `SubagentStop`. An event Wren can't read shows Ops's
source as broken, so a mismatch is visible rather than silent.

## Answering from Ops (PermissionRequest)

PermissionRequest is the one event the hook waits on. It posts the request to `http://127.0.0.1:5170/api/ops/asks`
(1-second connect timeout) and waits for Mike to tap Allow or Deny on Ops:

- **Allow** prints Claude Code's allow decision for that one call. Never "always allow": no `updatedInput`, no
  `updatedPermissions`, so a tap never changes a permission rule.
- **Deny** prints the deny decision with the message "Mike denied this from Wren.", so Claude knows why.
- **No decision** prints nothing, and Claude Code's own permission prompt carries on as if the hook weren't there.
  That's what happens when no Wren page is open (at once), when Wren is off (within about a second), after 10
  minutes with no answer, or on any error.

Claude Code shows its own permission prompt at the same time, so Mike can still answer in the session. Answering No
or pressing Esc there ends the hook at once. Answering Yes there runs the tool at once; the tool's PostToolUse then
(or PostToolUseFailure, if it failed) tells Ops to drop
its card and end the hook's wait. Only the same call releases it: the same tool and input, on the same thread.

**Timeouts:** PermissionRequest's hook timeout is **660 seconds**: Wren holds an ask for 10 minutes at most, and the
hook gives up a little after that. Every other event keeps its 5-second timeout and never waits.

## Checking it

With Wren running, send a prompt in any session in a git repo: it shows on Ops under its repo within a second.
