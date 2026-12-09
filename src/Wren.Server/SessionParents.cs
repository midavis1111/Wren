using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wren.Server;

/// <summary>The session that started a nested session (#51), as the board shows it.</summary>
/// <param name="Id">The parent's hook session id, so its card can be found; null when it can't be worked out.</param>
/// <param name="Title">The parent's title in the desktop app; null when its record has none.</param>
public sealed record SessionParent(string? Id, string? Title);

/// <summary>What the desktop app's record of a session says started it.</summary>
/// <param name="HostSessionId">The parent's <c>local_…</c> id.</param>
/// <param name="CliSessionId">The parent record's <c>cliSessionId</c>; null when its record is missing or has none.</param>
/// <param name="Title">The parent record's <c>title</c>; null when its record is missing or has none.</param>
public sealed record AppParent(string HostSessionId, string? CliSessionId, string? Title);

/// <summary>Finds the session that started another, from the desktop app's records. Swappable through the builder hook for tests.</summary>
public interface ISessionParents
{
    /// <summary>
    /// The parent of the session the desktop app knows as <paramref name="hostSessionId"/>; null when it has none, or its
    /// record is missing or won't read.
    /// </summary>
    AppParent? ParentOf(string hostSessionId);

    /// <summary>
    /// The title the desktop app's session list shows for <paramref name="hostSessionId"/> (#53), its stage prefix taken off;
    /// null when its record is missing, won't read or has none.
    /// </summary>
    string? TitleOf(string hostSessionId);
}

/// <summary>
/// Reads the desktop app's per-session records, <c>%LOCALAPPDATA%\Claude-Data\&lt;profile&gt;\claude-code-sessions\&lt;account&gt;\&lt;org&gt;\local_&lt;id&gt;.json</c>:
/// a record's <c>spawnedFrom.sessionId</c> is the <c>local_…</c> id of the session that started it, and that one's own
/// record has its <c>title</c> and <c>cliSessionId</c>. The records are undocumented, so a missing folder, a file that
/// won't read or a changed shape means no parent, never an error.
/// </summary>
public sealed partial class ClaudeAppSessions : ISessionParents
{
    private readonly string _root;

    /// <summary>Reads the desktop app's data folder under <c>%LOCALAPPDATA%</c>.</summary>
    public ClaudeAppSessions()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data"))
    {
    }

    /// <summary>Reads the given data folder (tests point it at their own).</summary>
    public ClaudeAppSessions(string root) => _root = root;

    /// <inheritdoc />
    public AppParent? ParentOf(string hostSessionId)
    {
        if (read(hostSessionId) is not { } child
            || !child.TryGetProperty("spawnedFrom", out var spawnedFrom) || spawnedFrom.ValueKind != JsonValueKind.Object
            || stringOf(spawnedFrom, "sessionId") is not { } parentId || !HostId().IsMatch(parentId))
            return null;
        var parent = read(parentId);
        return new AppParent(parentId, parent is { } found ? stringOf(found, "cliSessionId") : null, parent is { } titled ? stringOf(titled, "title") : null);
    }

    /// <inheritdoc />
    public string? TitleOf(string hostSessionId) =>
        read(hostSessionId) is { } record && stringOf(record, "title") is { } title ? WithoutStage(title) : null;

    /// <summary>
    /// A title without the stage Mike's sessions put in front of it (<c>🟡 IP 2/7 - </c>, <c>👀 WATCH 12/10 - </c>,
    /// <c>🟢 DONE - </c>): the stage moves every few steps, and the card's state badge already shows where it is. Only a
    /// known stage word behind one symbol counts, so any other title with a dash in it stays whole.
    /// </summary>
    public static string WithoutStage(string title)
    {
        var shown = StagePrefix().Replace(title, "", 1).Trim();
        return shown.Length > 0 ? shown : title.Trim();
    }

    [GeneratedRegex(@"^\s*\S{1,3}\s+(?:PLAN|IP|REVIEW|WALK|STG|MAIN|MASTER|ADMIN|PROD|WATCH|DONE|HOLD|WAIT)(?:\s+\d{1,3}/\d{1,3})?\s+-\s+", RegexOptions.CultureInvariant)]
    private static partial Regex StagePrefix();

    // A session's record, by its local_ id; null when it is missing or won't read. The id names the file, so only one
    // shaped like the app's is looked for. A record kept in two folders (a backup beside the live one): the newest.
    private JsonElement? read(string hostSessionId)
    {
        if (!HostId().IsMatch(hostSessionId))
            return null;
        try
        {
            if (!Directory.Exists(_root))
                return null;
            var file = Directory.EnumerateDirectories(_root)
                .Select(profile => Path.Combine(profile, "claude-code-sessions"))
                .Where(Directory.Exists)
                .SelectMany(Directory.EnumerateDirectories)
                .SelectMany(Directory.EnumerateDirectories)
                .Select(org => new FileInfo(Path.Combine(org, $"{hostSessionId}.json")))
                .Where(info => info.Exists)
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .FirstOrDefault();
            if (file is null)
                return null;
            using var json = JsonDocument.Parse(File.ReadAllText(file.FullName));
            return json.RootElement.ValueKind == JsonValueKind.Object ? json.RootElement.Clone() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? stringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString() : null;

    [GeneratedRegex("^local_[0-9A-Za-z-]{1,64}$")]
    private static partial Regex HostId();
}
