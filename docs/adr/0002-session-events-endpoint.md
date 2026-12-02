# 2. The session events endpoint takes only requests no browser would send

Date: 2026-12-01. Status: accepted. Decided in #10, built in #11.

## Context

Ops shows Mike's Claude Code sessions. A hook script, run by Claude Code on this PC, posts each session event to
Wren. Every other Wren API is under the same-origin guard: it takes a request only when Sec-Fetch-Site or Origin
proves it came from Wren's own pages (ADR 0001). The hook is a program, not a page. It sends neither header, so
the guard would refuse it.

Ops must not be spoofable from the web: a website open in Mike's browser must not be able to post fake events.

## Decision

- **`POST /api/ops/events` is the one exception to the same-origin guard, and it is the reverse of it:** it takes a
  request only when it carries **no Origin and no Sec-Fetch-Site**. Anything carrying either is refused with 403
  and no body. That includes `Sec-Fetch-Site: same-origin` and Wren's own Origin, so not even Wren's pages can post.
- **Why that keeps every web page out:** browsers attach Origin to every cross-origin request and to every POST, and
  Sec-Fetch-Site to every request a page makes to a trustworthy address, which localhost and 127.0.0.1 are. A page can't remove either; they are forbidden headers in
  `fetch` and `XMLHttpRequest`. A form post sends Origin too. So a request with neither came from a program on
  this PC, not from a page.
- **It keeps the rest of Wren's protection:** loopback-only binding, and the Host guard, which also blocks DNS
  rebinding. No CORS.
- **No shared secret.** The only callers that can reach loopback without browser headers are programs running
  on this PC. A program running as Mike already has his secrets on disk, the same reasoning as ADR 0001. A
  secret in the hook's settings would sit in a file those same programs can read.
- **Every other API keeps its current rules.** Reading the board (`GET /api/ops/board`) is a data API under the
  same-origin guard like any other, so no website can read what Mike's sessions are doing.

## Consequences

- Any program on this PC can post session events, so it could put fake sessions on the board. That is no worse
  than what it could already do as Mike.
- If a browser ever stopped sending both headers on a POST (a very old browser, or one with them turned off),
  a page in it could post events. Current Edge and Chrome always send them. The browser tests check that
  Wren's own page is refused.
- The exception is tied to one method and one path in `SameOriginGuard`, so a new endpoint never inherits it.
