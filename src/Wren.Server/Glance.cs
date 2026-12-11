using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>Whether a session's transcript could be read for its glance (#70).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GlanceStatus>))]
public enum GlanceStatus
{
    /// <summary>The current turn was read; its items may still be empty for a turn that has only just begun.</summary>
    [JsonStringEnumMemberName("ok")]
    Ok,

    /// <summary>
    /// The transcript couldn't be read: no path from the session's own hook events, a path outside the projects folder
    /// or not a <c>.jsonl</c>, a missing or locked file, or nothing in it Wren understands. Never shown as an empty turn.
    /// </summary>
    [JsonStringEnumMemberName("unreadable")]
    Unreadable,
}

/// <summary>What one row of the glance's feed is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GlanceItemKind>))]
public enum GlanceItemKind
{
    /// <summary>The prompt that opened the turn: Mike's words, or a message from another session.</summary>
    [JsonStringEnumMemberName("prompt")]
    Prompt,

    /// <summary>What Claude said between tool calls.</summary>
    [JsonStringEnumMemberName("narration")]
    Narration,

    /// <summary>One tool call, by its label. Its result is never read.</summary>
    [JsonStringEnumMemberName("tool")]
    Tool,

    /// <summary>What Claude finished the turn with, once the turn has ended.</summary>
    [JsonStringEnumMemberName("reply")]
    Reply,
}

/// <summary>One row of the glance's feed, in turn order.</summary>
/// <param name="Kind">What the row is.</param>
/// <param name="Text">
/// A prompt's words as a card shows them (reminders and the desktop app's tags taken off), a narration's or reply's
/// text; null on a tool row, and on a quiet prompt, which is never shown raw.
/// </param>
/// <param name="Quiet">A prompt that came from another session, a background task or the desktop app, not from Mike.</param>
/// <param name="Tool">A tool row's tool, as Claude Code names it: Bash, Read, Grep, mcp__...</param>
/// <param name="Label">
/// A tool row's label: a command's description, else its first line; a file's path relative to the session's folder; a
/// search's pattern; a page's address; a subagent's description. Null when the tool has none of these.
/// </param>
/// <param name="At">When the transcript line the row came from was written; null when it says no time (#72).</param>
/// <param name="Done">A tool row whose result is in: false while the tool still runs (#72, #75). False on other rows.</param>
public sealed record GlanceItem(
    GlanceItemKind Kind,
    string? Text = null,
    bool Quiet = false,
    string? Tool = null,
    string? Label = null,
    DateTimeOffset? At = null,
    bool Done = false);

/// <summary>A session's glance feed: its current turn, read from the end of its own transcript (ADR 0004).</summary>
/// <param name="Status">Whether the transcript could be read.</param>
/// <param name="Items">The current turn's rows, oldest first: at most <c>100</c>; none when unreadable.</param>
/// <param name="EarlierCut">The turn has earlier rows than these that weren't read: past 100 rows, or past the byte bound.</param>
/// <param name="UsualSeconds">
/// How long the tool still running usually takes (#72): the median of the same command's earlier runs in the transcript
/// (the tool and a command's first two words). Null when no tool is running, and with fewer than 3 earlier runs (D1): no
/// "usually" is shown then, and stuck rests on <paramref name="QuietSeconds"/> alone.
/// </param>
/// <param name="QuietSeconds">
/// How long with no new rows, while a tool runs (and is past its usual time, when it has one), before the glance shows
/// it stuck: 10 minutes by default (<see cref="GlanceOptions"/>).
/// </param>
/// <param name="Opening">
/// The prompt that opened the turn, for the glance's header (walk item 11): found even when the turn's rows were cut
/// past 100; null when the turn began before the byte bound, and when unreadable.
/// </param>
public sealed record GlanceView(
    GlanceStatus Status,
    IReadOnlyList<GlanceItem> Items,
    bool EarlierCut,
    int? UsualSeconds = null,
    int QuietSeconds = 0,
    GlanceItem? Opening = null);
