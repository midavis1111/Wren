using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Wren.Server;

/// <summary>What kind of thing a session is waiting on Mike for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AskKind>))]
public enum AskKind
{
    /// <summary>Claude wants to run a tool: from PermissionRequest.</summary>
    [JsonStringEnumMemberName("permission")]
    Permission,

    /// <summary>Claude ended its turn on a question: from Stop (#45).</summary>
    [JsonStringEnumMemberName("question")]
    Question,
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

    /// <summary>
    /// No answer within its limit (<see cref="SessionBoard.LimitOf"/>): no decision. A question's card stays, with no
    /// buttons, until its session's next event.
    /// </summary>
    [JsonStringEnumMemberName("timedOut")]
    TimedOut,

    /// <summary>No Wren page was open to show it, so it was never held: no decision.</summary>
    [JsonStringEnumMemberName("letGo")]
    LetGo,
}

/// <summary>One thing a session is waiting on Mike for, as pages get it on the board stream.</summary>
/// <param name="Id">Made by the server; what an answer names.</param>
/// <param name="SessionId">The session it holds.</param>
/// <param name="Branch">The session's branch; empty on a detached HEAD.</param>
/// <param name="Kind">What it is waiting for.</param>
/// <param name="Tool">The tool, on a permission ask; null on a question.</param>
/// <param name="Text">
/// A permission ask's command, file or address, else its whole input as JSON: never shortened. A question's last
/// paragraph (with the one before it, when the last is one line), newlines kept, or its next-step box ask on one line (<see cref="AskKeys.QuestionOf"/>).
/// </param>
/// <param name="Buttons">The keys it can be answered with, in order.</param>
/// <param name="OpenedAt">When it was held, by the server's clock.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Prompt">The start of the session's last prompt (<see cref="AskKeys.PromptOf"/>); null when none was seen.</param>
/// <param name="Message">
/// A question's whole last message, for the open card (#46): trimmed, newlines kept; past
/// <see cref="SessionBoard.TextLimit"/>, its last that many characters after "…", so the question stays on it. Null on a permission ask, and on a question caught from the next-step box with
/// no "?" message.
/// </param>
/// <param name="Options">
/// An AskUserQuestion's first question's option labels, in order, shown as text (#52); null on any other ask.
/// </param>
/// <param name="More">An AskUserQuestion's other questions, in words ("+1 more question"); null when it has one, and on any other ask.</param>
public sealed record AskView(
    string Id, string SessionId, string Branch, AskKind Kind, string? Tool, string Text, IReadOnlyList<string> Buttons, DateTimeOffset OpenedAt, AskState State, string? Prompt,
    string? Message = null, IReadOnlyList<string>? Options = null, string? More = null);

/// <summary>What an AskUserQuestion's card shows (#52): its first question, its options' labels, and how many more there are.</summary>
/// <param name="Text">The first question's header and question, a line break between; or <see cref="AskKeys.NoQuestion"/>.</param>
/// <param name="Options">The first question's option labels, in order; empty with none.</param>
/// <param name="More">"+N more question(s)"; null with one question.</param>
public sealed record UserQuestion(string Text, IReadOnlyList<string> Options, string? More);

/// <summary>A held Ask, as the asks endpoint waits on it.</summary>
/// <param name="Id">The Ask's id.</param>
/// <param name="Answer">
/// Completes with what goes back to the hook: a permission ask's allow or deny, a question's sentence or Mike's reply;
/// or null when the Ask closes without an answer.
/// </param>
/// <param name="Limit">How long it is held before it times out.</param>
public sealed record AskHold(string Id, Task<string?> Answer, TimeSpan Limit);

/// <summary>What became of an answer.</summary>
public enum AnswerOutcome
{
    /// <summary>It was the first answer, and went to the hook.</summary>
    Answered,

    /// <summary>No Ask with that id is held or remembered.</summary>
    Unknown,

    /// <summary>The Ask is no longer open.</summary>
    NotOpen,

    /// <summary>The key isn't one of the Ask's buttons, or a reply was sent to an Ask that takes none.</summary>
    BadAnswer,
}

/// <summary>The keys an Ask can be answered with, and what each one sends back to the hook.</summary>
public static partial class AskKeys
{
    /// <summary>Allow, on a permission ask.</summary>
    public const string Allow = "allow";

    /// <summary>Deny, on a permission ask.</summary>
    public const string Deny = "deny";

    /// <summary>Commit it, on a question about committing.</summary>
    public const string Commit = "commit";

    /// <summary>Merge, on a question about merging.</summary>
    public const string Merge = "merge";

    /// <summary>Push, on a question about pushing.</summary>
    public const string Push = "push";

    /// <summary>Yes, on any other question.</summary>
    public const string Yes = "yes";

    /// <summary>Not yet, on every question but one about committing.</summary>
    public const string NotYet = "notYet";

    /// <summary>The longest reply Mike can type on a card, after trimming.</summary>
    public const int ReplyLimit = 500;

    /// <summary>A permission ask's buttons, in order.</summary>
    public static IReadOnlyList<string> Permission { get; } = [Allow, Deny];

    /// <summary>The tool Claude asks Mike a question with. Its ask is answered in the session, never from Ops (#52).</summary>
    public const string UserQuestionTool = "AskUserQuestion";

    /// <summary>An AskUserQuestion's text when its input has no question Wren can read.</summary>
    public const string NoQuestion = "Claude has a question";

    /// <summary>
    /// An AskUserQuestion's card (#52): its first question's header and question, its options' labels, and how many other
    /// questions it asks; never its input as JSON. Input with no readable first question gets <see cref="NoQuestion"/>
    /// alone. Invisible format characters are shown as code points, as on any other ask.
    /// </summary>
    public static UserQuestion UserQuestionOf(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty("questions", out var questions)
            || questions.ValueKind != JsonValueKind.Array || questions.GetArrayLength() == 0)
            return new UserQuestion(NoQuestion, [], null);
        var first = questions[0];
        var question = stringField(first, "question");
        if (question is null)
            return new UserQuestion(NoQuestion, [], null);
        var header = stringField(first, "header");
        var options = first.ValueKind == JsonValueKind.Object && first.TryGetProperty("options", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(option => stringField(option, "label")).OfType<string>().Select(visible).ToList()
            : [];
        var others = questions.GetArrayLength() - 1;
        var more = others == 0 ? null : $"+{others} more {(others == 1 ? "question" : "questions")}";
        return new UserQuestion(visible(header is null ? question : header + "\n" + question), options, more);
    }

    // A field's text, trimmed; null when it isn't a string with something in it.
    private static string? stringField(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString()!.Trim() : null;

    // What each question key tells Claude. The hook puts "Wren (Mike): " in front; nothing a page sends can change these.
    private static readonly Dictionary<string, string> Sentences = new(StringComparer.Ordinal)
    {
        [Commit] = "Yes, commit it.",
        [Merge] = "Yes, merge it.",
        [Push] = "Yes, push it.",
        [Yes] = "Yes.",
        [NotYet] = "Not yet.",
    };

    /// <summary>Whether Wren knows the key, on any kind of Ask. Keys are matched exactly.</summary>
    public static bool Known(string? key) => key is Allow or Deny || (key is not null && Sentences.ContainsKey(key));

    /// <summary>What a key sends back to the hook: a permission ask's allow or deny, a question key's fixed sentence.</summary>
    public static string AnswerOf(AskKind kind, string key) => kind == AskKind.Question ? Sentences[key] : key;

    /// <summary>
    /// A question's buttons, read from its final sentence alone (the text after the last ".", "!" or "?" followed by
    /// white space, before the closing "?"), so a line saying what was done ("Committed as abc123.") never picks them. Only the plain verbs
    /// count, each a whole word in any case: commit gives Commit it alone, merge Merge / Not yet, push Push / Not yet.
    /// A sentence naming none of them, or more than one ("Commit and push?"), gets Yes / Not yet. Other forms
    /// ("committed", "commits", "pushing") and words that only contain one ("recommit", "pushover") don't count.
    /// </summary>
    public static IReadOnlyList<string> ButtonsFor(string question)
    {
        var sentence = finalSentence(question);
        var verbs = PlainVerb().Matches(sentence).Select(match => match.Value.ToLowerInvariant()).Distinct().ToList();
        return verbs.Count != 1 ? [Yes, NotYet]
            : verbs[0] == Commit ? [Commit]
            : verbs[0] == Merge ? [Merge, NotYet]
            : [Push, NotYet];
    }

    // The text after the last sentence end before the question's own closing mark. A sentence ends at a ".", "!" or "?"
    // with white space after it, so the dot in a file name ("OpsEdge.tsx") or a version ("v1.2") doesn't end one.
    private static string finalSentence(string question)
    {
        var body = question.TrimEnd().TrimEnd('?', '.', '!');
        return SentenceEnd().Matches(body).LastOrDefault() is { } end ? body[(end.Index + end.Length)..] : body;
    }

    [GeneratedRegex(@"[.!?]\s")]
    private static partial System.Text.RegularExpressions.Regex SentenceEnd();

    /// <summary>
    /// Mike's reply as it goes to Claude: trimmed, one line of 1 to <see cref="ReplyLimit"/> characters. Null when it
    /// isn't: empty, too long, or holding a line break or any other control character.
    /// </summary>
    public static string? ReplyOf(string reply)
    {
        var trimmed = reply.Trim();
        if (trimmed.Length is 0 or > ReplyLimit)
            return null;
        return trimmed.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029') ? null : trimmed;
    }

    /// <summary>
    /// The question a Stop ends on, for its card, with its buttons. When Claude's last message, trimmed, ends in "?",
    /// the card shows its last paragraph (after its last blank line), newlines kept, so what Claude said just before the
    /// question is on it; when that paragraph is one line, the paragraph before it too, a blank line between. Otherwise
    /// the ask Claude put in the desktop app's next-step box this turn, on one line. Null when it ends on neither. The
    /// text is clipped to its last <see cref="SessionBoard.TextLimit"/> characters after "…", so the question stays on it, and invisible format characters are shown as code
    /// points, as on a permission ask; the buttons are read from the last paragraph's final sentence alone
    /// (<see cref="ButtonsFor"/>) before either. The whole message goes with it, for the open card, clipped at its front
    /// (keeping the question) and shown the same way; none when the question came from the next-step box.
    /// </summary>
    public static (string Text, IReadOnlyList<string> Buttons, string? Message)? QuestionOf(string? lastMessage, string? wrapUpAsk)
    {
        var trimmed = lastMessage?.Trim().ReplaceLineEndings("\n");
        string? question;
        string? message = null;
        IReadOnlyList<string> buttons;
        if (!string.IsNullOrEmpty(trimmed) && trimmed.EndsWith('?'))
        {
            var paragraphs = BlankLine().Split(trimmed).Select(paragraph => paragraph.Trim()).Where(paragraph => paragraph.Length > 0).ToList();
            var last = paragraphs[^1];
            buttons = ButtonsFor(last);
            question = !last.Contains('\n') && paragraphs.Count > 1 ? paragraphs[^2] + "\n\n" + last : last;
            message = visible(clipFront(trimmed));
        }
        else
        {
            question = string.IsNullOrWhiteSpace(wrapUpAsk) ? null : Whitespace().Replace(wrapUpAsk.Trim(), " ");
            if (question is null)
                return null;
            buttons = ButtonsFor(question);
        }
        return (visible(clipFront(question)), buttons, message);
    }

    // Text past the limit keeps its end, where the question its buttons were read from is, after "…".
    private static string clipFront(string text) =>
        text.Length > SessionBoard.TextLimit ? string.Concat("…", text.AsSpan(text.Length - SessionBoard.TextLimit)) : text;

    /// <summary>
    /// The start of a session's last prompt for a card, so two cards on one branch can be told apart: on one line,
    /// clipped to <see cref="PromptLimit"/> characters, format characters shown. Null when there is none.
    /// </summary>
    public static string? PromptOf(string? lastPrompt)
    {
        if (string.IsNullOrWhiteSpace(lastPrompt))
            return null;
        var line = Whitespace().Replace(lastPrompt.Trim(), " ");
        if (line.Length > PromptLimit)
            line = string.Concat(line.AsSpan(0, PromptLimit), "…");
        return visible(line);
    }

    /// <summary>The longest start of a prompt an Ask carries.</summary>
    public const int PromptLimit = 120;

    [GeneratedRegex(@"\b(?:commit|merge|push)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex PlainVerb();

    // A blank line: a line break, then only spaces or tabs, then another.
    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)*")]
    private static partial System.Text.RegularExpressions.Regex BlankLine();

    [GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Whitespace();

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
