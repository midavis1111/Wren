using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>What kind of thing a session is waiting on Mike for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AskKind>))]
public enum AskKind
{
    /// <summary>Claude wants to run a tool: from PermissionRequest.</summary>
    [JsonStringEnumMemberName("permission")]
    Permission,
}

/// <summary>Where an Ask stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AskState>))]
public enum AskState
{
    /// <summary>Held by the hook, waiting on Mike.</summary>
    [JsonStringEnumMemberName("open")]
    Open,

    /// <summary>Mike answered it from Ops; the answer went to the hook.</summary>
    [JsonStringEnumMemberName("answered")]
    Answered,

    /// <summary>The session moved on (Mike answered in the session, or the hook went away): no decision.</summary>
    [JsonStringEnumMemberName("released")]
    Released,

    /// <summary>No answer within <see cref="SessionBoard.AskLimit"/>: no decision.</summary>
    [JsonStringEnumMemberName("timedOut")]
    TimedOut,

    /// <summary>No Wren page was open to show it, so it was never held: no decision.</summary>
    [JsonStringEnumMemberName("letGo")]
    LetGo,
}

/// <summary>A decision that goes back to the waiting hook. The hook turns it into Claude Code's own output.</summary>
public enum AskDecision
{
    /// <summary>Let this one tool call run.</summary>
    Allow,

    /// <summary>Don't run it; Claude is told Mike denied it from Wren.</summary>
    Deny,
}

/// <summary>One thing a session is waiting on Mike for, as pages get it on the board stream.</summary>
/// <param name="Id">Made by the server; what an answer names.</param>
/// <param name="SessionId">The session it holds.</param>
/// <param name="Branch">The session's branch; empty on a detached HEAD.</param>
/// <param name="Kind">What it is waiting for.</param>
/// <param name="Tool">The tool, on a permission ask.</param>
/// <param name="Text">The tool's command, file or address, else its whole input as JSON: never shortened.</param>
/// <param name="Buttons">The keys it can be answered with, in order.</param>
/// <param name="OpenedAt">When it was held, by the server's clock.</param>
/// <param name="State">Where it stands.</param>
public sealed record AskView(
    string Id, string SessionId, string Branch, AskKind Kind, string? Tool, string Text, IReadOnlyList<string> Buttons, DateTimeOffset OpenedAt, AskState State);

/// <summary>A held Ask, as the asks endpoint waits on it.</summary>
/// <param name="Id">The Ask's id.</param>
/// <param name="Decision">Completes with Mike's decision, or null when the Ask closes without one.</param>
public sealed record AskHold(string Id, Task<AskDecision?> Decision);

/// <summary>What became of an answer.</summary>
public enum AnswerOutcome
{
    /// <summary>It was the first answer, and went to the hook.</summary>
    Answered,

    /// <summary>No Ask with that id is held or remembered.</summary>
    Unknown,

    /// <summary>The Ask is no longer open.</summary>
    NotOpen,

    /// <summary>The key doesn't fit the Ask.</summary>
    BadKey,
}

/// <summary>The keys an Ask can be answered with, and what each one decides.</summary>
public static class AskKeys
{
    /// <summary>Allow, on a permission ask.</summary>
    public const string Allow = "allow";

    /// <summary>Deny, on a permission ask.</summary>
    public const string Deny = "deny";

    /// <summary>A permission ask's buttons, in order.</summary>
    public static IReadOnlyList<string> Permission { get; } = [Allow, Deny];

    /// <summary>The decision a key makes; false for a key Wren doesn't know. Keys are matched exactly.</summary>
    public static bool TryDecide(string? key, out AskDecision decision)
    {
        (var known, decision) = key switch
        {
            Allow => (true, AskDecision.Allow),
            Deny => (true, AskDecision.Deny),
            _ => (false, default),
        };
        return known;
    }

    /// <summary>The word the hook reads for a decision; null for none.</summary>
    public static string? Word(AskDecision? decision) => decision switch
    {
        AskDecision.Allow => Allow,
        AskDecision.Deny => Deny,
        _ => null,
    };

    // Built-in tools whose one field says all there is to decide on.
    private static readonly Dictionary<string, string> OneField = new(StringComparer.Ordinal) { ["Read"] = "file_path", ["WebFetch"] = "url" };

    // The shell tools: their input is a command plus flags, so the card shows the command as typed.
    private static readonly HashSet<string> Shells = new(StringComparer.Ordinal) { "Bash", "PowerShell" };

    // Shell fields that only describe the call; every other one (dangerouslyDisableSandbox, run_in_background) is shown.
    private static readonly HashSet<string> ShellQuiet = new(StringComparer.Ordinal) { "command", "description", "timeout" };

    // Indented, and readable as typed: no \u escapes for &, <, ' or non-ASCII. The page renders it as text, never HTML.
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// A permission ask's text, never shortened, keeping whatever decides the risk: a shell's (Bash or PowerShell)
    /// other fields but the description and timeout, one per line, then its command; Read's file and WebFetch's address alone; any other tool's whole
    /// input (an MCP tool's repo and branch, an edit's content).
    /// </summary>
    public static string TextOf(string? tool, JsonElement? input) => visible(rawTextOf(tool, input));

    // Invisible format characters (a right-to-left override, a zero-width space) would let the card read differently
    // from what runs or is written: each is shown as its code point instead.
    private static string visible(string text)
    {
        if (!text.EnumerateRunes().Any(isFormat))
            return text;
        var shown = new System.Text.StringBuilder(text.Length + 16);
        foreach (var rune in text.EnumerateRunes())
            shown.Append(isFormat(rune) ? $"[U+{rune.Value:X4}]" : rune.ToString());
        return shown.ToString();
    }

    private static bool isFormat(System.Text.Rune rune) => System.Text.Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format;

    private static string rawTextOf(string? tool, JsonElement? input)
    {
        if (input is not { } value)
            return "";
        if (value.ValueKind != JsonValueKind.Object)
            return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();

        if (tool is not null && Shells.Contains(tool) && value.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
        {
            // The flags go first, so a card folded to three lines still shows one that turns safety off.
            var flags = value.EnumerateObject().Where(field => !ShellQuiet.Contains(field.Name)).Select(field => $"# {field.Name}: {field.Value.GetRawText()}\n");
            return string.Concat(flags) + command.GetString();
        }
        if (tool is not null && OneField.TryGetValue(tool, out var name) && value.TryGetProperty(name, out var only)
            && only.ValueKind == JsonValueKind.String && value.EnumerateObject().Count() == 1)
            return only.GetString() ?? "";
        return JsonSerializer.Serialize(value, Indented);
    }
}
