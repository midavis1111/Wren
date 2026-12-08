using System.Text.Json;

namespace Wren.Server;

/// <summary>One session as saved: its repo and everything the board shows for it.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Session">The session.</param>
/// <param name="Folder">The folder its hook events last reported from, where its diff is read; null when none said.</param>
public sealed record SavedSession(string Repo, SessionView Session, string? Folder = null);

/// <summary>
/// Saves the board to <c>ops-board.json</c> in the data folder on every change, and reads it back at start, so a
/// restart doesn't blank Ops. A server file, not browser storage, so every window gets the same board.
/// </summary>
public sealed class BoardStore(OpsOptions options, ILogger<BoardStore> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(options.DataFolder, "ops-board.json");

    /// <summary>The saved sessions; none when the file is missing or can't be read.</summary>
    public IReadOnlyList<SavedSession> Load()
    {
        try
        {
            if (!File.Exists(_path))
                return [];
            var saved = JsonSerializer.Deserialize<List<SavedSession>>(File.ReadAllText(_path), Json) ?? [];
            return saved.Where(entry => entry?.Session?.Id is not null && entry.Repo is not null).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            logger.LogWarning(exception, "Couldn't read the saved Ops board at {Path}; starting empty", _path);
            return [];
        }
    }

    /// <summary>Replaces the saved board. A failed save is logged and the board carries on in memory.</summary>
    public void Save(IReadOnlyList<SavedSession> sessions)
    {
        try
        {
            Directory.CreateDirectory(options.DataFolder);
            // Written beside the file, then moved over it, so a crash mid-write never leaves half a board.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(sessions, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't save the Ops board to {Path}", _path);
        }
    }
}
