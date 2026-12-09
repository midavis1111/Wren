"""Wren's Claude Code hook: tells Wren's Ops board whenever a session changes.

Claude Code runs this for each hook event registered in Mike's global settings (see hooks/README.md), with the
event's JSON on stdin. It adds the repo (owner/name, from the folder's origin remote, so a worktree anywhere lands
under its main repo) and the branch, then posts the event to Wren on loopback.

Two events wait on Mike (ADR 0003), each posted to Wren's asks endpoint:

- PermissionRequest (#44) waits for Mike's Allow or Deny from Ops (10 minutes at most), then prints Claude Code's
  decision.
- Stop (#45) waits when Wren finds the turn ended on a question (2 minutes at most), and prints Mike's answer as a
  block, so Claude carries on with it: always "Wren (Mike): " and then the answer, added here so no page can drop or
  fake it. A Stop with stop_hook_active (Claude carrying on after a block) is only reported, so it never loops.

Wren answers at once with nothing when it isn't a question or no Wren page is open; when it holds one, its status line
still comes at once and only the answer waits. No answer, Wren off, no status line within a second, or any error: it
prints nothing, so Claude Code carries on as if the hook weren't there. An older Wren that answers a Stop on
the asks endpoint with an error status gets the Stop on the events endpoint instead, so its board still sees it.

It must never get in a session's way: a folder that isn't a git repo sends nothing, Wren not running costs
nothing, every error is swallowed, and it always exits 0. WREN_PORT sets Wren's port (5170 by default).
"""

import http.client
import json
import os
import re
import subprocess
import sys
import urllib.request

POST_TIMEOUT = 1.0
GIT_TIMEOUT = 1.0

# Reaching Wren gets its own short timeout, apart from the wait for Mike: with Wren off, a refused loopback connect
# takes about 2 seconds on Windows. Half a second keeps the hook well inside 2 seconds on a busy machine, and a
# loopback connect to a running Wren takes far less.
CONNECT_TIMEOUT = 0.5
# Wren sends the asks endpoint's status line at once, even for an ask it goes on to hold, and only the body waits on
# Mike. One that takes the connection but doesn't answer within a second (stopped in a debugger, stuck on a lock or a
# slow save) gets no decision, like Wren off, so it never holds up every session's turn end for the whole wait.
STATUS_TIMEOUT = 1.0
# Wren holds a permission ask for 10 minutes at most; a little longer here, and less than the 660 seconds Claude Code
# gives the hook (hooks/README.md).
HOLD_TIMEOUT = 630.0
# Wren holds a question for 2 minutes at most; a little longer here, and less than Stop's 180 seconds.
QUESTION_TIMEOUT = 150.0

# What every answer from Ops starts with, so Claude knows it is Mike's (the rule is in his CLAUDE.md, see README).
MIKE = "Wren (Mike): "
# The longest reply Wren sends; anything longer, or on more than one line, isn't Wren's and is dropped.
REPLY_LIMIT = 500

# Claude Code's decisions, fixed here: nothing Wren sends can add updatedInput or updatedPermissions.
DECISIONS = {
    "allow": {"behavior": "allow"},
    "deny": {"behavior": "deny", "message": "Mike denied this from Wren."},
}

# A git URL's last two path segments: https://github.com/owner/name.git, git@github.com:owner/name.git, ...
REPO_IN_URL = re.compile(r"[:/]([^/:]+)/([^/:]+?)(?:\.git)?/?$")
REMOTE_SECTION = re.compile(r'^\[\s*remote\s+"([^"]*)"\s*\]')


def read(path):
    with open(path, encoding="utf-8", errors="replace") as file:
        return file.read()


def git_dirs(cwd):
    """(git dir, common dir) for the repo holding cwd, or None. Read from disk, since starting git takes ~0.2 sec
    on Windows: a worktree's .git is a file naming its git dir, whose commondir names the main repo's."""
    folder = os.path.abspath(cwd)
    while True:
        dot_git = os.path.join(folder, ".git")
        if os.path.isdir(dot_git):
            return dot_git, dot_git
        if os.path.isfile(dot_git):
            line = read(dot_git).strip()
            if not line.startswith("gitdir:"):
                return None
            git_dir = os.path.normpath(os.path.join(folder, line[len("gitdir:"):].strip()))
            common = os.path.join(git_dir, "commondir")
            common_dir = os.path.normpath(os.path.join(git_dir, read(common).strip())) if os.path.isfile(common) else git_dir
            return git_dir, common_dir
        parent = os.path.dirname(folder)
        if parent == folder:
            return None
        folder = parent


def origin_url(cwd, common_dir):
    """The origin remote's URL from the repo's config; git itself only when the config doesn't say plainly."""
    section = None
    for line in read(os.path.join(common_dir, "config")).splitlines():
        line = line.strip()
        header = REMOTE_SECTION.match(line)
        if header:
            section = header.group(1)
        elif line.startswith("["):
            section = None
        elif section == "origin" and line.split("=", 1)[0].strip().lower() == "url":
            return line.split("=", 1)[1].strip()
    try:
        result = subprocess.run(
            ["git", "-C", cwd, "remote", "get-url", "origin"],
            capture_output=True,
            text=True,
            timeout=GIT_TIMEOUT,
            # No console window flashing up on Windows.
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    except (OSError, subprocess.SubprocessError):
        return None
    return result.stdout.strip() if result.returncode == 0 else None


def repo_of(cwd, common_dir):
    """owner/name from the folder's origin remote, or None when it has none."""
    match = REPO_IN_URL.search(origin_url(cwd, common_dir) or "")
    return f"{match.group(1)}/{match.group(2)}" if match else None


def branch_of(git_dir):
    """The checked-out branch; empty on a detached HEAD. Works on a branch with no commits yet."""
    head = read(os.path.join(git_dir, "HEAD")).strip()
    return head[len("ref: refs/heads/"):] if head.startswith("ref: refs/heads/") else ""


def port():
    return os.environ.get("WREN_PORT") or "5170"


def post(payload):
    request = urllib.request.Request(
        f"http://127.0.0.1:{port()}/api/ops/events",
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    # Straight to loopback: never through a proxy set in the environment.
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    with opener.open(request, timeout=POST_TIMEOUT):
        pass


class Refused(Exception):
    """Wren answered the asks endpoint with a status other than 200."""


def hold(payload, wait):
    """Posts a PermissionRequest or Stop to Wren's asks endpoint and waits up to `wait` seconds for Wren's answer,
    as a dict, or None. Raises Refused when Wren answers with any status but 200 (an older Wren doesn't take a Stop
    there). Raises a timeout when the status line takes longer than STATUS_TIMEOUT: no decision, like Wren off, and
    never a second post. Straight to loopback, never through a proxy (http.client uses none)."""
    connection = http.client.HTTPConnection("127.0.0.1", int(port()), timeout=CONNECT_TIMEOUT)
    try:
        connection.connect()
        # Kept: http.client lets go of connection.sock when a response will close the connection.
        sock = connection.sock
        sock.settimeout(STATUS_TIMEOUT)
        connection.request(
            "POST",
            "/api/ops/asks",
            body=json.dumps(payload).encode("utf-8"),
            headers={"Content-Type": "application/json"},
        )
        response = connection.getresponse()
        if response.status != 200:
            raise Refused()
        # The status line came: only now the long wait, for the answer in the body.
        sock.settimeout(wait)
        answer = json.loads(response.read().decode("utf-8"))
    finally:
        connection.close()
    return answer if isinstance(answer, dict) else None


def decision_of(answer):
    """Mike's Allow or Deny: "allow", "deny" or None."""
    decision = (answer or {}).get("decision")
    return decision if decision in DECISIONS else None


def reply_of(answer):
    """Mike's answer to a question, one line as Wren sends it, or None."""
    reply = (answer or {}).get("reply")
    if not isinstance(reply, str):
        return None
    reply = reply.strip()
    if not reply or len(reply) > REPLY_LIMIT or reply != " ".join(reply.splitlines()):
        return None
    return reply


def write(output):
    sys.stdout.write(json.dumps(output, separators=(",", ":")))
    sys.stdout.flush()


def decide(decision):
    """Prints Claude Code's PermissionRequest decision, exactly."""
    write({"hookSpecificOutput": {"hookEventName": "PermissionRequest", "decision": DECISIONS[decision]}})


def answer_stop(reply):
    """Prints a Stop block carrying Mike's answer, exactly: Claude carries on with it as its next instruction."""
    write({"decision": "block", "reason": MIKE + reply})


def main():
    payload = json.loads(sys.stdin.buffer.read().decode("utf-8", errors="replace"))
    if not isinstance(payload, dict):
        return
    cwd = payload.get("cwd") or os.getcwd()
    dirs = git_dirs(cwd)
    if not dirs:
        return
    git_dir, common_dir = dirs
    repo = repo_of(cwd, common_dir)
    if not repo:
        return
    payload["repo"] = repo
    payload["branch"] = branch_of(git_dir)
    event = payload.get("hook_event_name")
    if event == "PermissionRequest":
        try:
            decision = decision_of(hold(payload, HOLD_TIMEOUT))
        except Refused:
            return
        if decision:
            decide(decision)
        return
    if event == "Stop" and payload.get("stop_hook_active") is not True:
        try:
            reply = reply_of(hold(payload, QUESTION_TIMEOUT))
        except Refused:
            # An older Wren, from before it took a Stop on the asks endpoint (#45): report it as an event, as it
            # expects. Only on an answer: a connection error (Wren off) or a status line that never comes (Wren hung)
            # falls through to the quiet exit, so the hook never waits twice.
            post(payload)
            return
        if reply:
            answer_stop(reply)
        return
    post(payload)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        pass
    sys.exit(0)
