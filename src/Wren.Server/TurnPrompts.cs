using System.Text.RegularExpressions;

namespace Wren.Server;

/// <summary>
/// Reads a UserPromptSubmit's prompt (#50): what Mike typed, once the desktop app's leading system-reminder blocks are set
/// aside, and whether the desktop app or another session started the turn instead: a quiet turn. For a card, the
/// wrapper tags the desktop app adds are taken off too (#52).
/// </summary>
public static partial class TurnPrompts
{
    private const string ReminderOpen = "<system-reminder";
    private const string ReminderClose = "</system-reminder>";
    private const string SessionMessage = "Another Claude session sent a message:";

    // The openings the desktop app starts a turn Mike didn't start with: a child's report, a subagent handing back, a
    // scheduled task's run, another session's message with no preamble, a background task finishing (#53). A message
    // from another session behind its preamble is matched apart, as it is two parts.
    private static readonly string[] QuietOpenings =
        ["<side-sessions-event>", "<agent-message from=", "<scheduled-task name=", "<cross-session-message ", "<cross-session-message>", "<task-notification>"];

    /// <summary>
    /// The prompt without its leading system-reminder blocks (each from its opening tag to its closing tag) and the
    /// whitespace around them. A reminder with no closing tag is left as it is. Null stays null.
    /// </summary>
    public static string? WithoutReminders(string? prompt)
    {
        if (prompt is null)
            return null;
        var rest = prompt.AsSpan().TrimStart();
        while (startsReminder(rest))
        {
            var close = rest.IndexOf(ReminderClose, StringComparison.Ordinal);
            if (close < 0)
                break;
            rest = rest[(close + ReminderClose.Length)..].TrimStart();
        }
        return rest.ToString();
    }

    /// <summary>
    /// The prompt as a card shows it (#52): every whole system-reminder block taken out wherever it is, and so is every
    /// whole block of what the desktop app adds beside Mike's words (#53: another session's message, a background task's
    /// notice, the artifact view he had open), and each pasted_content pair's tags taken off with the pasted text kept,
    /// then trimmed. Only those tags: any other text in angle brackets (<c>List&lt;string&gt;</c>, <c>&lt;T&gt;</c>), and a
    /// tag with no closing one, stays as typed. Null stays null.
    /// </summary>
    public static string? WithoutTags(string? prompt)
    {
        if (prompt is null)
            return null;
        var shown = ReminderBlock().Replace(prompt, "");
        shown = AppBlock().Replace(shown, "");
        shown = PastedBlock().Replace(shown, match => match.Groups["text"].Value);
        return shown.Trim();
    }

    // The opening tag alone or with attributes, never a longer tag name ("<system-reminders>"), to its closing tag.
    [GeneratedRegex(@"<system-reminder(?:\s[^<>]*)?>.*?</system-reminder>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ReminderBlock();

    // The blocks the desktop app adds, by the same rule as a reminder: the opening tag alone or with attributes, to its own close.
    [GeneratedRegex(@"<(?<tag>cross-session-message|task-notification|artifact-view-context)(?:\s[^<>]*)?>.*?</\k<tag>>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex AppBlock();

    // The close may repeat the opening's attributes (</pasted_content id="8716">), as the desktop app sometimes writes it.
    [GeneratedRegex(@"<pasted_content(?:\s[^<>]*)?>(?<text>.*?)</pasted_content(?:\s[^<>]*)?>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PastedBlock();

    /// <summary>
    /// A prompt as a title (#53): its first line, and of that its first sentence, up to a full stop, question or
    /// exclamation mark followed by a space. A stop inside a word ("v1.2") doesn't end it. Null or blank gives null.
    /// </summary>
    public static string? FirstSentence(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return null;
        var line = prompt.Trim().Split('\n', 2)[0].Trim();
        var end = SentenceEnd().Match(line);
        return end.Success ? line[..(end.Index + 1)] : line;
    }

    [GeneratedRegex(@"[.!?](?=\s)", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    /// <summary>
    /// Whether a prompt, already without its reminders, opens a quiet turn. Only its start counts, so Mike quoting a
    /// marker partway through his prompt still shows his turn.
    /// </summary>
    public static bool IsQuiet(string? prompt)
    {
        if (prompt is null)
            return false;
        if (QuietOpenings.Any(opening => prompt.StartsWith(opening, StringComparison.Ordinal)))
            return true;
        return prompt.StartsWith(SessionMessage, StringComparison.Ordinal)
            && prompt.AsSpan(SessionMessage.Length).TrimStart().StartsWith("<cross-session-message", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a prompt, already without its reminders, is another session's message (walk item 7): the tag bare, or
    /// behind its preamble. Only its start counts, as for <see cref="IsQuiet"/>.
    /// </summary>
    public static bool IsPeerMessage(string? prompt)
    {
        if (prompt is null)
            return false;
        var rest = prompt.StartsWith(SessionMessage, StringComparison.Ordinal) ? prompt.AsSpan(SessionMessage.Length).TrimStart() : prompt.AsSpan();
        return rest.StartsWith("<cross-session-message ", StringComparison.Ordinal) || rest.StartsWith("<cross-session-message>", StringComparison.Ordinal);
    }

    // The opening tag, alone or with attributes: never another tag that happens to start the same way.
    private static bool startsReminder(ReadOnlySpan<char> text) =>
        text.StartsWith(ReminderOpen, StringComparison.Ordinal) && text.Length > ReminderOpen.Length
        && (text[ReminderOpen.Length] == '>' || char.IsWhiteSpace(text[ReminderOpen.Length]));
}
