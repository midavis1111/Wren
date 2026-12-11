using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Wren.Server;

/// <summary>Whether a process check ran, and what it found.</summary>
public enum LivenessStatus
{
    /// <summary>The check is turned off: sessions leave the board by time only, and that's expected.</summary>
    Off,

    /// <summary>The check ran: <see cref="LivenessReport.Alive"/> lists every session whose process is running.</summary>
    Checked,

    /// <summary>The check couldn't read its files: sessions leave by time only, and Ops shows the source degraded.</summary>
    Unreadable,
}

/// <summary>The desktop app's own word for a session, from its session file (#51).</summary>
public enum IdleStatus
{
    /// <summary>The file says neither idle nor busy, or has no status: never read as idle.</summary>
    Unknown,

    /// <summary>The session is waiting: the desktop app says no turn is running.</summary>
    Idle,

    /// <summary>A turn is running.</summary>
    Busy,
}

/// <summary>One live session as its session file describes it.</summary>
/// <param name="SessionId">The hook payload's session id.</param>
/// <param name="Status">The file's <c>status</c>.</param>
/// <param name="StatusSince">The file's <c>statusUpdatedAt</c>; null when it has none.</param>
/// <param name="HostSessionId">The file's <c>hostSessionId</c>: the desktop app's <c>local_…</c> id; null outside the app.</param>
public sealed record LiveSession(string SessionId, IdleStatus Status, DateTimeOffset? StatusSince, string? HostSessionId);

/// <summary>One process check's result.</summary>
/// <param name="Status">Whether it ran.</param>
/// <param name="Alive">The session ids whose process is running; empty unless the check ran.</param>
public sealed record LivenessReport(LivenessStatus Status, IReadOnlySet<string> Alive)
{
    /// <summary>What each live session's file says, by session id; empty unless the check ran and read them.</summary>
    public IReadOnlyDictionary<string, LiveSession> Sessions { get; init; } = new Dictionary<string, LiveSession>();

    /// <summary>The check is turned off.</summary>
    public static LivenessReport Off { get; } = new(LivenessStatus.Off, new HashSet<string>());

    /// <summary>The check couldn't read its files.</summary>
    public static LivenessReport Unreadable { get; } = new(LivenessStatus.Unreadable, new HashSet<string>());

    /// <summary>The check ran and found these sessions alive, with nothing more known about them.</summary>
    public static LivenessReport Of(IEnumerable<string> alive) => new(LivenessStatus.Checked, alive.ToHashSet(StringComparer.Ordinal));

    /// <summary>The check ran and found these sessions alive, as their files describe them.</summary>
    public static LivenessReport From(IEnumerable<LiveSession> live)
    {
        var sessions = new Dictionary<string, LiveSession>(StringComparer.Ordinal);
        foreach (var session in live)
            sessions[session.SessionId] = session;
        return new(LivenessStatus.Checked, sessions.Keys.ToHashSet(StringComparer.Ordinal)) { Sessions = sessions };
    }

    /// <summary>The live session whose desktop app id is <paramref name="hostSessionId"/>, or null.</summary>
    public LiveSession? ByHost(string hostSessionId) =>
        Sessions.Values.FirstOrDefault(session => string.Equals(session.HostSessionId, hostSessionId, StringComparison.Ordinal));
}

/// <summary>Which sessions' processes are still running. Swappable through the builder hook for tests.</summary>
public interface ISessionLiveness
{
    /// <summary>Checks now.</summary>
    LivenessReport Check();
}

/// <summary>No process check: used when <c>Wren:Ops:CheckProcesses</c> is false.</summary>
public sealed class NoLivenessCheck : ISessionLiveness
{
    /// <inheritdoc />
    public LivenessReport Check() => LivenessReport.Off;
}

/// <summary>
/// Reads Claude Code's per-session files (<c>~/.claude/sessions/&lt;pid&gt;.json</c>, each with <c>pid</c> and
/// <c>sessionId</c>) and keeps the sessions whose process is still running, with what else each file says: its idle
/// status, since when, and its desktop app id (#51). The files are undocumented, so anything unexpected (no folder, a
/// file that won't read or has changed shape) reports Unreadable rather than every session dead; a status Wren doesn't
/// know is unknown, never idle.
/// </summary>
public sealed class ClaudeSessionFiles : ISessionLiveness
{
    private readonly string _folder;

    /// <summary>Reads the sessions folder under <c>CLAUDE_CONFIG_DIR</c>, or <c>~/.claude</c>.</summary>
    public ClaudeSessionFiles()
        : this(Path.Combine(claudeFolder(), "sessions"))
    {
    }

    /// <summary>Reads the given sessions folder (tests point it at their own).</summary>
    public ClaudeSessionFiles(string folder) => _folder = folder;

    /// <inheritdoc />
    public LivenessReport Check()
    {
        try
        {
            if (!Directory.Exists(_folder))
                return LivenessReport.Unreadable;

            var alive = new List<LiveSession>();
            foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
            {
                var (processId, session) = read(file);
                if (session is not null)
                {
                    if (isRunning(processId))
                        alive.Add(session);
                    continue;
                }

                // A file that won't read: a crashed process leaves one cut off mid-write, which is harmless. Only
                // when a running process's file won't read can't Wren tell whether that session is alive.
                if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out var namedProcess) || isRunning(namedProcess))
                    return LivenessReport.Unreadable;
            }
            return LivenessReport.From(alive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return LivenessReport.Unreadable;
        }
    }

    // A file's pid and what it says of its session; a null session when it won't read or has changed shape.
    private static (int ProcessId, LiveSession? Session) read(string file)
    {
        try
        {
            // Claude Code can leave a file padded with NULs after a rewrite.
            using var json = JsonDocument.Parse(File.ReadAllText(file).TrimEnd('\0', ' ', '\r', '\n'));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out var processId)
                && root.TryGetProperty("sessionId", out var session) && session.ValueKind == JsonValueKind.String)
                return (processId, new LiveSession(session.GetString()!, statusOf(root), sinceOf(root), stringOf(root, "hostSessionId")));
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // Treated as a file that won't read.
        }
        return (0, null);
    }

    private static IdleStatus statusOf(JsonElement root) => stringOf(root, "status") switch
    {
        "idle" => IdleStatus.Idle,
        "busy" => IdleStatus.Busy,
        _ => IdleStatus.Unknown,
    };

    // statusUpdatedAt, in epoch milliseconds.
    private static DateTimeOffset? sinceOf(JsonElement root) =>
        root.TryGetProperty("statusUpdatedAt", out var at) && at.TryGetInt64(out var milliseconds)
            && milliseconds is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;

    private static string? stringOf(JsonElement root, string name) =>
        root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString() : null;

    private static string claudeFolder()
    {
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return string.IsNullOrWhiteSpace(config)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
            : config;
    }

    private static bool isRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // Claude sessions run as Mike, so a process Wren may not open has a reused pid and isn't one of them.
            return false;
        }
    }
}
