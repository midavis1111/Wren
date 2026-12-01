# 1. Wren has no in-app lock; the Windows account is the boundary

Date: 2026-12-01. Status: accepted. Decided in #9.

## Context

The shell shipped with an Ops lock: Ops opened only with a Glance link, a per-device link with a
secret key after the `#`, made and turned off in Settings. #9 asked whether to widen that into one
unlock for the whole site.

Working through it showed the lock protects nothing:

- **Wren can't tell its windows apart.** The main window and the Edge widget are the same page on the
  same machine. Anything that lets one in lets all of them in.
- **Settings has to stay open to make a key,** so any Wren window could make itself a key. Locking
  Settings too only moves the problem to "how does the first unlock happen".
- **What can reach Wren already has the secrets.** Wren listens only on loopback, so the only callers
  are programs on this PC and pages in its browsers. A program running as Mike can read `~/.aws`, the
  `gh` token and connector config straight off the disk. It doesn't need Wren.

## Decision

- **No in-app lock.** Every area opens in every window. Glance links, Glance keys and the Ops gate go.
- **Wren's protection is where callers come from,** and that stays: loopback-only binding, the Host
  guard (blocks DNS rebinding), no CORS, and the same-origin guard. The same-origin guard now covers
  reads from every data API too (Ops now, Work later), not only Settings and state changes, since the
  Glance key was what kept other websites from reading Ops.
- **Credentials carry the real risk, and they're limited outside Wren:** Wren should run with its own
  read-only AWS profile and a narrowly scoped GitHub token.
- **Payments is separate.** Its sign-in, if it's the provider's own login, is a boundary the provider
  enforces, and stays as planned in #1.

## Consequences

- One less concept to build and test. Settings has no tools until something else needs it.
- If a screen other people can see ever needs to show less (the Xeneon Edge in a shared room), that is a
  per-window display choice, not a lock, and needs no keys.
- Anyone signed in to this Windows account can see everything Wren shows. That was already true.
