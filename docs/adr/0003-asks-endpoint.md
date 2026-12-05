# 3. The asks endpoint takes only requests no browser would send

Date: 2026-12-04. Status: accepted. Decided in #42, built in #44.

## Context

Ops on the Edge answers Claude: when a session wants to run a tool, its hook posts an **Ask** to Wren and waits for
Mike's Allow or Deny. The hook is the same program as in ADR 0002, posting to loopback with no browser headers. A
web page must never be able to post an Ask, because a held Ask is what Mike's tap answers: a fake one could put a
card on the Edge that looks like a real session's.

## Decision

- **`POST /api/ops/asks` takes ADR 0002's rule, for that one method and path only:** a request is taken only when it
  carries **no Origin and no Sec-Fetch-Site**. Anything carrying either is refused with 403 and no body, Wren's own
  pages included. `SameOriginGuard` names the two paths it applies to; no other path inherits it.
- **Answering stays a data API under the same-origin guard.** `POST /api/ops/asks/answer` is a page's request, so it
  must prove it came from Wren's own pages, like every other API. No program-style exception there: a program on this
  PC can't answer an Ask without looking like a page.
- **The hook decides what it prints.** Wren answers the held request with only `allow`, `deny` or no decision. The
  hook turns that into Claude Code's fixed output itself, so nothing Wren sends can add `updatedInput` or
  `updatedPermissions` to a decision.

## Consequences

- As in ADR 0002, any program on this PC can post an Ask. That is no worse than what it could already do as Mike.
- A held Ask is one open request per waiting session, never more than one per PermissionRequest.
