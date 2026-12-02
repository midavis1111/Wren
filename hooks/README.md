# Ops session hook

`ops_hook.py` tells Wren's Ops board whenever a Claude Code session changes. Claude Code runs it for each event
below, from Mike's global settings, so every session in every repo reports with no per-repo setup.

What it does with each event: reads the hook payload from stdin, works out the repo (owner/name, from the folder's
origin remote, so a worktree anywhere lands under its main repo) and the branch, and posts the payload plus those
two to `http://127.0.0.1:5170/api/ops/events` with a 1-second timeout. A folder that isn't a git repo with an
origin sends nothing. Every error is swallowed and it always exits 0, so Wren being off never slows or fails a
session. `WREN_PORT` changes the port.

## Installing it

This is a change to `C:\Users\midav\.claude\settings.json`, made only once Mike approves. Merge these entries
into its `"hooks"` object (it already has `SessionStart` and `PreToolUse` entries: add the `SessionStart` one
below beside the existing one, in the same array). Each has a short timeout and continues on failure, like the
existing hooks.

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
  { "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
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
  { "matcher": "mcp__ccd_turn__update_plan|TodoWrite", "hooks": [{ "type": "command", "command": "python \"D:/Development/Repos/midavis1111/Wren/hooks/ops_hook.py\"", "timeout": 5, "onFailure": "continue" }] }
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
| PermissionRequest | Needs you, with the tool and command it's asking to run. |
| Notification (`permission_prompt` only) | Needs you, when the request event didn't arrive. |
| SubagentStart / SubagentStop | The running-subagent count. |
| PostToolUse (task-list tools only) | The task list: `mcp__ccd_turn__update_plan` in the desktop app, `TodoWrite` in the CLI. Narrowed so the hook doesn't run on every tool call. |

## Before installing: recheck the payload fields

The field names were checked against the Claude Code hooks reference while building Ops, but only the common
fields, PreToolUse and PermissionRequest were read word for word (see the comment on midavis1111/Wren#10).
Before installing, recheck `StopFailure` (`error`, `error_details`, `last_assistant_message`), `Notification`'s
matcher on `notification_type`, and `SubagentStart` / `SubagentStop`. An event Wren can't read shows Ops's
source as broken, so a mismatch is visible rather than silent.

## Checking it

With Wren running, send a prompt in any session in a git repo: it shows on Ops under its repo within a second.
