using System.Text.Json;

namespace Wren.Server;

/// <summary>One session as saved: its repo and everything the board shows for it.</summary>
/// <param name="Repo">The repo as owner/name.</param>
/// <param name="Session">The session.</param>
/// <param name="Folder">The folder its hook events last reported from, where its diff is read; null when none said.</param>
/// <param name="Transcript">The transcript its hook events last named, where its glance is read (#70); null when none did.</param>
public sealed record SavedSession(string Repo, SessionView Session, string? Folder = null, string? Transcript = null);

/// <summary>The board as saved: its sessions, its walks (#49), and the signed-off walks it still remembers.</summary>
/// <param name="Sessions">Every session.</param>
/// <param name="Walks">Every walk.</param>
/// <param name="SignedOff">Signed-off walks that have left the board; none in a file saved before they were.</param>
public sealed record SavedBoard(IReadOnlyList<SavedSession> Sessions, IReadOnlyList<SavedWalk> Walks, IReadOnlyList<SavedSignOff>? SignedOff = null);

/// <summary>
/// Saves the board to <c>ops-board.json</c> in the data folder on every change, and reads it back at start, so a
/// restart doesn't blank Ops. A server file, not browser storage, so every window gets the same board.
/// </summary>
public sealed class BoardStore(OpsOptions options, ILogger<BoardStore> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(options.DataFolder, "ops-board.json");

    /// <summary>
    /// The saved board; empty when the file is missing or can't be read. A file saved before walks were is a plain list
    /// of sessions, and still loads; one saved before signed-off walks were loads with none. Sessions, walks and signed-off
    /// walks are read apart: any part Wren can't read loses only that part.
    /// </summary>
    public SavedBoard Load()
    {
        JsonElement root;
        try
        {
            if (!File.Exists(_path))
                return new SavedBoard([], []);
            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            root = document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(exception, "Couldn't read the saved Ops board at {Path}; starting empty", _path);
            return new SavedBoard([], []);
        }

        var sessions = read<SavedSession>(root.ValueKind == JsonValueKind.Array ? root : property(root, "sessions"), "sessions");
        var walks = read<SavedWalk>(property(root, "walks"), "walks");
        var signedOff = read<SavedSignOff>(property(root, "signedOff"), "signed-off walks");
        return new SavedBoard(
            sessions.Where(entry => entry?.Session?.Id is not null && entry.Repo is not null).ToList(),
            walks.Where(entry => entry?.Walk?.Phase is not null && entry.Repo is not null).ToList(),
            signedOff.Where(entry => entry?.Repo is not null && entry.Phase is not null).ToList());
    }

    // A field of the saved board, when it is an object that has one.
    private static JsonElement? property(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var field) ? field : null;

    private List<T> read<T>(JsonElement? saved, string what)
    {
        if (saved is not { ValueKind: JsonValueKind.Array } list)
            return [];
        try
        {
            return list.Deserialize<List<T>>(Json) ?? [];
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            logger.LogWarning(exception, "Couldn't read the saved Ops {What} at {Path}; starting without them", what, _path);
            return [];
        }
    }

    /// <summary>Replaces the saved board. A failed save is logged and the board carries on in memory.</summary>
    public void Save(SavedBoard board)
    {
        try
        {
            Directory.CreateDirectory(options.DataFolder);
            // Written beside the file, then moved over it, so a crash mid-write never leaves half a board.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(board, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't save the Ops board to {Path}", _path);
        }
    }
}
