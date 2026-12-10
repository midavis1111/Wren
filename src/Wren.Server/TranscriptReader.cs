using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Wren.Server;

/// <summary>Where Claude Code keeps its transcripts, from config <c>Wren:Ops:ProjectsFolder</c> (#70).</summary>
/// <param name="ProjectsFolder">
/// The only folder a glance reads a transcript from, with environment variables expanded; the user's
/// <c>%USERPROFILE%\.claude\projects</c> by default.
/// </param>
public sealed record GlanceOptions(string ProjectsFolder)
{
    /// <summary>Reads <c>Wren:Ops:ProjectsFolder</c>, filling in the default.</summary>
    public static GlanceOptions From(IConfiguration configuration)
    {
        var folder = configuration.GetValue<string?>("Wren:Ops:ProjectsFolder");
        return new GlanceOptions(string.IsNullOrWhiteSpace(folder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects")
            : Environment.ExpandEnvironmentVariables(folder));
    }
}

/// <summary>
/// Reads a session's current turn from the end of its own transcript (ADR 0004): Claude Code's JSONL, read-only and
/// backward, within <see cref="WindowBytes"/>. Only a full path to a <c>.jsonl</c> inside the projects folder is opened.
/// Tool results are never read into the feed.
/// </summary>
public sealed partial class TranscriptReader(GlanceOptions options)
{
    /// <summary>How much is read at a time, from the end back.</summary>
    public const int ChunkBytes = 64 * 1024;

    /// <summary>How far back from the end a read goes: a turn that started further back comes back cut.</summary>
    public const int WindowBytes = 4 * 1024 * 1024;

    /// <summary>The longest line read; a longer one (a big tool result, say) is skipped without being decoded.</summary>
    public const int LineLimit = 512 * 1024;

    /// <summary>The most rows a glance returns: the turn's newest.</summary>
    public const int ItemLimit = 100;

    /// <summary>How long a tool row's label may be, with its "…".</summary>
    public const int LabelLimit = 200;

    /// <summary>How long a prompt, narration or reply may be, with its "…".</summary>
    public const int TextLimit = 4000;

    private static readonly GlanceView Unreadable = new(GlanceStatus.Unreadable, [], false);

    /// <summary>
    /// The current turn in the transcript at <paramref name="path"/>, the path the session's own hook events sent;
    /// <paramref name="folder"/> is the session's folder, for file labels on lines that don't carry their own. Unreadable
    /// for a path Wren may not read (the file is never opened), a missing or locked file, or one with no line Wren understands.
    /// </summary>
    public GlanceView Read(string? path, string? folder)
    {
        if (allowedPath(path) is not { } full)
            return Unreadable;
        try
        {
            // Claude Code is appending to it, and may move or delete it.
            using var handle = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return readTurn(new BackwardLines(handle), folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Unreadable;
        }
    }

    // The full path when it is a .jsonl inside the projects folder, after resolving any "..": null for anything else.
    private string? allowedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        string full, root;
        try
        {
            full = Path.GetFullPath(path);
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.ProjectsFolder)) + Path.DirectorySeparatorChar;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) && full.StartsWith(root, comparison) ? full : null;
    }

    // Walks the lines newest first, gathering rows until the turn's opening prompt, the row limit or the window's start.
    private static GlanceView readTurn(BackwardLines lines, string? folder)
    {
        var items = new List<GlanceItem>(); // newest first
        bool? finished = null;
        var replyTaken = false;
        var pendingQuiet = false;
        var understood = false;
        var opened = false;
        var cut = false;
        var stopped = false;

        foreach (var bytes in lines.Read())
        {
            if (bytes is null || entryOf(bytes, folder) is not { } entry)
                continue;
            understood = true;
            if (entry.Kind == EntryKind.Ignored)
                continue;

            // A quiet prompt opens the turn only when what came just before it ended the last one: a finished reply, or
            // Mike interrupting the turn.
            if (pendingQuiet)
            {
                pendingQuiet = false;
                if ((entry.Kind == EntryKind.Assistant && entry.EndTurn) || entry.Kind == EntryKind.Interrupt)
                {
                    opened = add(items, new GlanceItem(GlanceItemKind.Prompt, Quiet: true), ref cut);
                    stopped = true;
                    break;
                }
            }

            switch (entry.Kind)
            {
                case EntryKind.Assistant:
                    finished ??= entry.EndTurn;
                    // A line's blocks, newest first: the newest text of a finished turn is its reply.
                    foreach (var block in Enumerable.Reverse(entry.Blocks))
                    {
                        var item = block;
                        if (block.Kind == GlanceItemKind.Narration)
                        {
                            if (finished == true && !replyTaken)
                                item = block with { Kind = GlanceItemKind.Reply };
                            replyTaken = true;
                        }
                        if (!add(items, item, ref cut))
                            break;
                    }
                    break;
                case EntryKind.Prompt when entry.Quiet:
                    pendingQuiet = true;
                    break;
                case EntryKind.Prompt:
                    opened = add(items, new GlanceItem(GlanceItemKind.Prompt, entry.Text), ref cut);
                    stopped = true;
                    break;
            }
            if (stopped || cut)
                break;
        }

        if (!understood)
            return Unreadable;
        if (!stopped && !cut)
        {
            // Read to the window's start: a quiet prompt with nothing before it in the file opens the turn.
            if (pendingQuiet && lines.ReachedStart)
                opened = add(items, new GlanceItem(GlanceItemKind.Prompt, Quiet: true), ref cut);
            if (!opened && !lines.ReachedStart)
                cut = true;
        }
        items.Reverse();
        return new GlanceView(GlanceStatus.Ok, items, cut);
    }

    // Adds a row unless the limit is reached, which marks earlier rows cut.
    private static bool add(List<GlanceItem> items, GlanceItem item, ref bool cut)
    {
        if (items.Count >= ItemLimit)
        {
            cut = true;
            return false;
        }
        items.Add(item);
        return true;
    }

    private enum EntryKind
    {
        // A user or assistant line the feed doesn't show: a meta line, a subagent's line, a prompt of no words.
        Ignored,

        // Tool results: never read, but one just before a quiet prompt says that prompt came mid-turn.
        ToolResult,

        // "[Request interrupted by user]": the end of a turn, never a prompt.
        Interrupt,
        Assistant,
        Prompt,
    }

    // One transcript line Wren understands: an assistant line's rows in order, or a prompt.
    private sealed record Entry(EntryKind Kind, IReadOnlyList<GlanceItem> Blocks, bool EndTurn = false, string? Text = null, bool Quiet = false);

    private static readonly Entry IgnoredEntry = new(EntryKind.Ignored, []);
    private static readonly Entry ToolResultEntry = new(EntryKind.ToolResult, []);
    private static readonly Entry InterruptEntry = new(EntryKind.Interrupt, []);

    // What Claude Code writes as a plain user line that isn't anything Mike typed: a local command's output and caveat, a
    // ! command's input and output. Their text is output, so it is never read into the feed.
    private static readonly string[] OutputOpenings =
        ["<local-command-stdout", "<local-command-stderr", "<local-command-caveat", "<bash-input", "<bash-stdout", "<bash-stderr"];

    private const string InterruptMarker = "[Request interrupted by user";

    // A line as an entry; null when it isn't JSON or isn't a user or assistant line.
    private static Entry? entryOf(byte[] bytes, string? boardFolder)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var type = stringOf(root, "type");
            if (type is not ("user" or "assistant"))
                return null;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                return null;
            if (root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)
                return IgnoredEntry;
            var folder = stringOf(root, "cwd") is { Length: > 0 } cwd ? cwd : boardFolder;
            return type == "assistant" ? assistantOf(message, folder) : userOf(root, message);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not JSON, or a string Wren can't decode (a lone surrogate escape, from text cut mid-emoji): skipped.
            return null;
        }
    }

    private static Entry assistantOf(JsonElement message, string? folder)
    {
        var blocks = new List<GlanceItem>();
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray().Where(block => block.ValueKind == JsonValueKind.Object))
            {
                switch (stringOf(block, "type"))
                {
                    case "text" when clip(stringOf(block, "text"), TextLimit) is { } text:
                        blocks.Add(new GlanceItem(GlanceItemKind.Narration, text));
                        break;
                    case "tool_use" when stringOf(block, "name") is { Length: > 0 } name:
                        var input = block.TryGetProperty("input", out var value) ? value : default;
                        blocks.Add(new GlanceItem(GlanceItemKind.Tool, Tool: name, Label: labelOf(name, input, folder)));
                        break;
                }
            }
        }
        return new Entry(EntryKind.Assistant, blocks, EndTurn: stringOf(message, "stop_reason") == "end_turn");
    }

    // A user line: a tool result is never read, nor is a meta line unless it is a quiet turn's opening (another
    // session's message arrives as one). Anything else is a prompt.
    private static Entry userOf(JsonElement root, JsonElement message)
    {
        // A compaction's summary is Claude Code's, not Mike's.
        if (!message.TryGetProperty("content", out var content)
            || (root.TryGetProperty("isCompactSummary", out var compact) && compact.ValueKind == JsonValueKind.True))
            return IgnoredEntry;
        string raw;
        var image = false;
        if (content.ValueKind == JsonValueKind.String)
            raw = content.GetString() ?? "";
        else if (content.ValueKind == JsonValueKind.Array)
        {
            var blocks = content.EnumerateArray().Where(block => block.ValueKind == JsonValueKind.Object).ToList();
            if (blocks.Any(block => stringOf(block, "type") == "tool_result"))
                return ToolResultEntry;
            raw = string.Join("\n", blocks.Where(block => stringOf(block, "type") == "text").Select(block => stringOf(block, "text") ?? ""));
            image = blocks.Any(block => stringOf(block, "type") == "image");
        }
        else
            return IgnoredEntry;

        var text = TurnPrompts.WithoutReminders(raw) ?? "";
        if (OutputOpenings.Any(opening => text.StartsWith(opening, StringComparison.Ordinal)))
            return IgnoredEntry;
        if (text.StartsWith(InterruptMarker, StringComparison.Ordinal))
            return InterruptEntry;
        if (TurnPrompts.IsQuiet(text))
            return new Entry(EntryKind.Prompt, [], Quiet: true);
        if (root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True)
            return IgnoredEntry;
        var shown = commandOf(text) ?? TurnPrompts.WithoutTags(text);
        if (clip(shown, TextLimit) is { } words)
            return new Entry(EntryKind.Prompt, [], Text: words);
        // Reminders alone are the desktop app's, not a prompt; an image alone is still Mike's.
        return image ? new Entry(EntryKind.Prompt, [], Text: "[image]") : IgnoredEntry;
    }

    // A slash command as Claude Code records it, as "/name args"; null for any other prompt.
    private static string? commandOf(string text)
    {
        if (!CommandPrompt().IsMatch(text) || CommandName().Match(text) is not { Success: true } name)
            return null;
        var command = name.Groups["v"].Value.Trim();
        if (!command.StartsWith('/'))
            command = "/" + command;
        var args = CommandArgs().Match(text) is { Success: true } found ? found.Groups["v"].Value.Trim() : "";
        return args.Length == 0 ? command : $"{command} {args}";
    }

    // Only the command tags, in any order, with only whitespace between them.
    [GeneratedRegex(@"^\s*(?:<command-(?:name|message|args)>.*?</command-(?:name|message|args)>\s*)+$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommandPrompt();

    [GeneratedRegex(@"<command-name>(?<v>.*?)</command-name>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommandName();

    [GeneratedRegex(@"<command-args>(?<v>.*?)</command-args>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommandArgs();

    // A tool row's label: a command's description, else its first line; a file relative to the session's folder; a
    // search's pattern or query; a page's address; a subagent's description. Null for any other tool.
    private static string? labelOf(string name, JsonElement input, string? folder)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return null;
        string? field(string key) => stringOf(input, key) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
        var label = name switch
        {
            "Bash" or "PowerShell" => field("description") ?? field("command")?.Trim().Split('\n', 2)[0].Trim(),
            "Read" or "Edit" or "Write" or "MultiEdit" or "NotebookEdit" => (field("file_path") ?? field("notebook_path")) is { } file ? SessionBoard.RelativeFile(file, folder) : null,
            "Grep" or "Glob" => field("pattern"),
            "WebFetch" => field("url"),
            "WebSearch" => field("query"),
            "Agent" or "Task" => field("description"),
            _ when name.EndsWith("__navigate", StringComparison.Ordinal) || name.EndsWith("preview_start", StringComparison.Ordinal) => field("url"),
            _ => null,
        };
        return clip(label, LabelLimit);
    }

    private static string? stringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? clip(string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        return trimmed.Length <= limit ? trimmed : string.Concat(trimmed.AsSpan(0, limit - 1), "…");
    }

    /// <summary>
    /// A file's lines, newest first, within the last <see cref="WindowBytes"/>: each as its bytes, or null for one over
    /// <see cref="LineLimit"/>, which is skipped without being kept. The line the window starts partway through is dropped.
    /// </summary>
    private sealed class BackwardLines(SafeFileHandle handle)
    {
        /// <summary>The read went back to the file's start, so the oldest line given was whole; set once every line is given.</summary>
        public bool ReachedStart { get; private set; }

        public IEnumerable<byte[]?> Read()
        {
            var end = RandomAccess.GetLength(handle);
            var windowStart = Math.Max(0, end - WindowBytes);
            var buffer = new byte[ChunkBytes];
            // The line being gathered, its pieces newest first, unless it has grown past the limit.
            var pieces = new List<byte[]>();
            long length = 0;
            var oversized = false;
            var position = end;

            while (position > windowStart)
            {
                var size = (int)Math.Min(ChunkBytes, position - windowStart);
                position -= size;
                fill(buffer.AsSpan(0, size), position);

                var segmentEnd = size;
                for (var index = size - 1; index >= 0; index--)
                {
                    if (buffer[index] != (byte)'\n')
                        continue;
                    gather(buffer.AsSpan((index + 1)..segmentEnd));
                    if (oversized || length > 0)
                        yield return oversized ? null : assemble();
                    pieces.Clear();
                    length = 0;
                    oversized = false;
                    segmentEnd = index;
                }
                gather(buffer.AsSpan(0, segmentEnd));
            }

            // What is left is the file's first line, whole, or the end of one that began before the window: dropped.
            if (windowStart == 0)
            {
                if (oversized || length > 0)
                    yield return oversized ? null : assemble();
                ReachedStart = true;
            }

            void gather(ReadOnlySpan<byte> piece)
            {
                if (piece.IsEmpty || oversized)
                    return;
                if (length + piece.Length > LineLimit)
                {
                    oversized = true;
                    pieces.Clear();
                    return;
                }
                pieces.Add(piece.ToArray());
                length += piece.Length;
            }

            byte[] assemble()
            {
                var line = new byte[length];
                var offset = 0;
                for (var index = pieces.Count - 1; index >= 0; index--)
                {
                    pieces[index].CopyTo(line, offset);
                    offset += pieces[index].Length;
                }
                return line;
            }
        }

        private void fill(Span<byte> chunk, long offset)
        {
            var read = 0;
            while (read < chunk.Length)
            {
                var got = RandomAccess.Read(handle, chunk[read..], offset + read);
                if (got == 0)
                    throw new IOException("The transcript got shorter while it was read.");
                read += got;
            }
        }
    }
}
