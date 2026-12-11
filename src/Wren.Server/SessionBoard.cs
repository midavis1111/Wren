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
/// <param name="StopHookActive">Stop's <c>stop_hook_active</c>: true when Claude is carrying on after a Stop hook blocked.</param>
/// <param name="AgentType">The subagent's kind, such as Explore, when the hook fired inside one.</param>
/// <param name="TranscriptPath">The hook payload's <c>transcript_path</c>: the session's own transcript, read for its glance (#70).</param>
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
    string? Cwd = null,
    bool? StopHookActive = null,
    string? AgentType = null,
    string? TranscriptPath = null);

/// <summary>The whole board as a page gets it.</summary>
/// <param name="Repos">One row per repo, sorted by repo name.</param>
/// <param name="Failures">Failure pop-ups not yet dismissed, oldest first.</param>
/// <param name="Source">How far the board can be trusted.</param>
public sealed record BoardView(IReadOnlyList<RepoRow> Repos, IReadOnlyList<FailureView> Failures, SourceView Source);

/// <summary>One repo and the sessions running in it, sorted by session id.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Sessions">Its sessions.</param>
/// <param name="Asks">Its open Asks, oldest first.</param>
/// <param name="Walks">Its walks from Workbench (#49), by issue then phase.</param>
public sealed record RepoRow(string Repo, IReadOnlyList<SessionView> Sessions, IReadOnlyList<AskView> Asks, IReadOnlyList<WalkView> Walks);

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
/// <param name="Doing">The tool its own thread is running now, from PreToolUse; null between tools.</param>
/// <param name="DoingKnown">It has sent a PreToolUse, so a null <paramref name="Doing"/> means it is between tools.</param>
/// <param name="Parent">The session that started it (#51): a coordinator, a review or a side session; null when none did.</param>
/// <param name="FirstPrompt">The first sentence of Mike's first prompt to it (#53), kept from then on; null before he types one.</param>
/// <param name="Title">
/// What its card is headed by (#53): its title in the desktop app, without the stage, else <paramref name="FirstPrompt"/>;
/// null when it has neither. Only on the board as sent: never saved.
/// </param>
/// <param name="LastTurnPeer">Its newest turn was another session's message (walk item 7); Mike's next prompt clears it.</param>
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
    int Subagents,
    SessionDoing? Doing = null,
    bool DoingKnown = false,
    SessionParent? Parent = null,
    string? FirstPrompt = null,
    string? Title = null,
    bool LastTurnPeer = false);

/// <summary>
/// One hook event a session sent, as its recent events keep it (#51), so a card that shouldn't be there can be explained.
/// Never the prompt, the tool's input or anything else Mike or Claude wrote.
/// </summary>
/// <param name="Event">The hook event's name.</param>
/// <param name="At">When Wren got it, by the server's clock.</param>
/// <param name="Source">SessionStart's source.</param>
/// <param name="AgentId">The subagent it fired inside, if any.</param>
/// <param name="AgentType">That subagent's kind.</param>
/// <param name="Tool">The tool it was about, if any.</param>
public sealed record RecentEvent(string Event, DateTimeOffset At, string? Source, string? AgentId, string? AgentType, string? Tool);

/// <summary>The tool a session is running now, for the Edge's "Running dotnet test".</summary>
/// <param name="Tool">The tool: Bash, Edit, Read.</param>
/// <param name="Target">A command's first line, or a file relative to the session's folder; null for other tools.</param>
/// <param name="Since">When it started, by the server's clock.</param>
public sealed record SessionDoing(string Tool, string? Target, DateTimeOffset Since);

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

    /// <summary>
    /// A Working session whose session file has said idle this long, and whose card has been Working this long, is not
    /// running a turn (#51): it becomes Your turn, or leaves the board if it never had a prompt.
    /// </summary>
    public static readonly TimeSpan IdleGrace = TimeSpan.FromSeconds(60);

    /// <summary>How many of a session's hook events its recent events keep, newest first.</summary>
    public const int RecentEventsLimit = 20;

    // A session's recent events outlast its card this long after its newest one, so a stray card that left can still be
    // explained.
    private static readonly TimeSpan RecentEventsMemory = TimeSpan.FromMinutes(30);

    /// <summary>An ended session stays this long, then drops off.</summary>
    public static readonly TimeSpan EndedLimit = TimeSpan.FromMinutes(30);

    /// <summary>Longest text kept for a prompt, message or command; pages cut it shorter to fit.</summary>
    public const int TextLimit = 2000;

    /// <summary>A permission ask with no answer for this long times out, and its hook gets no decision.</summary>
    public static readonly TimeSpan AskLimit = TimeSpan.FromMinutes(10);

    /// <summary>A question with no answer for this long times out: Mike answers in the session.</summary>
    public static readonly TimeSpan QuestionLimit = TimeSpan.FromMinutes(2);

    /// <summary>How long an Ask of this kind is held.</summary>
    public static TimeSpan LimitOf(AskKind kind) => kind == AskKind.Question ? QuestionLimit : AskLimit;

    /// <summary>The desktop app's next-step box: a turn that asks Mike something in it ends on that question.</summary>
    public const string WrapUpTool = "mcp__ccd_turn__wrap_up";

    // A closed Ask is remembered this long, so a late answer is told what became of it.
    private static readonly TimeSpan ClosedAskMemory = TimeSpan.FromHours(1);

    // The events that mean the whole session has moved on, so every Ask it holds is settled there. They also end a turn
    // or start the next, so a wrap_up ask from before one isn't this turn's.
    private static readonly HashSet<string> SettledInSession = new(StringComparer.Ordinal) { "UserPromptSubmit", "Stop", "StopFailure", "SessionEnd" };

    private readonly TimeProvider _clock;
    private readonly BoardStore? _store;
    private readonly ISessionParents? _parents;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SessionView> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _repoOf = new(StringComparer.Ordinal);

    // The folder each session's hook events last reported from: where its diff is read (#47).
    private readonly Dictionary<string, string> _folderOf = new(StringComparer.Ordinal);

    // The transcript each session's hook events last named: where its glance is read (#70), never a path a page sends.
    private readonly Dictionary<string, string> _transcriptOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FailureView> _failures = new(StringComparer.Ordinal);
    private readonly List<Channel<BoardView>> _subscribers = [];
    private readonly Dictionary<string, HeldAsk> _openAsks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (AskState State, DateTimeOffset ClosedAt)> _closedAsks = new(StringComparer.Ordinal);

    // Questions that timed out: their cards stay, with no buttons, until their session's next event.
    private readonly Dictionary<string, (AskView View, string Repo)> _timedOutQuestions = new(StringComparer.Ordinal);

    // Each session's latest wrap_up ask this turn, by session id.
    private readonly Dictionary<string, string> _wrapUpAsks = new(StringComparer.Ordinal);

    // The sessions in a quiet turn (#50): one Mike didn't start, which leaves the board alone. In memory only: a restart
    // forgets it, so the rest of that turn shows as any turn would (Doing now, its task list, then Your turn at its Stop)
    // and a scheduled run caught mid-turn comes onto the board.
    private readonly HashSet<string> _quiet = new(StringComparer.Ordinal);

    // The subagents a quiet turn started, by session and agent id: theirs are left out until they stop, even past the
    // quiet turn, so they never count. A subagent of Mike's own turn is applied as ever, quiet turn or not.
    private readonly HashSet<(string Session, string Agent)> _quietAgents = [];

    // The sessions only a SessionStart has put on the board, still waiting for their first prompt. One whose first prompt
    // opens a quiet turn (a scheduled run starts as a new session) leaves the board again.
    private readonly HashSet<string> _startedOnly = new(StringComparer.Ordinal);

    // Each walk from Workbench (#49), by repo (any case), issue and phase: the newest event for it.
    private readonly Dictionary<(string Repo, int Issue, string Phase), (string Repo, WalkView Walk)> _walks = new(WalkKeys.Instance);

    // Signed-off walks that have left the board: their at, so a late older event for one is still ignored. Saved with the
    // board and kept for WalkEvents.SignedOffMemory, so neither a restart nor the passing hours bring a finished walk back.
    private readonly Dictionary<(string Repo, int Issue, string Phase), DateTimeOffset> _signedOff = new(WalkKeys.Instance);

    // Each session's parent (#51), looked up once: null for one with none. In memory only, and never saved.
    private readonly Dictionary<string, SessionParent?> _parentOf = new(StringComparer.Ordinal);

    // Each session's title in the desktop app (#53), read again every sweep, as Mike's stage renames change it; a read
    // that finds none keeps the last. In memory only: a session with none, or none yet, is headed by its first prompt.
    // A card that leaves keeps its title as long as its recent events (#60), so one added back isn't untitled till a sweep.
    private readonly Dictionary<string, string> _titleOf = new(StringComparer.Ordinal);

    // Each session's last hook events, newest first (#51). In memory only, and never saved.
    private readonly Dictionary<string, List<RecentEvent>> _recent = new(StringComparer.Ordinal);
    private DateTimeOffset? _brokenSince;
    private DateTimeOffset? _degradedSince;

    /// <summary>Loads the saved board, leaving off sessions already past their limit or whose process is gone.</summary>
    public SessionBoard(TimeProvider clock, ISessionLiveness liveness, BoardStore store, ISessionParents parents)
    {
        _clock = clock;
        _store = store;
        _parents = parents;

        var now = clock.GetUtcNow();
        var report = liveness.Check();
        if (report.Status == LivenessStatus.Unreadable)
            _degradedSince = now;

        var board = store.Load();
        foreach (var saved in board.Sessions)
        {
            if (expired(saved.Session, now) || processGone(saved.Session, report))
                continue;
            restore(saved);
        }
        // A saved at too far ahead of the clock (kept before Wren refused those, or the clock set back since) isn't
        // restored: it would outrank every later event for that walk.
        foreach (var saved in board.Walks.Where(saved => !WalkEvents.Gone(saved.Walk, now) && !WalkEvents.Stale(saved.Walk.At, now) && !WalkEvents.Ahead(saved.Walk.At, now)))
            _walks[keyOf(saved.Repo, saved.Walk)] = (saved.Repo, saved.Walk);
        foreach (var saved in (board.SignedOff ?? []).Where(saved => now - saved.At < WalkEvents.SignedOffMemory && !WalkEvents.Ahead(saved.At, now)))
            _signedOff[(saved.Repo, saved.Issue, saved.Phase)] = saved.At;
        // A walk whose sign-off ran out while Wren was off leaves the board, but is remembered as the sweep would have.
        foreach (var saved in board.Walks.Where(saved => WalkEvents.Gone(saved.Walk, now) && now - saved.Walk.At < WalkEvents.SignedOffMemory && !WalkEvents.Ahead(saved.Walk.At, now)))
            _signedOff[keyOf(saved.Repo, saved.Walk)] = saved.Walk.At;
    }

    private SessionBoard(TimeProvider clock) => _clock = clock;

    /// <summary>
    /// A board that is never saved and loads nothing: test mode's simulated board. Nothing sweeps it, so its sessions
    /// stay until they are cleared. It looks up no parents.
    /// </summary>
    public static SessionBoard InMemory(TimeProvider clock) => new(clock);

    /// <summary>Empties the board: every session, walk and pop-up, and a broken or degraded source.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (var id in _openAsks.Keys.ToList())
                closeAsk(id, AskState.Released, null);
            _closedAsks.Clear();
            _timedOutQuestions.Clear();
            _wrapUpAsks.Clear();
            _quiet.Clear();
            _quietAgents.Clear();
            _startedOnly.Clear();
            _parentOf.Clear();
            _titleOf.Clear();
            _recent.Clear();
            _sessions.Clear();
            _repoOf.Clear();
            _folderOf.Clear();
            _transcriptOf.Clear();
            _failures.Clear();
            _walks.Clear();
            _signedOff.Clear();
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
    public void Apply(SessionEvent sessionEvent) => Apply(sessionEvent, _clock.GetUtcNow());

    /// <summary>
    /// Applies one event as if it had come at <paramref name="at"/>: test mode's way to show a tool that started minutes
    /// ago. Everything else applies events as they come, through <see cref="Apply(SessionEvent)"/>.
    /// </summary>
    public void Apply(SessionEvent sessionEvent, DateTimeOffset at)
    {
        lock (_lock)
        {
            var (changed, save) = apply(sessionEvent, at);
            if (changed)
                changedBoard(save);
        }
    }

    /// <summary>
    /// Applies a walk event from Workbench (#49): it replaces the walk's last event for the same repo, issue and phase
    /// only when its <c>at</c> is newer, so an older event that arrives late is ignored and the line never goes back. A
    /// signed-off walk whose 10 minutes are already up leaves the board, and an event <see cref="WalkEvents.StaleAfter"/>
    /// old is ignored. Like any event Wren understands, it ends a broken source.
    /// </summary>
    public void ApplyWalk(WalkEvent walkEvent)
    {
        lock (_lock)
        {
            var wasBroken = _brokenSince is not null;
            _brokenSince = null;
            var now = _clock.GetUtcNow();
            var key = keyOf(walkEvent.Repo, walkEvent.Walk);
            var walked = false;
            var remembered = false;
            var newest = _walks.TryGetValue(key, out var known) ? known.Walk.At : _signedOff.TryGetValue(key, out var left) ? left : (DateTimeOffset?)null;
            if (!WalkEvents.Stale(walkEvent.Walk.At, now) && (newest is null || walkEvent.Walk.At > newest))
            {
                if (WalkEvents.Gone(walkEvent.Walk, now))
                {
                    walked = _walks.Remove(key);
                    _signedOff[key] = walkEvent.Walk.At;
                    remembered = true;
                }
                else
                {
                    _walks[key] = (walkEvent.Repo, walkEvent.Walk);
                    walked = true;
                }
            }
            if (walked || remembered || wasBroken)
                changedBoard(save: walked || remembered);
        }
    }

    /// <summary>
    /// Applies a PermissionRequest as <see cref="Apply"/> does, then holds it as an Ask for Mike to answer, while at
    /// least one page is watching this board. Answers null when none is: nothing is held on a screen nobody is
    /// looking at. A session's earlier open Ask is released: it has moved on to this one.
    /// </summary>
    public AskHold? OpenAsk(SessionEvent permissionRequest)
    {
        lock (_lock)
        {
            var (changed, save) = apply(permissionRequest);
            if (_subscribers.Count == 0)
            {
                if (changed)
                    changedBoard(save);
                return null;
            }

            var sessionId = permissionRequest.SessionId!;
            var view = new AskView(
                Guid.NewGuid().ToString("N"), sessionId, permissionRequest.Branch ?? "", AskKind.Permission, clip(permissionRequest.ToolName),
                AskKeys.TextOf(permissionRequest.ToolName, permissionRequest.ToolInput), AskKeys.Permission, _clock.GetUtcNow(), AskState.Open, promptOf(sessionId));
            // Claude asking Mike a question is shown as one, answered in the session: no buttons, so any key is refused (#52).
            if (permissionRequest.ToolName == AskKeys.UserQuestionTool)
            {
                var asked = AskKeys.UserQuestionOf(permissionRequest.ToolInput);
                view = view with { Text = asked.Text, Buttons = [], Options = asked.Options, More = asked.More };
            }
            var held = new HeldAsk(view, permissionRequest.Repo!, permissionRequest.AgentId, permissionRequest.ToolName, permissionRequest.ToolInput?.Clone());
            _openAsks[view.Id] = held;
            changedBoard(save);
            return new AskHold(view.Id, held.Answer.Task, AskLimit);
        }
    }

    /// <summary>
    /// Applies a Stop as <see cref="Apply"/> does, always, then holds it as a question Ask when the turn ended on a
    /// question (<see cref="AskKeys.QuestionOf"/>) and at least one page is watching this board. Answers null when it
    /// isn't a question, when Claude is carrying on after a block, when the turn is a quiet one Mike didn't start, or
    /// when no page is watching.
    /// </summary>
    public AskHold? OpenQuestion(SessionEvent stop)
    {
        lock (_lock)
        {
            var sessionId = stop.SessionId!;
            // Read before the Stop is applied: a Stop forgets the turn's wrap_up ask.
            _wrapUpAsks.TryGetValue(sessionId, out var wrapUpAsk);
            var quiet = _quiet.Contains(sessionId);
            var (changed, save) = apply(stop);
            var question = quiet || stop.StopHookActive == true ? null : AskKeys.QuestionOf(stop.LastAssistantMessage, wrapUpAsk);
            if (question is not { } asked || _subscribers.Count == 0)
            {
                if (changed)
                    changedBoard(save);
                return null;
            }

            var view = new AskView(
                Guid.NewGuid().ToString("N"), sessionId, stop.Branch ?? "", AskKind.Question, null, asked.Text, asked.Buttons, _clock.GetUtcNow(), AskState.Open, promptOf(sessionId),
                asked.Message);
            var held = new HeldAsk(view, stop.Repo!, null, null, null);
            _openAsks[view.Id] = held;
            changedBoard(save);
            return new AskHold(view.Id, held.Answer.Task, QuestionLimit);
        }
    }

    /// <summary>
    /// Answers an open Ask with one of its keys, or a question with Mike's own reply (already checked with
    /// <see cref="AskKeys.ReplyOf"/>). Only the first answer counts: it goes to the waiting hook, and the session
    /// carries on Working, as Claude does once it has its answer.
    /// </summary>
    public (AnswerOutcome Outcome, AskState? State) Answer(string askId, string? key, string? reply)
    {
        lock (_lock)
        {
            if (!_openAsks.TryGetValue(askId, out var held))
                return _closedAsks.TryGetValue(askId, out var closed) ? (AnswerOutcome.NotOpen, closed.State) : (AnswerOutcome.Unknown, null);

            string answer;
            if (reply is not null)
            {
                if (held.View.Kind != AskKind.Question)
                    return (AnswerOutcome.BadAnswer, null);
                answer = reply;
            }
            else
            {
                if (key is null || !held.View.Buttons.Contains(key, StringComparer.Ordinal))
                    return (AnswerOutcome.BadAnswer, null);
                answer = AskKeys.AnswerOf(held.View.Kind, key);
            }

            closeAsk(askId, AskState.Answered, answer);
            var sessionId = held.View.SessionId;
            var now = _clock.GetUtcNow();
            var waiting = held.View.Kind == AskKind.Question ? SessionState.YourTurn : SessionState.NeedsYou;
            // A session still holding another permission ask (a parallel subagent's) stays Needs you.
            var stillAsking = _openAsks.Values.Any(other => other.View.SessionId == sessionId && other.View.Kind == AskKind.Permission);
            if (_sessions.TryGetValue(sessionId, out var session))
            {
                // A denied tool never runs, so the session isn't doing it; an allowed one starts now. Only the main
                // thread's own tool is shown, so only its ask touches it.
                var doing = held.View.Kind != AskKind.Permission || held.AgentId is not null || session.Doing is null ? session.Doing
                    : key == AskKeys.Deny ? null
                    : session.Doing with { Since = now };
                if (session.State == waiting && !stillAsking)
                    _sessions[sessionId] = session with { State = SessionState.Working, StateSince = now, Request = null, Doing = doing };
                else
                    _sessions[sessionId] = session with { Doing = doing };
            }
            changedBoard(save: true);
            return (AnswerOutcome.Answered, AskState.Answered);
        }
    }

    /// <summary>
    /// Closes an open Ask with no decision: its hook went away, or it waited too long. Answers false when it wasn't
    /// open, so the caller reads the decision it was given instead.
    /// </summary>
    public bool CloseAsk(string askId, AskState state)
    {
        lock (_lock)
        {
            if (!_openAsks.ContainsKey(askId))
                return false;
            closeAsk(askId, state, null);
            changedBoard(save: false);
            return true;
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
    /// read its files, sessions age out by time only and the source shows degraded. A Working session whose file has
    /// said idle for <see cref="IdleGrace"/> becomes Your turn, and each new session's parent is looked up (#51).
    /// </summary>
    public void Sweep(LivenessReport report)
    {
        // The parent and title lookups read the desktop app's files, so they run outside the lock: a parent once per
        // session, a title every sweep (#53).
        List<(string Id, string Host, bool NeedsParent)> hosted;
        lock (_lock)
        {
            hosted = _parents is null ? [] : _sessions.Keys
                .Where(id => report.Sessions.TryGetValue(id, out var live) && live.HostSessionId is not null)
                .Select(id => (id, report.Sessions[id].HostSessionId!, !_parentOf.ContainsKey(id)))
                .ToList();
        }
        var found = hosted.Where(lookup => lookup.NeedsParent).Select(lookup => (lookup.Id, Parent: parentOf(lookup.Host, report))).ToList();
        var titles = hosted.Select(lookup => (lookup.Id, Title: _parents!.TitleOf(lookup.Host))).ToList();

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
                changed |= forget(id);

            // A card events put at Working while its session sits idle (#51): Your turn, keeping what it showed, or off the
            // board when it never had a turn at all. Something waiting on Mike is never touched.
            var idle = _sessions.Values.Where(session => idleFor(session, report, now)).ToList();
            foreach (var session in idle)
            {
                if (session.LastPrompt is null && session.LastMessage is null)
                    forget(session.Id);
                else
                    _sessions[session.Id] = session with { State = SessionState.YourTurn, StateSince = now, Request = null, Doing = null };
            }

            foreach (var (id, parent) in found.Where(lookup => _sessions.ContainsKey(lookup.Id) && !_parentOf.ContainsKey(lookup.Id)))
            {
                _parentOf[id] = parent;
                changed |= parent is not null;
            }
            // A lookup that finds nothing keeps the title last read: the record may only be mid-rewrite. The title goes
            // when the session leaves the board.
            foreach (var (id, title) in titles.Where(lookup => lookup.Title is not null && _sessions.ContainsKey(lookup.Id)))
            {
                if (_titleOf.GetValueOrDefault(id) == title)
                    continue;
                _titleOf[id] = title!;
                changed = true;
            }
            foreach (var id in _recent.Where(entry => !_sessions.ContainsKey(entry.Key) && now - entry.Value[0].At >= RecentEventsMemory).Select(entry => entry.Key).ToList())
                _recent.Remove(id);
            foreach (var id in _titleOf.Keys.Where(id => !_sessions.ContainsKey(id) && !_recent.ContainsKey(id)).ToList())
                _titleOf.Remove(id);

            foreach (var held in _openAsks.Values.Where(held => now - held.View.OpenedAt >= LimitOf(held.View.Kind)).ToList())
            {
                closeAsk(held.View.Id, AskState.TimedOut, null);
                changed = true;
            }
            foreach (var id in _closedAsks.Where(closed => now - closed.Value.ClosedAt >= ClosedAskMemory).Select(closed => closed.Key).ToList())
                _closedAsks.Remove(id);

            // A signed-off walk leaves 10 minutes after its at, remembered; one that never signs off, a day after.
            // One whose at is too far ahead (the clock set back since) leaves too, and isn't remembered as signed off.
            var leaving = _walks.Where(entry => WalkEvents.Gone(entry.Value.Walk, now) || WalkEvents.Stale(entry.Value.Walk.At, now) || WalkEvents.Ahead(entry.Value.Walk.At, now)).Select(entry => entry.Key).ToList();
            foreach (var key in leaving)
            {
                if (WalkEvents.Gone(_walks[key].Walk, now) && !WalkEvents.Ahead(_walks[key].Walk.At, now))
                    _signedOff[key] = _walks[key].Walk.At;
                _walks.Remove(key);
            }
            var forgotten = _signedOff.Where(entry => now - entry.Value >= WalkEvents.SignedOffMemory || WalkEvents.Ahead(entry.Value, now)).Select(entry => entry.Key).ToList();
            foreach (var key in forgotten)
                _signedOff.Remove(key);

            var save = dropped.Count > 0 || idle.Count > 0 || leaving.Count > 0 || forgotten.Count > 0;
            if (changed || save)
                changedBoard(save);
        }
    }

    /// <summary>
    /// Whether a session is on this board, and the folder its own hook events last reported from (null when none
    /// said). The diff is read there; a page never names a folder.
    /// </summary>
    public (bool Known, string? Folder) FolderOf(string sessionId)
    {
        lock (_lock)
            return _sessions.ContainsKey(sessionId) ? (true, _folderOf.GetValueOrDefault(sessionId)) : (false, null);
    }

    /// <summary>
    /// Whether a session is on this board, the transcript its own hook events last named (null when none did) and the
    /// folder they last reported from. Its glance is read from that transcript; a page never names a path (#70).
    /// </summary>
    public (bool Known, string? Path, string? Folder) TranscriptOf(string sessionId)
    {
        lock (_lock)
        {
            return _sessions.ContainsKey(sessionId)
                ? (true, _transcriptOf.GetValueOrDefault(sessionId), _folderOf.GetValueOrDefault(sessionId))
                : (false, null, null);
        }
    }

    /// <summary>
    /// A session's last hook events, newest first, at most <see cref="RecentEventsLimit"/> (#51); null when Wren has had
    /// none from it, or has forgotten them.
    /// </summary>
    public IReadOnlyList<RecentEvent>? RecentEvents(string sessionId)
    {
        lock (_lock)
            return _recent.TryGetValue(sessionId, out var ring) ? ring.ToList() : null;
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
        // What it was doing before the restart is long over.
        _sessions[saved.Session.Id] = saved.Session with { LastKnown = true, Doing = null };
        _repoOf[saved.Session.Id] = saved.Repo;
        if (!string.IsNullOrWhiteSpace(saved.Folder))
            _folderOf[saved.Session.Id] = saved.Folder;
        if (!string.IsNullOrWhiteSpace(saved.Transcript))
            _transcriptOf[saved.Session.Id] = saved.Transcript;
    }

    // Applies one event under the lock: whether the board changed, and whether the change is one to save.
    private (bool Changed, bool Save) apply(SessionEvent sessionEvent) => apply(sessionEvent, _clock.GetUtcNow());

    private (bool Changed, bool Save) apply(SessionEvent sessionEvent, DateTimeOffset now)
    {
        var id = sessionEvent.SessionId!;
        var changed = _brokenSince is not null;
        _brokenSince = null;
        // Every event is kept, whether it touches the board or not: a stray card is explained by its neighbors too.
        remember(sessionEvent, now);

        // A card's headline is what Mike typed, not the system reminders the desktop app put in front of it.
        if (sessionEvent.HookEventName == "UserPromptSubmit")
            sessionEvent = sessionEvent with { Prompt = TurnPrompts.WithoutReminders(sessionEvent.Prompt) };
        // A background task's notice or another session's message delivered while Mike's own turn still runs is part of
        // that turn (#60): it changes nothing itself, and never hides the rest of his turn, its task list and its Stop.
        if (sessionEvent.HookEventName == "UserPromptSubmit" && TurnPrompts.IsQuiet(sessionEvent.Prompt) && insideMikesTurn(id))
            return (changed, false);
        // A quiet turn leaves the session, and its Asks held or timed out, as they were; a card only its SessionStart put
        // there goes, as that session has never been Mike's.
        if (inQuietTurn(sessionEvent))
        {
            // Another session's message is the newest turn: the card's last line says so, and nothing else moves.
            var peer = sessionEvent.HookEventName == "UserPromptSubmit" && TurnPrompts.IsPeerMessage(sessionEvent.Prompt);
            if (!_startedOnly.Remove(id))
            {
                if (!peer || !_sessions.TryGetValue(id, out var marked) || marked.LastTurnPeer)
                    return (changed, false);
                _sessions[id] = marked with { LastTurnPeer = true };
                return (true, true);
            }
            _sessions.Remove(id);
            _repoOf.Remove(id);
            _folderOf.Remove(id);
            _transcriptOf.Remove(id);
            _parentOf.Remove(id);
            _titleOf.Remove(id);
            return (true, true);
        }

        // Mike answered in the session: whatever it held for him there is settled. A timed-out question's card goes at
        // the session's next event, whatever it is.
        changed |= releaseAsks(id, held => settles(held, sessionEvent));
        changed |= forgetTimedOut(id);
        rememberWrapUp(sessionEvent);

        _sessions.TryGetValue(id, out var known);
        // A session still holding an Ask after this event stays Needs you, whatever else ran beside it.
        var stillAsking = _openAsks.Values.Any(held => held.View.SessionId == id && held.View.Kind == AskKind.Permission);
        var next = nextView(known, sessionEvent, now, stillAsking);
        if (next is not null)
        {
            _sessions[id] = next;
            _repoOf[id] = sessionEvent.Repo!;
            changed = true;
            if (sessionEvent.HookEventName != "SessionStart")
                _startedOnly.Remove(id);
            else if (known is null)
                _startedOnly.Add(id);

            if (!string.IsNullOrWhiteSpace(sessionEvent.Cwd))
                _folderOf[id] = sessionEvent.Cwd;
            if (!string.IsNullOrWhiteSpace(sessionEvent.TranscriptPath))
                _transcriptOf[id] = sessionEvent.TranscriptPath;

            if (sessionEvent.HookEventName == "StopFailure")
                _failures[id] = new FailureView(id, sessionEvent.Repo!, next.Branch, clip(sessionEvent.Error) ?? "unknown", next.LastMessage, now);
        }
        // What a known session is doing now isn't restored after a restart, so a PreToolUse needn't rewrite the saved board.
        return (changed, next is not null && !(sessionEvent.HookEventName == "PreToolUse" && known is not null));
    }

    // Whether a session is in the middle of a turn Mike started: on the board Working or Needs you, outside a quiet turn.
    private bool insideMikesTurn(string id) =>
        !_quiet.Contains(id) && _sessions.TryGetValue(id, out var session) && session.State is SessionState.Working or SessionState.NeedsYou;

    // Keeps one event in its session's recent events, newest first: its name, time and kind, never what it carried.
    private void remember(SessionEvent sessionEvent, DateTimeOffset at)
    {
        var id = sessionEvent.SessionId!;
        if (!_recent.TryGetValue(id, out var ring))
            _recent[id] = ring = [];
        ring.Insert(0, new RecentEvent(clip(sessionEvent.HookEventName)!, at, clip(sessionEvent.Source), clip(sessionEvent.AgentId), clip(sessionEvent.AgentType), clip(sessionEvent.ToolName)));
        if (ring.Count > RecentEventsLimit)
            ring.RemoveRange(RecentEventsLimit, ring.Count - RecentEventsLimit);
    }

    // Takes a session off the board, with everything kept for it but its recent events, which outlast it a while. Answers
    // whether an Ask's card went with it.
    private bool forget(string id)
    {
        _sessions.Remove(id);
        _repoOf.Remove(id);
        _folderOf.Remove(id);
        _transcriptOf.Remove(id);
        _failures.Remove(id);
        _wrapUpAsks.Remove(id);
        _quiet.Remove(id);
        _quietAgents.RemoveWhere(agent => agent.Session == id);
        _startedOnly.Remove(id);
        _parentOf.Remove(id);
        // Its title stays as long as its recent events do (#60), so a card that comes back is headed by it at once.
        return releaseAsks(id, _ => true) | forgetTimedOut(id);
    }

    // Whether a Working card's session has sat idle past the grace, by its file, with nothing of it open for Mike. The card
    // must have been Working that long too, so a prompt that lands before the desktop app says busy isn't undone.
    private bool idleFor(SessionView session, LivenessReport report, DateTimeOffset now) =>
        report.Status == LivenessStatus.Checked
        && session.State == SessionState.Working
        && now - session.StateSince >= IdleGrace
        && report.Sessions.TryGetValue(session.Id, out var live)
        && live is { Status: IdleStatus.Idle, StatusSince: { } since }
        && now - since >= IdleGrace
        && !_openAsks.Values.Any(held => held.View.SessionId == session.Id);

    // A session's parent from its desktop app record. Its hook session id is the live one whose file names the parent's
    // local_ id, else the one the parent's record keeps.
    private SessionParent? parentOf(string hostSessionId, LivenessReport report) =>
        _parents?.ParentOf(hostSessionId) is { } parent ? new SessionParent(report.ByHost(parent.HostSessionId)?.SessionId ?? parent.CliSessionId, parent.Title) : null;

    // Whether an event is part of a quiet turn (#50), and so leaves the board alone. A prompt opening one (TurnPrompts.IsQuiet)
    // starts it, for a session the board doesn't know too, so a scheduled run stays off. Its own thread's tools, task list
    // and Stop are left out, and so are the subagents it starts, to their end. A subagent of Mike's earlier turn is
    // applied as ever, so its count and its Asks stay true. Mike's next prompt ends it, and so does anything he has to see:
    // a permission ask, a failure or a session on the board ending, each applied as any turn's. The Stop doesn't end it: a
    // Stop hook that blocks has Claude carry on in the same turn, which stays quiet until the next prompt.
    private bool inQuietTurn(SessionEvent sessionEvent)
    {
        var id = sessionEvent.SessionId!;
        // A subagent's own events: left out only for one the quiet turn started. A permission ask from it still shows.
        if (sessionEvent.AgentId is { } agent && sessionEvent.HookEventName is "PreToolUse" or "PostToolUse" or "PostToolUseFailure" or "SubagentStart" or "SubagentStop")
        {
            var subagent = (id, agent);
            if (sessionEvent.HookEventName == "SubagentStart" && _quiet.Contains(id))
            {
                _quietAgents.Add(subagent);
                return true;
            }
            if (sessionEvent.HookEventName == "SubagentStop" && _quietAgents.Remove(subagent))
                return true;
            // A subagent of Mike's turn is applied, but never puts a quiet session the board doesn't know on it.
            return _quietAgents.Contains(subagent) || (_quiet.Contains(id) && !_sessions.ContainsKey(id));
        }
        switch (sessionEvent.HookEventName)
        {
            case "UserPromptSubmit":
                var quiet = TurnPrompts.IsQuiet(sessionEvent.Prompt);
                if (quiet)
                    _quiet.Add(id);
                else
                    _quiet.Remove(id);
                return quiet;
            // A SessionStart in a quiet turn is an auto-compact partway through it.
            case "PreToolUse" or "PostToolUse" or "PostToolUseFailure" or "SubagentStart" or "SubagentStop" or "Stop" or "SessionStart":
                return _quiet.Contains(id);
            case "SessionEnd":
                _quietAgents.RemoveWhere(subagent => subagent.Session == id);
                // A quiet session the board doesn't know (a scheduled run) ending stays off it; a known one shows ended.
                return _quiet.Remove(id) && !_sessions.ContainsKey(id);
            case "PermissionRequest" or "StopFailure":
            case "Notification" when sessionEvent.NotificationType == "permission_prompt":
                _quiet.Remove(id);
                return false;
            default:
                return false;
        }
    }

    // Whether an event from a held Ask's session settles it. Threads (the session's own, each subagent's) are told
    // apart: a newer ask settles only the older one on its own thread, and a tool that ran, or failed, settles only
    // the Ask for that same call (same thread, tool and input), never a parallel call that needed no asking.
    //
    // A question is held while the session's own thread is stopped, so its next prompt, or a tool of its own running or
    // failing, or asking permission, means Mike answered there; a background subagent's tools and permission requests
    // don't: it carries on while the main thread waits on Mike.
    //
    // The other way round, a subagent's permission Ask outlives the main thread's turn: a background subagent stays
    // blocked on it while the main thread stops, fails or takes the next prompt. Only that subagent finishing, or the
    // session ending, settles it there. The board still shows it, on its repo's row, until then.
    private static bool settles(HeldAsk held, SessionEvent sessionEvent) => held.View.Kind == AskKind.Question
        ? sessionEvent.HookEventName switch
        {
            "UserPromptSubmit" or "PostToolUse" or "PostToolUseFailure" or "PermissionRequest" => sessionEvent.AgentId is null,
            { } name => SettledInSession.Contains(name),
            _ => false,
        }
        : sessionEvent.HookEventName switch
    {
        "PermissionRequest" => sessionEvent.AgentId == held.AgentId,
        "PostToolUse" or "PostToolUseFailure" => sessionEvent.AgentId == held.AgentId && sessionEvent.ToolName == held.ToolName
            && sameInput(held.ToolInput, sessionEvent.ToolInput),
        "SubagentStop" => held.AgentId is not null && sessionEvent.AgentId == held.AgentId,
        "SessionEnd" => true,
        { } name => held.AgentId is null && SettledInSession.Contains(name),
        _ => false,
    };

    private static bool sameInput(JsonElement? held, JsonElement? ran) =>
        held is { } before && ran is { } after ? JsonElement.DeepEquals(before, after) : held is null && ran is null;

    // Closes a session's open Asks that match, with no decision. Answers whether any was closed.
    private bool releaseAsks(string sessionId, Func<HeldAsk, bool> matches)
    {
        var released = _openAsks.Values.Where(held => held.View.SessionId == sessionId && matches(held)).ToList();
        foreach (var held in released)
            closeAsk(held.View.Id, AskState.Released, null);
        return released.Count > 0;
    }

    // Moves an open Ask to closed and tells its hook. A question that timed out keeps its card, with no buttons. Called
    // under the lock; the caller says the board changed.
    private void closeAsk(string askId, AskState state, string? answer)
    {
        var held = _openAsks[askId];
        _openAsks.Remove(askId);
        _closedAsks[askId] = (state, _clock.GetUtcNow());
        if (state == AskState.TimedOut && held.View.Kind == AskKind.Question)
            _timedOutQuestions[askId] = (held.View with { State = AskState.TimedOut, Buttons = [] }, held.Repo);
        held.Answer.TrySetResult(answer);
    }

    // Drops a session's timed-out question cards. Answers whether any was dropped.
    private bool forgetTimedOut(string sessionId)
    {
        var stale = _timedOutQuestions.Where(entry => entry.Value.View.SessionId == sessionId).Select(entry => entry.Key).ToList();
        foreach (var id in stale)
            _timedOutQuestions.Remove(id);
        return stale.Count > 0;
    }

    // Keeps the latest ask the session's own thread put in the next-step box this turn; a turn ending forgets it. A
    // later wrap_up with no ask replaces an earlier one's.
    private void rememberWrapUp(SessionEvent sessionEvent)
    {
        var id = sessionEvent.SessionId!;
        if (sessionEvent.HookEventName is { } name && SettledInSession.Contains(name))
        {
            _wrapUpAsks.Remove(id);
            return;
        }
        if (sessionEvent is not { HookEventName: "PostToolUse", ToolName: WrapUpTool, AgentId: null })
            return;
        var ask = sessionEvent.ToolInput is { ValueKind: JsonValueKind.Object } input && input.TryGetProperty("ask", out var field)
            && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (string.IsNullOrWhiteSpace(ask))
            _wrapUpAsks.Remove(id);
        else
            _wrapUpAsks[id] = ask;
    }

    // Whether an event may put a session the board doesn't know on it (#60). A session Mike only clicked in the desktop app
    // sends tools on its own thread with no turn running, so its tools, its subagents and a compact (which only happens
    // mid-turn) update a card that is there and never add one. A turn ending, a prompt, an ask or a new session does.
    private static bool addsSession(SessionEvent sessionEvent) => sessionEvent.HookEventName switch
    {
        "PreToolUse" or "PostToolUse" or "PostToolUseFailure" or "SubagentStart" or "SubagentStop" => false,
        "SessionStart" => sessionEvent.Source != "compact",
        _ => true,
    };

    // What one event does to a session; null when it doesn't touch the board.
    private static SessionView? nextView(SessionView? known, SessionEvent sessionEvent, DateTimeOffset now, bool stillAsking = false)
    {
        if (known is null && !addsSession(sessionEvent))
            return null;
        var current = known ?? new SessionView(sessionEvent.SessionId!, "", null, SessionState.YourTurn, now, now, false, null, null, null, null, 0);
        SessionView next;
        switch (sessionEvent.HookEventName)
        {
            case "SessionStart":
                // A new session waits for its first prompt; an auto-compact happens mid-turn. A resume is the desktop app
                // relaunching a session Mike only clicked on, so it adds nothing and revives nothing: the session's next
                // real event brings it back.
                if (sessionEvent.Source == "resume")
                    return null;
                var started = known is null
                    ? sessionEvent.Source == "compact" ? SessionState.Working : SessionState.YourTurn
                    : known.State == SessionState.Ended ? SessionState.YourTurn : known.State;
                next = current with { State = started };
                break;
            case "UserPromptSubmit":
                // A prompt that was only system reminders keeps the prompt Mike last typed. His first one titles the card for good.
                var typed = clip(TurnPrompts.WithoutTags(sessionEvent.Prompt));
                next = current with
                {
                    State = SessionState.Working,
                    LastPrompt = typed ?? current.LastPrompt,
                    FirstPrompt = current.FirstPrompt ?? TurnPrompts.FirstSentence(typed),
                    LastTurnPeer = typed is null && current.LastTurnPeer,
                    Request = null,
                    Doing = null,
                };
                break;
            case "Stop":
                next = current with { State = SessionState.YourTurn, LastMessage = clip(sessionEvent.LastAssistantMessage), Request = null, Doing = null };
                break;
            case "StopFailure":
                var failure = clip(sessionEvent.LastAssistantMessage) ?? textOf(sessionEvent.ErrorDetails) ?? clip(sessionEvent.Error);
                next = current with { State = SessionState.YourTurn, LastMessage = failure, Request = null, Doing = null };
                break;
            case "PreToolUse":
                // A tool is starting on the session's own thread: the Edge says what it is. A subagent's tools are its own.
                if (sessionEvent.AgentId is not null || sessionEvent.ToolName is null)
                    return null;
                next = current with
                {
                    State = known is null ? SessionState.Working : current.State,
                    Doing = new SessionDoing(clip(sessionEvent.ToolName)!, targetOf(sessionEvent.ToolName, sessionEvent.ToolInput, sessionEvent.Cwd), now),
                    DoingKnown = true,
                };
                break;
            case "PermissionRequest":
                next = current with { State = SessionState.NeedsYou, Request = new PermissionAsk(clip(sessionEvent.ToolName), detailOf(sessionEvent.ToolName, sessionEvent.ToolInput)) };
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
                var tasks = TaskLists.Apply(current.Tasks, sessionEvent.ToolName, sessionEvent.ToolInput);
                next = stillAsking ? current with { Tasks = tasks, Doing = null } : current with
                {
                    State = known is null || known.State == SessionState.NeedsYou ? SessionState.Working : known.State,
                    Request = null,
                    Tasks = tasks,
                    Doing = null,
                };
                break;
            case "PostToolUseFailure":
                // A tool ran and failed: any permission prompt was answered, as after PostToolUse. A subagent's says
                // nothing about the session's own state.
                if (sessionEvent.AgentId is not null)
                    return null;
                next = stillAsking ? current with { Doing = null } : current with
                {
                    State = known is null || known.State == SessionState.NeedsYou ? SessionState.Working : known.State,
                    Request = null,
                    Doing = null,
                };
                break;
            case "SessionEnd":
                next = current with { State = SessionState.Ended, Request = null, Subagents = 0, Doing = null };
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

    // The command, file or address a tool would act on: the part Mike needs to decide on. A question Claude asks him is
    // its header and question (#52).
    private static string? detailOf(string? tool, JsonElement? input)
    {
        if (tool == AskKeys.UserQuestionTool)
            return clip(AskKeys.UserQuestionOf(input).Text);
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

    /// <summary>How long a command's first line may be on the Edge, with its "…".</summary>
    public const int DoingLimit = 60;

    // What a starting tool acts on, for the Edge: a command's first line, or a file relative to the session's folder (just
    // its name when it is elsewhere); null for any other tool.
    private static string? targetOf(string toolName, JsonElement? input, string? folder)
    {
        if (input is not { ValueKind: JsonValueKind.Object } value)
            return null;
        string? field(string name) => value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
        switch (toolName)
        {
            case "Bash" or "PowerShell":
                var line = field("command")?.Split('\n', 2)[0].Trim();
                if (string.IsNullOrEmpty(line))
                    return null;
                return line.Length <= DoingLimit ? line : string.Concat(line.AsSpan(0, DoingLimit - 1), "…");
            case "Edit" or "Write" or "MultiEdit" or "Read" or "NotebookEdit":
                var file = field("file_path") ?? field("notebook_path");
                return string.IsNullOrWhiteSpace(file) ? null : RelativeFile(file, folder);
            default:
                return null;
        }
    }

    /// <summary>
    /// A file as a card or a glance names it: relative to the session's folder, with forward slashes, or just its name
    /// when it is elsewhere.
    /// </summary>
    internal static string RelativeFile(string file, string? folder)
    {
        var normal = file.Replace('\\', '/');
        if (!string.IsNullOrWhiteSpace(folder))
        {
            var root = folder.Replace('\\', '/').TrimEnd('/') + "/";
            if (normal.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return clip(normal[root.Length..])!;
        }
        return clip(normal[(normal.LastIndexOf('/') + 1)..])!;
    }

    // A field documented loosely: a string as it is, anything else as its JSON.
    private static string? textOf(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => clip(value.Value.GetString()),
        null or JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => clip(value.Value.GetRawText()),
    };

    // The start of a session's last prompt, for its Asks.
    private string? promptOf(string sessionId) => AskKeys.PromptOf(_sessions.TryGetValue(sessionId, out var session) ? session.LastPrompt : null);

    private static string? clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        return trimmed.Length <= TextLimit ? trimmed : string.Concat(trimmed.AsSpan(0, TextLimit), "…");
    }

    private static (string Repo, int Issue, string Phase) keyOf(string repo, WalkView walk) => (repo, walk.Issue, walk.Phase);

    private void changedBoard(bool save)
    {
        if (save)
        {
            _store?.Save(new SavedBoard(
                _sessions.Values.Select(session => new SavedSession(_repoOf[session.Id], session, _folderOf.GetValueOrDefault(session.Id), _transcriptOf.GetValueOrDefault(session.Id))).ToList(),
                _walks.Values.Select(entry => new SavedWalk(entry.Repo, entry.Walk)).ToList(),
                _signedOff.Select(entry => new SavedSignOff(entry.Key.Repo, entry.Key.Issue, entry.Key.Phase, entry.Value)).ToList()));
        }
        var board = view();
        foreach (var subscriber in _subscribers)
            subscriber.Writer.TryWrite(board);
    }

    private BoardView view()
    {
        // A repo has a row when it has a session or a walk; its name as its first session, else its first walk, gave it.
        var names = _sessions.Values.Select(session => _repoOf[session.Id])
            .Concat(_walks.Values.Select(entry => entry.Repo))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var repos = names
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new RepoRow(
                name,
                _sessions.Values.Where(session => same(_repoOf[session.Id], name))
                    .OrderBy(session => session.Id, StringComparer.Ordinal)
                    .Select(session => session with { Parent = _parentOf.GetValueOrDefault(session.Id), Title = _titleOf.GetValueOrDefault(session.Id) ?? session.FirstPrompt })
                    .ToList(),
                _openAsks.Values.Select(held => (held.View, held.Repo))
                    .Concat(_timedOutQuestions.Values)
                    .Where(ask => same(ask.Repo, name))
                    .Select(ask => ask.View)
                    .OrderBy(ask => ask.OpenedAt)
                    .ThenBy(ask => ask.Id, StringComparer.Ordinal)
                    .ToList(),
                _walks.Values.Where(entry => same(entry.Repo, name))
                    .Select(entry => entry.Walk)
                    .OrderBy(walk => walk.Issue)
                    .ThenBy(walk => walk.Phase, StringComparer.Ordinal)
                    .ToList()))
            .ToList();
        var failures = _failures.Values.OrderBy(failure => failure.At).ToList();
        var source = _brokenSince is { } broken ? new SourceView(SourceStatus.Broken, broken)
            : _degradedSince is { } degraded ? new SourceView(SourceStatus.Degraded, degraded)
            : new SourceView(SourceStatus.Ok, null);
        return new BoardView(repos, failures, source);
    }

    // GitHub names are not case sensitive.
    private static bool same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // A walk's key: its repo in any case, its issue, and its phase exactly.
    private sealed class WalkKeys : IEqualityComparer<(string Repo, int Issue, string Phase)>
    {
        public static readonly WalkKeys Instance = new();

        public bool Equals((string Repo, int Issue, string Phase) x, (string Repo, int Issue, string Phase) y) =>
            same(x.Repo, y.Repo) && x.Issue == y.Issue && string.Equals(x.Phase, y.Phase, StringComparison.Ordinal);

        public int GetHashCode((string Repo, int Issue, string Phase) key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Repo), key.Issue, StringComparer.Ordinal.GetHashCode(key.Phase));
    }

    // An open Ask and the hook waiting on it. The answer completes once, when the Ask closes, under the lock: its
    // continuations run asynchronously, so the waiting endpoint never carries on inside the lock.
    private sealed record HeldAsk(AskView View, string Repo, string? AgentId, string? ToolName, JsonElement? ToolInput)
    {
        public TaskCompletionSource<string?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
