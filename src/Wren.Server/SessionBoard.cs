using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Wren.Server;

/// <summary>A session's state on the board. Waiting means Your turn or Needs you.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SessionState>))]
public enum SessionState
{
    /// <summary>Claude is busy on the session's turn.</summary>
    [JsonStringEnumMemberName("working")]
    Working,

    /// <summary>Claude has finished and the session waits for Mike's next message.</summary>
    [JsonStringEnumMemberName("yourTurn")]
    YourTurn,

    /// <summary>The session is stopped on a permission prompt.</summary>
    [JsonStringEnumMemberName("needsYou")]
    NeedsYou,

    /// <summary>The session ended normally; it stays on the board a while, looking ended.</summary>
    [JsonStringEnumMemberName("ended")]
    Ended,
}

/// <summary>How far Ops can trust where its sessions come from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SourceStatus>))]
public enum SourceStatus
{
    /// <summary>Events are understood and the process check works.</summary>
    [JsonStringEnumMemberName("ok")]
    Ok,

    /// <summary>Claude Code's session files can't be read, so sessions leave the board by time only.</summary>
    [JsonStringEnumMemberName("degraded")]
    Degraded,

    /// <summary>The last event couldn't be understood: the hook format may have changed.</summary>
    [JsonStringEnumMemberName("broken")]
    Broken,
}

/// <summary>
/// One session event as the hook posts it: the Claude Code hook payload (snake_case, as the hooks docs name
/// its fields) plus the repo and branch the hook works out with git. Fields Ops doesn't use are ignored.
/// </summary>
/// <param name="SessionId">The hook payload's <c>session_id</c>: the session's key on the board.</param>
/// <param name="HookEventName">The hook payload's <c>hook_event_name</c>, such as UserPromptSubmit or Stop.</param>
/// <param name="Repo">The repo as owner/name, from the folder's origin remote.</param>
/// <param name="Branch">The checked-out branch; empty on a detached HEAD.</param>
/// <param name="Source">SessionStart's <c>source</c>: startup, resume, clear, compact or fork.</param>
/// <param name="Prompt">UserPromptSubmit's prompt.</param>
/// <param name="LastAssistantMessage">What Claude last said, on Stop; the API error text, on StopFailure.</param>
/// <param name="Error">StopFailure's error kind, such as rate_limit or server_error.</param>
/// <param name="ErrorDetails">StopFailure's optional detail.</param>
/// <param name="ToolName">The tool, on PermissionRequest and PostToolUse.</param>
/// <param name="ToolInput">The tool's input, on PermissionRequest and PostToolUse.</param>
/// <param name="NotificationType">Notification's kind; only permission_prompt means anything to Ops.</param>
/// <param name="Message">Notification's text.</param>
/// <param name="AgentId">Set when the hook fired inside a subagent.</param>
/// <param name="Cwd">The hook payload's <c>cwd</c>: the folder the session works in.</param>
public sealed record SessionEvent(
    string? SessionId,
    string? HookEventName,
    string? Repo,
    string? Branch,
    string? Source = null,
    string? Prompt = null,
    string? LastAssistantMessage = null,
    string? Error = null,
    JsonElement? ErrorDetails = null,
    string? ToolName = null,
    JsonElement? ToolInput = null,
    string? NotificationType = null,
    string? Message = null,
    string? AgentId = null,
    string? Cwd = null);

/// <summary>The whole board as a page gets it.</summary>
/// <param name="Repos">One row per repo, sorted by repo name.</param>
/// <param name="Failures">Failure pop-ups not yet dismissed, oldest first.</param>
/// <param name="Source">How far the board can be trusted.</param>
public sealed record BoardView(IReadOnlyList<RepoRow> Repos, IReadOnlyList<FailureView> Failures, SourceView Source);

/// <summary>One repo and the sessions running in it, sorted by session id.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Sessions">Its sessions.</param>
public sealed record RepoRow(string Repo, IReadOnlyList<SessionView> Sessions);

/// <summary>One session on the board.</summary>
/// <param name="Id">The hook payload's session id.</param>
/// <param name="Branch">Its branch; empty on a detached HEAD.</param>
/// <param name="Issue">The issue number its branch name carries, if any: a best guess.</param>
/// <param name="State">Its state.</param>
/// <param name="StateSince">When it entered that state, by the server's clock.</param>
/// <param name="LastEventAt">When it last reported anything.</param>
/// <param name="LastKnown">True for a session restored after a restart that hasn't reported since.</param>
/// <param name="LastPrompt">The start of Mike's last prompt to it.</param>
/// <param name="LastMessage">The start of what Claude last said, or the error its turn died on.</param>
/// <param name="Request">What it's asking permission for, while it Needs you.</param>
/// <param name="Tasks">Its task list; null when it has none.</param>
/// <param name="Subagents">How many subagents it has running.</param>
public sealed record SessionView(
    string Id,
    string Branch,
    int? Issue,
    SessionState State,
    DateTimeOffset StateSince,
    DateTimeOffset LastEventAt,
    bool LastKnown,
    string? LastPrompt,
    string? LastMessage,
    PermissionAsk? Request,
    IReadOnlyList<TaskStep>? Tasks,
    int Subagents);

/// <summary>What a session is asking permission for.</summary>
/// <param name="Tool">The tool; null when only the permission-prompt notification said so.</param>
/// <param name="Detail">The command, file or other input it wants to run the tool on, or the notification's text.</param>
public sealed record PermissionAsk(string? Tool, string? Detail);

/// <summary>One step of a session's task list.</summary>
/// <param name="Content">What the step is.</param>
/// <param name="Status">pending, in_progress or completed, as the task-list tool names them.</param>
public sealed record TaskStep(string Content, string Status);

/// <summary>A failure pop-up: a session's turn died on an API error.</summary>
/// <param name="SessionId">The session it came from; a newer failure from it replaces this one.</param>
/// <param name="Repo">The session's repo.</param>
/// <param name="Branch">The session's branch.</param>
/// <param name="Error">The error kind, such as rate_limit.</param>
/// <param name="Message">The error text, where Claude Code gave one.</param>
/// <param name="At">When it failed.</param>
public sealed record FailureView(string SessionId, string Repo, string Branch, string Error, string? Message, DateTimeOffset At);

/// <summary>How far the board can be trusted, and since when.</summary>
/// <param name="Status">Ok, degraded or broken.</param>
/// <param name="Since">When it stopped being ok; null while ok.</param>
public sealed record SourceView(SourceStatus Status, DateTimeOffset? Since);

/// <summary>
/// The board of known sessions, keyed by the hook payload's session id. Fed by the events endpoint, aged and
/// checked by <see cref="OpsSweeper"/>, saved by <see cref="BoardStore"/> on every change so a restart doesn't
/// blank it. Every open page subscribes and gets the whole board on each change. Test mode's simulated board is a
/// second one of these, kept in memory only (<see cref="InMemory"/>).
/// </summary>
public sealed partial class SessionBoard
{
    /// <summary>A session at Your turn with no event for this long drops off silently.</summary>
    public static readonly TimeSpan YourTurnLimit = TimeSpan.FromHours(2);

    /// <summary>An ended session stays this long, then drops off.</summary>
    public static readonly TimeSpan EndedLimit = TimeSpan.FromMinutes(30);

    /// <summary>Longest text kept for a prompt, message or command; pages cut it shorter to fit.</summary>
    public const int TextLimit = 2000;

    private readonly TimeProvider _clock;
    private readonly BoardStore? _store;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SessionView> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _repoOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FailureView> _failures = new(StringComparer.Ordinal);
    private readonly List<Channel<BoardView>> _subscribers = [];
    private DateTimeOffset? _brokenSince;
    private DateTimeOffset? _degradedSince;

    /// <summary>Loads the saved board, leaving off sessions already past their limit or whose process is gone.</summary>
    public SessionBoard(TimeProvider clock, ISessionLiveness liveness, BoardStore store)
    {
        _clock = clock;
        _store = store;

        var now = clock.GetUtcNow();
        var report = liveness.Check();
        if (report.Status == LivenessStatus.Unreadable)
            _degradedSince = now;

        foreach (var saved in store.Load())
        {
            if (expired(saved.Session, now) || processGone(saved.Session, report))
                continue;
            restore(saved);
        }
    }

    private SessionBoard(TimeProvider clock) => _clock = clock;

    /// <summary>
    /// A board that is never saved and loads nothing: test mode's simulated board. Nothing sweeps it, so its sessions
    /// stay until they are cleared.
    /// </summary>
    public static SessionBoard InMemory(TimeProvider clock) => new(clock);

    /// <summary>Empties the board: every session, every pop-up, and a broken or degraded source.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _sessions.Clear();
            _repoOf.Clear();
            _failures.Clear();
            _brokenSince = null;
            _degradedSince = null;
            changedBoard(save: true);
        }
    }

    /// <summary>
    /// Puts a saved session on the board as a restart does: last known, until it reports again. Test mode's simulator
    /// restores a simulated session through here, the way the saved board is loaded at start.
    /// </summary>
    public void Restore(SavedSession saved)
    {
        lock (_lock)
        {
            restore(saved);
            changedBoard(save: true);
        }
    }

    /// <summary>
    /// Applies one understood event. Events Ops doesn't use are ignored, and so are notifications other than a
    /// permission prompt; neither puts a session on the board.
    /// </summary>
    public void Apply(SessionEvent sessionEvent)
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var id = sessionEvent.SessionId!;
            var changed = _brokenSince is not null;
            _brokenSince = null;

            _sessions.TryGetValue(id, out var known);
            var next = nextView(known, sessionEvent, now);
            if (next is not null)
            {
                _sessions[id] = next;
                _repoOf[id] = sessionEvent.Repo!;
                changed = true;

                if (sessionEvent.HookEventName == "StopFailure")
                    _failures[id] = new FailureView(id, sessionEvent.Repo!, next.Branch, clip(sessionEvent.Error) ?? "unknown", next.LastMessage, now);
            }

            if (changed)
                changedBoard(save: next is not null);
        }
    }

    /// <summary>
    /// Records an event Wren couldn't understand: Ops shows its source as broken until an event is understood
    /// again. The board itself is left as it was.
    /// </summary>
    public void MarkNotUnderstood()
    {
        lock (_lock)
        {
            if (_brokenSince is not null)
                return;
            _brokenSince = _clock.GetUtcNow();
            changedBoard(save: false);
        }
    }

    /// <summary>Dismisses a session's failure pop-up, in every open page.</summary>
    public void Dismiss(string sessionId)
    {
        lock (_lock)
        {
            if (_failures.Remove(sessionId))
                changedBoard(save: false);
        }
    }

    /// <summary>
    /// Drops sessions past their time limit, and live ones whose process is gone. When the process check can't
    /// read its files, sessions age out by time only and the source shows degraded.
    /// </summary>
    public void Sweep(LivenessReport report)
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var changed = false;
            var degraded = report.Status == LivenessStatus.Unreadable;
            if (degraded != (_degradedSince is not null))
            {
                _degradedSince = degraded ? now : null;
                changed = true;
            }

            var dropped = _sessions.Values.Where(session => expired(session, now) || processGone(session, report)).Select(session => session.Id).ToList();
            foreach (var id in dropped)
            {
                _sessions.Remove(id);
                _repoOf.Remove(id);
                _failures.Remove(id);
            }

            if (changed || dropped.Count > 0)
                changedBoard(save: dropped.Count > 0);
        }
    }

    /// <summary>The whole board as a page would get it now: the GitHub reader asks which branches have sessions.</summary>
    public BoardView Current()
    {
        lock (_lock)
            return view();
    }

    /// <summary>
    /// Subscribes one page. The reader gets the whole board at once, then the whole board after each change.
    /// Only the latest board matters, so a slow reader skips boards it hasn't read yet.
    /// </summary>
    public Subscription Subscribe()
    {
        var channel = Channel.CreateBounded<BoardView>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock)
        {
            channel.Writer.TryWrite(view());
            _subscribers.Add(channel);
        }
        return new Subscription(channel.Reader, () =>
        {
            lock (_lock)
                _subscribers.Remove(channel);
            channel.Writer.TryComplete();
        });
    }

    private void restore(SavedSession saved)
    {
        _sessions[saved.Session.Id] = saved.Session with { LastKnown = true };
        _repoOf[saved.Session.Id] = saved.Repo;
    }

    // What one event does to a session; null when it doesn't touch the board.
    private static SessionView? nextView(SessionView? known, SessionEvent sessionEvent, DateTimeOffset now)
    {
        var current = known ?? new SessionView(sessionEvent.SessionId!, "", null, SessionState.YourTurn, now, now, false, null, null, null, null, 0);
        SessionView next;
        switch (sessionEvent.HookEventName)
        {
            case "SessionStart":
                // A new session waits for its first prompt; an auto-compact happens mid-turn; a resumed one is back.
                var started = known is null
                    ? sessionEvent.Source == "compact" ? SessionState.Working : SessionState.YourTurn
                    : known.State == SessionState.Ended ? SessionState.YourTurn : known.State;
                next = current with { State = started };
                break;
            case "UserPromptSubmit":
                next = current with { State = SessionState.Working, LastPrompt = clip(sessionEvent.Prompt), Request = null };
                break;
            case "Stop":
                next = current with { State = SessionState.YourTurn, LastMessage = clip(sessionEvent.LastAssistantMessage), Request = null };
                break;
            case "StopFailure":
                var failure = clip(sessionEvent.LastAssistantMessage) ?? textOf(sessionEvent.ErrorDetails) ?? clip(sessionEvent.Error);
                next = current with { State = SessionState.YourTurn, LastMessage = failure, Request = null };
                break;
            case "PermissionRequest":
                next = current with { State = SessionState.NeedsYou, Request = new PermissionAsk(clip(sessionEvent.ToolName), detailOf(sessionEvent.ToolInput)) };
                break;
            case "Notification" when sessionEvent.NotificationType == "permission_prompt":
                // The notification comes after the request, and says less: keep the request's tool and command.
                var ask = known is { State: SessionState.NeedsYou, Request: not null } ? known.Request : new PermissionAsk(null, clip(sessionEvent.Message));
                next = current with { State = SessionState.NeedsYou, Request = ask };
                break;
            case "SubagentStart":
                next = current with { State = known is null ? SessionState.Working : current.State, Subagents = current.Subagents + 1 };
                break;
            case "SubagentStop":
                next = current with { State = known is null ? SessionState.Working : current.State, Subagents = Math.Max(0, current.Subagents - 1) };
                break;
            case "PostToolUse":
                // A tool ran in the session, so any permission prompt was answered. A subagent's own task list
                // isn't the session's.
                if (sessionEvent.AgentId is not null)
                    return null;
                next = current with
                {
                    State = known is null || known.State == SessionState.NeedsYou ? SessionState.Working : known.State,
                    Request = null,
                    Tasks = TaskLists.Apply(current.Tasks, sessionEvent.ToolName, sessionEvent.ToolInput),
                };
                break;
            case "SessionEnd":
                next = current with { State = SessionState.Ended, Request = null, Subagents = 0 };
                break;
            default:
                return null;
        }

        var branch = sessionEvent.Branch ?? "";
        return next with
        {
            Branch = branch,
            Issue = IssueOf(branch),
            // The time in state starts again only when the state changes.
            StateSince = known is not null && known.State == next.State ? known.StateSince : now,
            LastEventAt = now,
            LastKnown = false,
        };
    }

    /// <summary>The issue number a branch name carries, as a whole segment ("issue-12", "12-fix", "feat/12"), or null.</summary>
    public static int? IssueOf(string branch)
    {
        var match = IssueNumber().Match(branch);
        return match.Success && int.TryParse(match.Groups[1].Value, out var issue) && issue > 0 ? issue : null;
    }

    [GeneratedRegex(@"(?:^|[/_\-.])#?(\d{1,6})(?=$|[/_\-.])")]
    private static partial Regex IssueNumber();

    private static bool expired(SessionView session, DateTimeOffset now) => session.State switch
    {
        SessionState.YourTurn => now - session.LastEventAt >= YourTurnLimit,
        SessionState.Ended => now - session.StateSince >= EndedLimit,
        _ => false,
    };

    // An ended session's process is meant to be gone: it stays its 30 minutes anyway.
    private static bool processGone(SessionView session, LivenessReport report) =>
        report.Status == LivenessStatus.Checked && session.State != SessionState.Ended && !report.Alive.Contains(session.Id);

    // The command, file or address a tool would act on: the part Mike needs to decide on.
    private static string? detailOf(JsonElement? input)
    {
        if (input is not { } value)
            return null;
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "command", "file_path", "url", "path", "pattern", "query" })
            {
                if (value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String)
                    return clip(field.GetString());
            }
        }
        return textOf(value);
    }

    // A field documented loosely: a string as it is, anything else as its JSON.
    private static string? textOf(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => clip(value.Value.GetString()),
        null or JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => clip(value.Value.GetRawText()),
    };

    private static string? clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        return trimmed.Length <= TextLimit ? trimmed : string.Concat(trimmed.AsSpan(0, TextLimit), "…");
    }

    private void changedBoard(bool save)
    {
        if (save)
            _store?.Save(_sessions.Values.Select(session => new SavedSession(_repoOf[session.Id], session)).ToList());
        var board = view();
        foreach (var subscriber in _subscribers)
            subscriber.Writer.TryWrite(board);
    }

    private BoardView view()
    {
        var repos = _sessions.Values
            .GroupBy(session => _repoOf[session.Id], StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new RepoRow(group.Key, group.OrderBy(session => session.Id, StringComparer.Ordinal).ToList()))
            .ToList();
        var failures = _failures.Values.OrderBy(failure => failure.At).ToList();
        var source = _brokenSince is { } broken ? new SourceView(SourceStatus.Broken, broken)
            : _degradedSince is { } degraded ? new SourceView(SourceStatus.Degraded, degraded)
            : new SourceView(SourceStatus.Ok, null);
        return new BoardView(repos, failures, source);
    }

    /// <summary>One page's subscription to the board; disposing it unsubscribes.</summary>
    /// <param name="boards">Each board, whole, as it changes.</param>
    /// <param name="unsubscribe">Removes the subscription.</param>
    public sealed class Subscription(ChannelReader<BoardView> boards, Action unsubscribe) : IDisposable
    {
        /// <summary>Each board, whole, as it changes.</summary>
        public ChannelReader<BoardView> Boards { get; } = boards;

        /// <inheritdoc />
        public void Dispose() => unsubscribe();
    }
}
