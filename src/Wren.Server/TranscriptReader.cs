using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Wren.Server;

/// <summary>Where Claude Code keeps its transcripts, from config <c>Wren:Ops:ProjectsFolder</c> (#70).</summary>
/// <param name="ProjectsFolder">
/// The only folder a glance reads a transcript from, with environment variables expanded; the user's
/// <c>%USERPROFILE%\.claude\projects</c> by default.
/// </param>
/// <param name="QuietSeconds">
/// How long with no new rows, while a tool runs (and is past its usual time, when it has one), before a glance shows the
/// session stuck (#72, D1). 10 minutes by default; <c>Wren:Ops:GlanceQuietMinutes</c> sets it in minutes, and
/// <c>Wren:Ops:GlanceQuietSeconds</c>, for a walk host that can't wait minutes, in seconds, winning over both.
/// </param>
public sealed record GlanceOptions(string ProjectsFolder, int QuietSeconds = GlanceOptions.DefaultQuietSeconds)
{
    /// <summary>The quiet time when neither setting is a positive number: 10 minutes.</summary>
    public const int DefaultQuietSeconds = 10 * 60;

    /// <summary>
    /// Reads <c>Wren:Ops:ProjectsFolder</c>, <c>Wren:Ops:GlanceQuietSeconds</c> and <c>Wren:Ops:GlanceQuietMinutes</c>,
    /// filling in the defaults.
    /// </summary>
    public static GlanceOptions From(IConfiguration configuration)
    {
        var folder = configuration.GetValue<string?>("Wren:Ops:ProjectsFolder");
        var seconds = configuration.GetValue<int?>("Wren:Ops:GlanceQuietSeconds");
        var minutes = configuration.GetValue<int?>("Wren:Ops:GlanceQuietMinutes");
        return new GlanceOptions(
            string.IsNullOrWhiteSpace(folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects")
                : Environment.ExpandEnvironmentVariables(folder),
            seconds is > 0 ? seconds.Value : minutes is > 0 ? minutes.Value * 60 : DefaultQuietSeconds);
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

    /// <summary>
    /// The earlier runs of a command needed before their median is its usual time; with fewer it has none (D1), and stuck
    /// rests on the quiet time alone.
    /// </summary>
    public const int UsualRunsNeeded = 3;

    // The most earlier runs timed: enough for a steady median, and the read stops looking once it has them.
    private const int UsualRunsLimit = 15;

    private GlanceView Unreadable => new(GlanceStatus.Unreadable, [], false, QuietSeconds: options.QuietSeconds);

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
            return readTurn(new BackwardLines(handle), folder) is { } view ? view with { QuietSeconds = options.QuietSeconds } : Unreadable;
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

    // Walks the lines newest first, gathering rows until the turn's opening prompt, the row limit or the window's start;
    // null when no line in the window is one Wren understands. While a tool is running, the walk carries on past the
    // turn's start to time that command's earlier runs, gathering no more rows; past the row limit it carries on to find
    // the turn's opening prompt, for the glance's header (walk item 11).
    private static GlanceView? readTurn(BackwardLines lines, string? folder)
    {
        var items = new List<GlanceItem>(); // newest first
        bool? finished = null;
        var replyTaken = false;
        var pendingQuiet = false;
        var understood = false;
        var opened = false;
        var cut = false;
        var stopped = false;
        var timing = new RunTiming();
        DateTimeOffset? pendingQuietAt = null;
        var interrupted = false;
        GlanceItem? opening = null;

        using var walk = lines.Read().GetEnumerator();
        while (walk.MoveNext())
        {
            if (walk.Current is not { } bytes || entryOf(bytes, folder) is not { } entry)
                continue;
            understood = true;
            if (entry.Kind == EntryKind.Ignored)
                continue;
            if (entry.Kind == EntryKind.Interrupt && finished is null)
                interrupted = true;
            timing.See(entry, finished != true && !interrupted);

            // A quiet prompt opens the turn only when what came just before it ended the last one: a finished reply, or
            // Mike interrupting the turn.
            if (pendingQuiet)
            {
                pendingQuiet = false;
                if ((entry.Kind == EntryKind.Assistant && entry.EndTurn) || entry.Kind == EntryKind.Interrupt)
                {
                    opening = new GlanceItem(GlanceItemKind.Prompt, Quiet: true, At: pendingQuietAt);
                    opened = add(items, opening, ref cut);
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
                        var item = block.ToolId is { } id ? block.Item with { Done = timing.Answered(id) } : block.Item;
                        if (item.Kind == GlanceItemKind.Narration)
                        {
                            if (finished == true && !replyTaken)
                                item = item with { Kind = GlanceItemKind.Reply };
                            replyTaken = true;
                        }
                        if (!add(items, item, ref cut))
                            break;
                    }
                    break;
                case EntryKind.Prompt when entry.Quiet:
                    pendingQuiet = true;
                    pendingQuietAt = entry.At;
                    break;
                case EntryKind.Prompt:
                    opening = new GlanceItem(GlanceItemKind.Prompt, entry.Text, At: entry.At);
                    opened = add(items, opening, ref cut);
                    stopped = true;
                    break;
            }
            if (stopped || cut)
                break;
        }

        if (!understood)
            return null;
        if (!stopped && !cut)
        {
            // Read to the window's start: a quiet prompt with nothing before it in the file opens the turn.
            if (pendingQuiet && lines.ReachedStart)
            {
                opening = new GlanceItem(GlanceItemKind.Prompt, Quiet: true, At: pendingQuietAt);
                opened = add(items, opening, ref cut);
            }
            if (!opened && !lines.ReachedStart)
                cut = true;
        }

        // Past the turn's start, only the running command's earlier runs are wanted; past the row limit, the turn's
        // opening prompt too, by the same rule as above.
        var seeking = opening is null && cut && !stopped;
        while ((timing.WantsMore || seeking) && walk.MoveNext())
        {
            if (walk.Current is not { } bytes || entryOf(bytes, folder) is not { } entry)
                continue;
            timing.See(entry, false);
            if (!seeking || entry.Kind == EntryKind.Ignored)
                continue;
            if (pendingQuiet)
            {
                pendingQuiet = false;
                if ((entry.Kind == EntryKind.Assistant && entry.EndTurn) || entry.Kind == EntryKind.Interrupt)
                {
                    opening = new GlanceItem(GlanceItemKind.Prompt, Quiet: true, At: pendingQuietAt);
                    seeking = false;
                    continue;
                }
            }
            if (entry.Kind == EntryKind.Prompt && entry.Quiet)
            {
                pendingQuiet = true;
                pendingQuietAt = entry.At;
            }
            else if (entry.Kind == EntryKind.Prompt)
            {
                opening = new GlanceItem(GlanceItemKind.Prompt, entry.Text, At: entry.At);
                seeking = false;
            }
        }
        if (seeking && pendingQuiet && lines.ReachedStart)
            opening = new GlanceItem(GlanceItemKind.Prompt, Quiet: true, At: pendingQuietAt);
        items.Reverse();
        return new GlanceView(GlanceStatus.Ok, items, cut, timing.UsualSeconds(), Opening: opening);
    }

    /// <summary>
    /// Times the running tool's command (#72), from lines given newest first: which tool_use ids have their result in and
    /// when, the newest tool_use still waiting on one while the turn is live, and how long that command's earlier runs took.
    /// </summary>
    private sealed class RunTiming
    {
        private readonly Dictionary<string, DateTimeOffset?> _answeredAt = new(StringComparer.Ordinal);
        // Every finished run seen, newest first, by its command: which one counts is known only once the running one is.
        private readonly List<(string Key, double Seconds)> _timed = [];
        private string? _runningKey;

        private IEnumerable<double> runs => _timed.Where(run => run.Key == _runningKey).Select(run => run.Seconds).Take(UsualRunsLimit);

        /// <summary>A tool is running and fewer than the most runs wanted have been timed.</summary>
        public bool WantsMore => _runningKey is not null && runs.Count() < UsualRunsLimit;

        /// <summary>Whether the tool_use with this id has its result in a line seen so far (a newer line).</summary>
        public bool Answered(string id) => _answeredAt.ContainsKey(id);

        /// <summary>Takes in one line; <paramref name="live"/> while it is in a turn that hasn't finished.</summary>
        public void See(Entry entry, bool live)
        {
            foreach (var id in entry.ResultIds)
                _answeredAt.TryAdd(id, entry.At);
            foreach (var block in Enumerable.Reverse(entry.Blocks))
            {
                if (block.ToolId is not { } id || block.Key is not { } key)
                    continue;
                // The running tool: the newest one still waiting on its result while the turn is live. Tools run side by
                // side, so a newer one may already be done (review finding 3).
                if (_runningKey is null && live && !Answered(id))
                {
                    _runningKey = key;
                    continue;
                }
                if (entry.At is { } start && _answeredAt.GetValueOrDefault(id) is { } end && end >= start)
                    _timed.Add((key, (end - start).TotalSeconds));
            }
        }

        /// <summary>The running command's median earlier run; null when nothing runs, or with too few earlier runs (D1).</summary>
        public int? UsualSeconds()
        {
            if (_runningKey is null)
                return null;
            var sorted = runs.Order().ToList();
            if (sorted.Count < UsualRunsNeeded)
                return null;
            var middle = sorted.Count / 2;
            var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
            return (int)Math.Round(median);
        }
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

    // One transcript line Wren understands: an assistant line's rows in order, a prompt, or tool results by the ids of
    // the tool_uses they answer; with when it was written.
    private sealed record Entry(EntryKind Kind, IReadOnlyList<Block> Blocks, bool EndTurn = false, string? Text = null, bool Quiet = false)
    {
        public DateTimeOffset? At { get; init; }

        public IReadOnlyList<string> ResultIds { get; init; } = [];
    }

    // One row of an assistant line; a tool row also has its tool_use id and the command it runs, for timing (#72).
    private sealed record Block(GlanceItem Item, string? ToolId = null, string? Key = null);

    private static readonly Entry IgnoredEntry = new(EntryKind.Ignored, []);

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
            var entry = type == "assistant" ? assistantOf(message, folder) : userOf(root, message);
            if (entry.Kind == EntryKind.Ignored || timeOf(root) is not { } at)
                return entry;
            return entry with { At = at, Blocks = [.. entry.Blocks.Select(block => block with { Item = block.Item with { At = at } })] };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Not JSON, or a string Wren can't decode (a lone surrogate escape, from text cut mid-emoji): skipped.
            return null;
        }
    }

    // The line's "timestamp", when it has one Wren can read.
    private static DateTimeOffset? timeOf(JsonElement root) =>
        stringOf(root, "timestamp") is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : null;

    private static Entry assistantOf(JsonElement message, string? folder)
    {
        var blocks = new List<Block>();
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray().Where(block => block.ValueKind == JsonValueKind.Object))
            {
                switch (stringOf(block, "type"))
                {
                    case "text" when clip(stringOf(block, "text"), TextLimit) is { } text:
                        blocks.Add(new Block(new GlanceItem(GlanceItemKind.Narration, text)));
                        break;
                    case "tool_use" when stringOf(block, "name") is { Length: > 0 } name:
                        var input = block.TryGetProperty("input", out var value) ? value : default;
                        blocks.Add(new Block(
                            new GlanceItem(GlanceItemKind.Tool, Tool: name, Label: labelOf(name, input, folder)),
                            stringOf(block, "id"),
                            commandKey(name, input)));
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
            {
                // Only the ids of the tool_uses answered: a result's content is never read.
                return new Entry(EntryKind.ToolResult, [])
                {
                    ResultIds = [.. blocks.Where(block => stringOf(block, "type") == "tool_result").Select(block => stringOf(block, "tool_use_id")).OfType<string>()],
                };
            }
            raw = string.Join("\n", blocks.Where(block => stringOf(block, "type") == "text").Select(block => stringOf(block, "text") ?? ""));
            image = blocks.Any(block => stringOf(block, "type") == "image");
        }
        else
            return IgnoredEntry;

        var text = TurnPrompts.WithoutReminders(raw) ?? "";
        if (OutputOpenings.Any(opening => text.StartsWith(opening, StringComparison.Ordinal)))
            return IgnoredEntry;
        if (text.StartsWith(InterruptMarker, StringComparison.Ordinal))
            return new Entry(EntryKind.Interrupt, []);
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

    // What makes two runs the same command, for its usual time: the tool, and a command's first two words.
    private static string commandKey(string name, JsonElement input)
    {
        if (name is not ("Bash" or "PowerShell") || input.ValueKind != JsonValueKind.Object || stringOf(input, "command") is not { } command)
            return name;
        var words = command.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return $"{name} {string.Join(' ', words.Take(2))}";
    }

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

    // Masked before it is cut (review finding 5): a secret the cut runs into would no longer look like one.
    private static string? clip(string? text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = SecretMask.Apply(text.Trim())!;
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
