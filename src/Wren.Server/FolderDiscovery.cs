using System.Text.RegularExpressions;

namespace Wren.Server;

/// <summary>Where Wren looks for repos on this PC, from <c>Wren:Folders:Roots</c>.</summary>
/// <param name="Roots">The root folders; each is searched one and two levels down.</param>
public sealed record FolderOptions(IReadOnlyList<string> Roots)
{
    /// <summary>The root searched when config names none.</summary>
    public const string DefaultRoot = @"D:\Development\Repos";

    /// <summary>Reads <c>Wren:Folders:Roots</c>, filling in the default.</summary>
    public static FolderOptions From(IConfiguration configuration)
    {
        var roots = configuration.GetSection("Wren:Folders:Roots").Get<string[]>()?.Where(root => !string.IsNullOrWhiteSpace(root)).ToArray();
        return new FolderOptions(roots is { Length: > 0 } ? roots : [DefaultRoot]);
    }
}

/// <summary>A folder on this PC as Settings lists it (<c>folder</c> and <c>worktrees</c> in settingsModel.ts).</summary>
/// <param name="Path">The folder.</param>
/// <param name="Branch">The branch checked out in it; a short commit id when detached.</param>
public sealed record FolderView(string Path, string Branch);

/// <summary>What <see cref="GitFolders.Inspect"/> read from a git folder.</summary>
/// <param name="Path">The folder.</param>
/// <param name="Branch">The branch checked out; a short commit id when detached.</param>
/// <param name="IsMain">The folder's <c>.git</c> is a directory: the main clone, not a worktree.</param>
/// <param name="Origin">The origin remote as owner/name; null for none.</param>
/// <param name="MainPath">For a worktree, the main clone it belongs to; null when it can't be told.</param>
/// <param name="CommonDir">The git folder its clone and worktrees share (the main clone's <c>.git</c>).</param>
/// <param name="GitDir">Its own git folder: <c>.git</c> for the main clone, <c>.git/worktrees/name</c> for a worktree. A fetch run in the folder writes FETCH_HEAD here.</param>
public sealed record GitFolder(string Path, string Branch, bool IsMain, string? Origin, string? MainPath, string? CommonDir = null, string? GitDir = null);

/// <summary>
/// Reads a git folder straight from its files (<c>.git</c>, <c>HEAD</c>, <c>config</c>): Wren runs no git command
/// for this, so it cannot change a repo.
/// </summary>
public static partial class GitFolders
{
    // A git URL's last two path segments: https://github.com/owner/name.git, git@github.com:owner/name.git
    [GeneratedRegex(@"[:/]([^/:]+)/([^/:]+?)(?:\.git)?/?$")]
    private static partial Regex RepoInUrl();

    /// <summary>The folder as a full path with no trailing separator.</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Reads the git folder at exactly <paramref name="folder"/>; null when it isn't one or can't be read.</summary>
    public static GitFolder? Inspect(string folder)
    {
        try
        {
            folder = Normalize(folder);
            var dot = Path.Combine(folder, ".git");
            string gitDir;
            string common;
            string? mainPath = null;
            var isMain = Directory.Exists(dot);
            if (isMain)
            {
                gitDir = common = dot;
            }
            else if (File.Exists(dot) && File.ReadLines(dot).FirstOrDefault() is { } first && first.StartsWith("gitdir:", StringComparison.Ordinal))
            {
                gitDir = Path.GetFullPath(first["gitdir:".Length..].Trim(), folder);
                var commonFile = Path.Combine(gitDir, "commondir");
                common = File.Exists(commonFile) ? Path.GetFullPath(File.ReadAllText(commonFile).Trim(), gitDir) : gitDir;
                if (Path.GetFileName(common) == ".git" && Path.GetDirectoryName(common) is { } parent)
                    mainPath = Normalize(parent);
            }
            else
                return null;

            return new GitFolder(folder, branchOf(Path.Combine(gitDir, "HEAD")), isMain, originOf(Path.Combine(common, "config")), mainPath, common, gitDir);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The top of the repo holding <paramref name="folder"/> (it may be a subfolder), or null when none does.</summary>
    public static string? TopOf(string folder)
    {
        try
        {
            for (var current = Normalize(folder); current is not null; current = Path.GetDirectoryName(current))
            {
                if (Directory.Exists(Path.Combine(current, ".git")) || File.Exists(Path.Combine(current, ".git")))
                    return current;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>Settings' view of a repo's saved folders: its main clone (else its first worktree) and its other worktrees.</summary>
    public static (FolderView? Main, FolderView[] Worktrees) Describe(IEnumerable<string>? folders)
    {
        var found = (folders ?? []).Select(Inspect).OfType<GitFolder>().Select(folder => (Folder: folder, View: new FolderView(folder.Path, folder.Branch))).ToList();
        var main = found.FirstOrDefault(entry => entry.Folder.IsMain);
        if (main.Folder is null && found.Count > 0)
            main = found[0];
        return (main.View, [.. found.Where(entry => entry.Folder != main.Folder).Select(entry => entry.View)]);
    }

    private static string branchOf(string head)
    {
        var text = File.ReadLines(head).FirstOrDefault()?.Trim() ?? "";
        const string Prefix = "ref: refs/heads/";
        if (text.StartsWith(Prefix, StringComparison.Ordinal))
            return text[Prefix.Length..];
        return text.Length > 7 ? text[..7] : text;
    }

    private static string? originOf(string config)
    {
        if (!File.Exists(config))
            return null;
        var inOrigin = false;
        foreach (var raw in File.ReadLines(config))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inOrigin = Regex.IsMatch(line, @"^\[\s*remote\s+""origin""\s*\]");
                continue;
            }
            if (inOrigin && line.StartsWith("url", StringComparison.OrdinalIgnoreCase) && line.Split('=', 2) is [var key, var value] && key.Trim().Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                var match = RepoInUrl().Match(value.Trim());
                return match.Success ? $"{match.Groups[1].Value}/{match.Groups[2].Value}" : null;
            }
        }
        return null;
    }
}

/// <summary>
/// Finds each watched repo's folders on this PC: from the folders sessions report from, and from a look one and
/// two levels under each root. Folders are matched by origin owner/name, the main clone and its worktrees stay
/// together, and a folder Mike cleared is never matched again. Read-only: nothing is written to any repo.
/// </summary>
public sealed class FolderDiscovery(FolderOptions options, RepoStore repos, OpsOptions ops)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _tops = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private Dictionary<string, List<string>>? _remembered;

    /// <summary>Looks under every root and updates each watched repo's folders; folders that are gone are dropped.</summary>
    public void Scan()
    {
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in options.Roots)
        {
            foreach (var child in children(root))
            {
                if (!consider(child, found))
                {
                    foreach (var grandchild in children(child))
                        consider(grandchild, found);
                }
            }
        }

        // Folders sessions reported from, kept for repos that weren't watched yet.
        foreach (var path in rememberedPaths())
            consider(path, found);

        repos.UpdateAll(repo =>
        {
            var wanted = (repo.Folders ?? []).Where(path => GitFolders.Inspect(path) is not null)
                .Concat(found.TryGetValue(repo.FullName, out var mine) ? mine.Order(StringComparer.OrdinalIgnoreCase) : [])
                .Select(GitFolders.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !isCleared(repo, path))
                .ToList();
            return wanted.SequenceEqual(repo.Folders ?? []) ? repo : repo with { Folders = wanted };
        });
    }

    /// <summary>
    /// Remembers the folder a session event reports from under the repo its origin names (watched or not), saved so it
    /// survives a restart, and adds it to the repo's folders when the repo is watched and Mike hasn't cleared it.
    /// </summary>
    public void Remember(SessionEvent sessionEvent)
    {
        if (string.IsNullOrWhiteSpace(sessionEvent.Cwd) || string.IsNullOrWhiteSpace(sessionEvent.Repo))
            return;
        var top = _tops.GetOrAdd(sessionEvent.Cwd, GitFolders.TopOf);
        if (top is null)
            return;
        var watched = repos.Find(sessionEvent.Repo);
        if (isRemembered(sessionEvent.Repo, top) && (watched is null || (watched.Folders ?? []).Contains(top, StringComparer.OrdinalIgnoreCase) || isCleared(watched, top)))
            return;
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!consider(top, found) || !found.TryGetValue(sessionEvent.Repo, out var paths))
            return;
        remember(sessionEvent.Repo, paths);
        if (watched is null)
            return;
        repos.Update(watched.FullName, current => current with
        {
            Folders = [.. (current.Folders ?? []).Concat(paths.Where(path => !isCleared(current, path))).Distinct(StringComparer.OrdinalIgnoreCase)],
        });
    }

    /// <summary>Stops matching a folder to a watched repo; false when the repo doesn't have it.</summary>
    public bool Clear(string fullName, string path)
    {
        var folder = GitFolders.Normalize(path);
        if (repos.Find(fullName) is not { } repo || !(repo.Folders ?? []).Contains(folder, StringComparer.OrdinalIgnoreCase))
            return false;
        return repos.Update(fullName, current => current with
        {
            Folders = [.. (current.Folders ?? []).Where(saved => !same(saved, folder))],
            ClearedFolders = [.. (current.ClearedFolders ?? []).Append(folder).Distinct(StringComparer.OrdinalIgnoreCase)],
        });
    }

    // Files a git folder under its origin's name, and its main clone beside it; false when it isn't a git folder.
    private static bool consider(string folder, Dictionary<string, List<string>> found)
    {
        if (GitFolders.Inspect(folder) is not { } git)
            return false;
        if (git.Origin is { } origin)
        {
            if (!found.TryGetValue(origin, out var list))
                found[origin] = list = [];
            list.Add(git.Path);
            if (git.MainPath is { } main && GitFolders.Inspect(main) is { IsMain: true })
                list.Add(main);
        }
        return true;
    }

    private string MemoryPath => Path.Combine(ops.DataFolder, "session-folders.json");

    // Called under the lock.
    private Dictionary<string, List<string>> memory()
    {
        if (_remembered is not null)
            return _remembered;
        try
        {
            if (File.Exists(MemoryPath))
                _remembered = new(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(MemoryPath), Json) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
        }
        return _remembered ??= new(StringComparer.OrdinalIgnoreCase);
    }

    private bool isRemembered(string repo, string path)
    {
        lock (_lock)
            return memory().TryGetValue(repo, out var list) && list.Contains(path, StringComparer.OrdinalIgnoreCase);
    }

    private string[] rememberedPaths()
    {
        lock (_lock)
            return [.. memory().Values.SelectMany(list => list).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private void remember(string repo, IEnumerable<string> paths)
    {
        lock (_lock)
        {
            var all = memory();
            if (!all.TryGetValue(repo, out var list))
                all[repo] = list = [];
            var before = list.Count;
            list.AddRange(paths.Where(path => !list.Contains(path, StringComparer.OrdinalIgnoreCase)));
            if (list.Count == before)
                return;
            try
            {
                Directory.CreateDirectory(ops.DataFolder);
                var temporary = MemoryPath + ".tmp";
                File.WriteAllText(temporary, System.Text.Json.JsonSerializer.Serialize(all, Json));
                File.Move(temporary, MemoryPath, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool isCleared(StoredRepo repo, string path) => (repo.ClearedFolders ?? []).Any(cleared => same(cleared, path));

    private static bool same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> children(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>Looks for the watched repos' folders once, as Wren starts, before it takes requests.</summary>
public sealed class FolderScanner(FolderDiscovery discovery, ILogger<FolderScanner> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(discovery.Scan, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't look for the watched repos' folders");
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
