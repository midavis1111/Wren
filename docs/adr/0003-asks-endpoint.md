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
  pages included. `SameOriginGuard` names the two paths it applies to, in any case and with any trailing slashes (routing
  serves those spellings too); no other path inherits it.
- **Answering stays a data API under the same-origin guard.** `POST /api/ops/asks/answer` is a page's request, so it
  must prove it came from Wren's own pages, like every other API. No program-style exception there: a program on this
  PC can't answer an Ask without looking like a page.
- **The hook decides what it prints.** Wren answers the held request with only `allow`, `deny` or no decision. The
  hook turns that into Claude Code's fixed output itself, so nothing Wren sends can add `updatedInput` or
  `updatedPermissions` to a decision.
- **The status line comes at once.** A held Ask gets its 200 and headers as soon as it is held, and only the body waits
  for the answer. The hook gives the status line 1 second and then waits the long wait for the body; no status line in
  time is no decision, like Wren off, so a Wren that takes the connection but hangs never stalls every turn end.

## Later: Stop on the same path (#45)

The hook posts every Stop (but one after a block, `stop_hook_active`) to the same asks endpoint, under the same rule:
no Origin and no Sec-Fetch-Site, or 403. Wren applies it to the board, and holds it as a question Ask when the turn
ended on one. Wren answers only `{reply}`: a key's fixed sentence, or Mike's one-line reply checked by the answer
API. The hook adds the `Wren (Mike): ` prefix itself and prints the block decision, so nothing Wren sends can change
its shape or drop the prefix.

- **The prefix's limit.** No web page can fake or drop `Wren (Mike):`. But it is only text in a Stop hook's reason,
  and any other Stop hook can print the same text: one a repo sets in its own `.claude/settings.json`, say. Claude
  can't tell those apart, so the CLAUDE.md rule (hooks/README.md) leaves out repos that have their own Stop hook.
- **The answer path now carries free text.** Before #45, a local program that sets its own Sec-Fetch-Site (so it looks
  like one of Wren's pages to the answer API) could only Allow or Deny a held Ask. Now it can also send a held
  session one line of free text, which Claude takes as Mike's words. That is still no more than such a program could
  already do as Mike, who can type into any session on this PC.

## Consequences

- As in ADR 0002, any program on this PC can post an Ask. That is no worse than what it could already do as Mike.
- A held Ask is one open request per waiting session, never more than one per PermissionRequest.
