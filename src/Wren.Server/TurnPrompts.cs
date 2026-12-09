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
    // scheduled task's run. A message from another session is matched apart, as it is two parts.
    private static readonly string[] QuietOpenings = ["<side-sessions-event>", "<agent-message from=", "<scheduled-task name="];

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
    /// The prompt as a card shows it (#52): every whole system-reminder block taken out wherever it is, and each
    /// pasted_content pair's tags taken off with the pasted text kept, then trimmed. Only those two tags: any other text
    /// in angle brackets (<c>List&lt;string&gt;</c>, <c>&lt;T&gt;</c>), and a tag with no closing one, stays as typed. Null stays null.
    /// </summary>
    public static string? WithoutTags(string? prompt)
    {
        if (prompt is null)
            return null;
        var shown = ReminderBlock().Replace(prompt, "");
        shown = PastedBlock().Replace(shown, match => match.Groups["text"].Value);
        return shown.Trim();
    }

    // The opening tag alone or with attributes, never a longer tag name ("<system-reminders>"), to its closing tag.
    [GeneratedRegex(@"<system-reminder(?:\s[^<>]*)?>.*?</system-reminder>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ReminderBlock();

    [GeneratedRegex(@"<pasted_content(?:\s[^<>]*)?>(?<text>.*?)</pasted_content>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PastedBlock();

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

    // The opening tag, alone or with attributes: never another tag that happens to start the same way.
    private static bool startsReminder(ReadOnlySpan<char> text) =>
        text.StartsWith(ReminderOpen, StringComparison.Ordinal) && text.Length > ReminderOpen.Length
        && (text[ReminderOpen.Length] == '>' || char.IsWhiteSpace(text[ReminderOpen.Length]));
}
