# 4. A session's feed is read from the end of its own transcript

Date: 2026-12-10. Status: accepted. Decided in the Ops session pop-up grill.

Clicking an Ops card opens its glance, showing what the session has been doing, including the sentences Claude writes
between tool calls ("Found the pattern…"). No hook event carries those sentences. They are only in the session's
transcript, a JSONL file that is Claude Code's own undocumented format. We decided that Wren reads the end of that
file on demand, read-only. It reads only the path the session's own hook events sent as `transcript_path`, never one a
page names, and it builds both the narration and the tool rows from it. Hook events stay the source for the board itself.

## Considered Options

- **Hook events only:** a documented format, but with no narration it covers only half of what Mike asked for, and it
  has nothing from before Wren started.
- **Hook events for tool rows, the transcript for narration only:** two sources that can disagree on order, for no gain
  once the transcript is being read anyway.

## Consequences

Claude Code can change the transcript's format in any update. When Wren can't read the file, or can't make sense of
its lines, the glance must say so plainly, like a broken Source, rather than quietly showing less. Each read goes back
only a bounded number of bytes, because one transcript can run to megabytes and a single line to hundreds of kilobytes.
