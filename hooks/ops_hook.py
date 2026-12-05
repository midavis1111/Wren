"""Wren's Claude Code hook: tells Wren's Ops board whenever a session changes.

Claude Code runs this for each hook event registered in Mike's global settings (see hooks/README.md), with the
event's JSON on stdin. It adds the repo (owner/name, from the folder's origin remote, so a worktree anywhere lands
under its main repo) and the branch, then posts the event to Wren on loopback.

A PermissionRequest is the one event it waits on (#44, ADR 0003): it posts it to Wren's asks endpoint and waits
for Mike's Allow or Deny from Ops, then prints Claude Code's decision. Wren answers at once with no decision when no
Wren page is open, and after 10 minutes at most. No decision, Wren off, or any error: it prints nothing, so Claude
Code's own permission prompt carries on as if the hook weren't there.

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
# takes about 2 seconds on Windows.
CONNECT_TIMEOUT = 1.0
# Wren holds an ask for 10 minutes at most; a little longer here, and less than the 660 seconds Claude Code gives
# the hook (hooks/README.md).
HOLD_TIMEOUT = 630.0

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


def hold(payload):
    """Posts a PermissionRequest to Wren's asks endpoint and waits for Mike's answer: "allow", "deny" or None.
    Straight to loopback, never through a proxy (http.client uses none)."""
    connection = http.client.HTTPConnection("127.0.0.1", int(port()), timeout=CONNECT_TIMEOUT)
    try:
        connection.connect()
        connection.sock.settimeout(HOLD_TIMEOUT)
        connection.request(
            "POST",
            "/api/ops/asks",
            body=json.dumps(payload).encode("utf-8"),
            headers={"Content-Type": "application/json"},
        )
        response = connection.getresponse()
        if response.status != 200:
            return None
        answer = json.loads(response.read().decode("utf-8"))
    finally:
        connection.close()
    decision = answer.get("decision") if isinstance(answer, dict) else None
    return decision if decision in DECISIONS else None


def decide(decision):
    """Prints Claude Code's PermissionRequest decision, exactly."""
    output = {"hookSpecificOutput": {"hookEventName": "PermissionRequest", "decision": DECISIONS[decision]}}
    sys.stdout.write(json.dumps(output, separators=(",", ":")))
    sys.stdout.flush()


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
    if payload.get("hook_event_name") == "PermissionRequest":
        decision = hold(payload)
        if decision:
            decide(decision)
        return
    post(payload)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        pass
    sys.exit(0)
