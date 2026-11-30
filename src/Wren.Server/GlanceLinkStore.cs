using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wren.Server;

/// <summary>A Glance link as anyone outside the store sees it: never the key, never the fingerprint.</summary>
/// <param name="Id">The link's id.</param>
/// <param name="DeviceName">The device the link was made for, e.g. "Xeneon Edge".</param>
/// <param name="CreatedUtc">When the link was made.</param>
/// <param name="On">False once the link has been turned off; it can't be turned back on.</param>
public sealed record GlanceLink(Guid Id, string DeviceName, DateTimeOffset CreatedUtc, bool On);

/// <summary>
/// Keeps Glance links in a small JSON file. Only a SHA-256 fingerprint of each key is written; the
/// key itself is handed back once, from <see cref="Create"/>, and never stored or logged.
/// </summary>
public sealed class GlanceLinkStore
{
    /// <summary>The fewest random bytes in a key.</summary>
    public const int KeyBytes = 32;

    /// <summary>The longest device name a link may have.</summary>
    public const int MaxDeviceNameLength = 100;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly List<StoredLink> _links;

    /// <summary>Opens the store at <paramref name="path"/>, reading any links already there.</summary>
    public GlanceLinkStore(string path, TimeProvider clock)
    {
        _path = Path.GetFullPath(path);
        _clock = clock;
        _links = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<StoredLink>>(File.ReadAllText(_path), JsonOptions) ?? []
            : [];
    }

    /// <summary>Mike's local app data folder, outside any repo: <c>%LOCALAPPDATA%\Wren\glance-links.json</c>.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wren", "glance-links.json");

    /// <summary>Every link, oldest first.</summary>
    public IReadOnlyList<GlanceLink> List()
    {
        lock (_gate)
            return _links.Select(toLink).ToList();
    }

    /// <summary>
    /// Makes a link for a device and returns it with its key. This is the only time the key exists
    /// outside the caller; the store keeps just its fingerprint.
    /// </summary>
    public (GlanceLink Link, string Key) Create(string deviceName)
    {
        var key = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyBytes));
        var stored = new StoredLink(Guid.NewGuid(), deviceName, _clock.GetUtcNow(), true, FingerprintOf(key));

        lock (_gate)
        {
            _links.Add(stored);
            save();
        }
        return (toLink(stored), key);
    }

    /// <summary>Turns a link off for good. Returns the link, or null when there is no such link.</summary>
    public GlanceLink? TurnOff(Guid id)
    {
        lock (_gate)
        {
            var index = _links.FindIndex(l => l.Id == id);
            if (index < 0)
                return null;

            _links[index] = _links[index] with { On = false };
            save();
            return toLink(_links[index]);
        }
    }

    /// <summary>
    /// True when <paramref name="key"/> belongs to a link that is on. Fingerprints are compared in
    /// constant time, and every link is checked whether or not an earlier one matched, so how long
    /// this takes says nothing about how close a guess was or which link it hit.
    /// </summary>
    public bool Unlocks(string key)
    {
        var fingerprint = Encoding.ASCII.GetBytes(FingerprintOf(key));
        lock (_gate)
        {
            var match = false;
            foreach (var link in _links)
                match |= CryptographicOperations.FixedTimeEquals(fingerprint, Encoding.ASCII.GetBytes(link.Fingerprint)) & link.On;
            return match;
        }
    }

    /// <summary>The lowercase hex SHA-256 of a key's UTF-8 text, the only form a key is ever stored in.</summary>
    public static string FingerprintOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static GlanceLink toLink(StoredLink stored) => new(stored.Id, stored.DeviceName, stored.CreatedUtc, stored.On);

    // Write to a temporary file and swap it in, so a crash mid-write never leaves a half-written store.
    private void save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_links, JsonOptions));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>A link as it sits in the file.</summary>
    private sealed record StoredLink(Guid Id, string DeviceName, DateTimeOffset CreatedUtc, bool On, string Fingerprint);
}
