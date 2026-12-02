using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Wren.Server;

/// <summary>A session's state on the board.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SessionState>))]
public enum SessionState
{
    /// <summary>Claude is busy on the session's turn.</summary>
    [JsonStringEnumMemberName("working")]
    Working,

    /// <summary>Claude has finished and the session waits for Mike's next message.</summary>
    [JsonStringEnumMemberName("yourTurn")]
    YourTurn,
}

/// <summary>
/// One session event as the hook posts it: the Claude Code hook payload (snake_case, as the hooks docs name
/// its fields) plus the repo and branch the hook works out with git. Fields Ops doesn't use are ignored.
/// </summary>
/// <param name="SessionId">The hook payload's <c>session_id</c>: the session's key on the board.</param>
/// <param name="HookEventName">The hook payload's <c>hook_event_name</c>, such as UserPromptSubmit or Stop.</param>
/// <param name="Repo">The repo as owner/name, from the folder's origin remote.</param>
/// <param name="Branch">The checked-out branch; empty on a detached HEAD.</param>
public sealed record SessionEvent(string? SessionId, string? HookEventName, string? Repo, string? Branch);

/// <summary>The whole board as a page gets it: one row per repo, sorted by repo name.</summary>
/// <param name="Repos">The repo rows.</param>
public sealed record BoardView(IReadOnlyList<RepoRow> Repos);

/// <summary>One repo and the sessions running in it, sorted by session id.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Sessions">Its sessions.</param>
public sealed record RepoRow(string Repo, IReadOnlyList<SessionView> Sessions);

/// <summary>One session on the board.</summary>
/// <param name="Id">The hook payload's session id.</param>
/// <param name="Branch">Its branch; empty on a detached HEAD.</param>
/// <param name="State">Its state.</param>
/// <param name="StateSince">When it entered that state, by the server's clock.</param>
public sealed record SessionView(string Id, string Branch, SessionState State, DateTimeOffset StateSince);

/// <summary>
/// The in-memory board of known sessions, keyed by the hook payload's session id. Fed by the events endpoint;
/// every open page subscribes and gets the whole board on each change.
/// </summary>
public sealed class SessionBoard(TimeProvider clock)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SessionView> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _repoOf = new(StringComparer.Ordinal);
    private readonly List<Channel<BoardView>> _subscribers = [];

    /// <summary>
    /// Applies one event. Returns false when the event isn't one Ops uses yet, which leaves the board as it was.
    /// </summary>
    public bool Apply(SessionEvent sessionEvent)
    {
        var state = sessionEvent.HookEventName switch
        {
            "UserPromptSubmit" => SessionState.Working,
            "Stop" => SessionState.YourTurn,
            _ => (SessionState?)null,
        };
        if (state is null)
            return false;

        lock (_lock)
        {
            var id = sessionEvent.SessionId!;
            var now = clock.GetUtcNow();
            // The time in state starts again only when the state changes.
            var since = _sessions.TryGetValue(id, out var known) && known.State == state ? known.StateSince : now;
            _sessions[id] = new SessionView(id, sessionEvent.Branch ?? "", state.Value, since);
            _repoOf[id] = sessionEvent.Repo!;
            publish(view());
        }
        return true;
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

    private void publish(BoardView board)
    {
        foreach (var subscriber in _subscribers)
            subscriber.Writer.TryWrite(board);
    }

    private BoardView view() => new(_sessions.Values
        .GroupBy(session => _repoOf[session.Id], StringComparer.OrdinalIgnoreCase)
        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => new RepoRow(group.Key, group.OrderBy(session => session.Id, StringComparer.Ordinal).ToList()))
        .ToList());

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
