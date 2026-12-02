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

/// <summary>One process check's result.</summary>
/// <param name="Status">Whether it ran.</param>
/// <param name="Alive">The session ids whose process is running; empty unless the check ran.</param>
public sealed record LivenessReport(LivenessStatus Status, IReadOnlySet<string> Alive)
{
    /// <summary>The check is turned off.</summary>
    public static LivenessReport Off { get; } = new(LivenessStatus.Off, new HashSet<string>());

    /// <summary>The check couldn't read its files.</summary>
    public static LivenessReport Unreadable { get; } = new(LivenessStatus.Unreadable, new HashSet<string>());

    /// <summary>The check ran and found these sessions alive.</summary>
    public static LivenessReport Of(IEnumerable<string> alive) => new(LivenessStatus.Checked, alive.ToHashSet(StringComparer.Ordinal));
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
/// <c>sessionId</c>) and keeps the sessions whose process is still running. The files are undocumented, so
/// anything unexpected (no folder, a file that won't read or has changed shape) reports Unreadable rather than
/// every session dead.
/// </summary>
public sealed class ClaudeSessionFiles : ISessionLiveness
{
    private readonly string _folder;

    /// <summary>Reads the sessions folder under <c>CLAUDE_CONFIG_DIR</c>, or <c>~/.claude</c>.</summary>
    public ClaudeSessionFiles()
    {
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var root = string.IsNullOrWhiteSpace(config)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
            : config;
        _folder = Path.Combine(root, "sessions");
    }

    /// <inheritdoc />
    public LivenessReport Check()
    {
        try
        {
            if (!Directory.Exists(_folder))
                return LivenessReport.Unreadable;

            var alive = new List<string>();
            foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var processId)
                    || !root.TryGetProperty("sessionId", out var session) || session.ValueKind != JsonValueKind.String)
                    return LivenessReport.Unreadable;

                if (isRunning(processId))
                    alive.Add(session.GetString()!);
            }
            return LivenessReport.Of(alive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return LivenessReport.Unreadable;
        }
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
    }
}
