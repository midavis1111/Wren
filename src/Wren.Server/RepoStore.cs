using System.Text.Json;

namespace Wren.Server;

/// <summary>
/// One watched repo as saved in <c>repos.json</c>. The folders, deploy branches, pipelines and workflows are
/// filled in by folder discovery (#25) and the pipeline and workflow checks (#26); until then they hold their defaults.
/// </summary>
/// <param name="FullName">owner/name on GitHub.</param>
/// <param name="GitHubAccountId">The GitHub account that sees it.</param>
/// <param name="AwsAccountId">The AWS account that builds it; null for none.</param>
/// <param name="CantRead">Its GitHub account no longer lists it (or is gone).</param>
/// <param name="ReadAt">The last time its account's list was read.</param>
/// <param name="DeployBranches">Its deploy branches in order.</param>
/// <param name="Folders">Folders on this PC found for it (#25).</param>
/// <param name="ClearedFolders">Folders Mike cleared as matched wrongly (#25).</param>
/// <param name="PipelinesCheckedAt">When its pipelines were last checked (#26).</param>
/// <param name="LeftOutPipelines">Pipelines Mike left out (#26).</param>
/// <param name="Workflows">Its GitHub Actions workflows (#26).</param>
/// <param name="RemoteBranches">The branches on its remote when last read (#26); null until read.</param>
/// <param name="Pipelines">The pipelines whose source is this repo, left out ones included (#26).</param>
/// <param name="PipelineCheckFailed">The last pipeline check's failure; null when it passed (#26).</param>
/// <param name="WorkflowsCheckedAt">When its workflows were last listed; null until they have been (#26).</param>
/// <param name="AwsChosen">Mike has set its AWS account, or cleared it to None; the pipeline check then never links one itself (#26). Absent in older files: false.</param>
public sealed record StoredRepo(
    string FullName,
    string GitHubAccountId,
    string? AwsAccountId = null,
    bool CantRead = false,
    DateTimeOffset? ReadAt = null,
    List<string>? DeployBranches = null,
    List<string>? Folders = null,
    List<string>? ClearedFolders = null,
    DateTimeOffset? PipelinesCheckedAt = null,
    List<string>? LeftOutPipelines = null,
    List<StoredWorkflow>? Workflows = null,
    List<string>? RemoteBranches = null,
    List<StoredPipeline>? Pipelines = null,
    PipelineCheckFailure? PipelineCheckFailed = null,
    DateTimeOffset? WorkflowsCheckedAt = null,
    bool AwsChosen = false)
{
    /// <summary>
    /// Its deploy branches in order, for every reader: main for a repo saved before they were (#26), and none for a
    /// repo Mike removed them all from.
    /// </summary>
    public IReadOnlyList<string> DeployBranchList() => DeployBranches ?? ["main"];

    /// <summary>
    /// Each deploy branch with the pipeline bound to it: the first pipeline, not left out, that builds that branch.
    /// Settings shows these; Ops reads only these.
    /// </summary>
    public IReadOnlyList<(string Branch, StoredPipeline? Pipeline)> BoundPipelines()
    {
        var leftOut = LeftOutPipelines ?? [];
        var pipelines = (Pipelines ?? []).Where(pipeline => !leftOut.Contains(pipeline.Name)).ToList();
        return [.. DeployBranchList().Select(name =>
            (name, pipelines.FirstOrDefault(candidate => candidate.Branch.Equals(name, StringComparison.OrdinalIgnoreCase))))];
    }

    /// <summary>
    /// The repo on another AWS account (or none), without the pipelines the old one had: they no longer describe it.
    /// Left-out names are kept, so a pipeline left out stays out if its account comes back.
    /// </summary>
    public StoredRepo OnAwsAccount(string? awsAccountId, bool chosen) =>
        AwsAccountId == awsAccountId
            ? this with { AwsChosen = chosen || AwsChosen }
            : this with { AwsAccountId = awsAccountId, AwsChosen = chosen || AwsChosen, Pipelines = null, PipelinesCheckedAt = null, PipelineCheckFailed = null };
}

/// <summary>Saves the watched repos to <c>repos.json</c> in the data folder (<c>Wren:Ops:DataFolder</c>), in the order they were watched.</summary>
public sealed class RepoStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly string _path;
    private readonly ILogger<RepoStore> _logger;
    private List<StoredRepo> _repos;

    /// <summary>Reads the saved repos.</summary>
    public RepoStore(OpsOptions options, ILogger<RepoStore> logger)
    {
        _folder = options.DataFolder;
        _path = Path.Combine(_folder, "repos.json");
        _logger = logger;
        _repos = load();
    }

    /// <summary>Every watched repo, in the order they were watched.</summary>
    public IReadOnlyList<StoredRepo> All()
    {
        lock (_lock)
            return [.. _repos];
    }

    /// <summary>One watched repo, or null.</summary>
    public StoredRepo? Find(string fullName)
    {
        lock (_lock)
            return _repos.Find(repo => same(repo.FullName, fullName));
    }

    /// <summary>
    /// Makes the watched list exactly <paramref name="wanted"/>, in that order: repos already watched are kept as they
    /// are, the rest of <paramref name="wanted"/> come from <paramref name="add"/>, and any other repo is dropped.
    /// </summary>
    public void SetWatched(IReadOnlyList<string> wanted, Func<string, StoredRepo> add)
    {
        lock (_lock)
        {
            _repos = [.. wanted.Distinct(StringComparer.OrdinalIgnoreCase).Select(name => _repos.Find(repo => same(repo.FullName, name)) ?? add(name))];
            save();
        }
    }

    /// <summary>Changes a repo in place and saves; false when it isn't watched.</summary>
    public bool Update(string fullName, Func<StoredRepo, StoredRepo> change)
    {
        lock (_lock)
        {
            var index = _repos.FindIndex(repo => same(repo.FullName, fullName));
            if (index < 0)
                return false;
            _repos[index] = change(_repos[index]);
            save();
            return true;
        }
    }

    /// <summary>Changes every watched repo for which <paramref name="change"/> answers a different one, and saves once.</summary>
    public void UpdateAll(Func<StoredRepo, StoredRepo> change)
    {
        lock (_lock)
        {
            var changed = _repos.Select(change).ToList();
            if (changed.SequenceEqual(_repos))
                return;
            _repos = changed;
            save();
        }
    }

    /// <summary>Stops watching a repo and saves; false when it isn't watched.</summary>
    public bool Remove(string fullName)
    {
        lock (_lock)
        {
            if (_repos.RemoveAll(repo => same(repo.FullName, fullName)) == 0)
                return false;
            save();
            return true;
        }
    }

    /// <summary>Stops watching every repo matching <paramref name="predicate"/> and saves.</summary>
    public void RemoveWhere(Func<StoredRepo, bool> predicate)
    {
        lock (_lock)
        {
            if (_repos.RemoveAll(repo => predicate(repo)) > 0)
                save();
        }
    }

    // GitHub names are not case sensitive.
    private static bool same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private List<StoredRepo> load()
    {
        if (!File.Exists(_path))
            return [];
        try
        {
            var saved = JsonSerializer.Deserialize<SavedRepos>(File.ReadAllText(_path), Json);
            return saved?.Repos?.Where(repo => repo?.FullName is not null).ToList() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // Moved aside, not overwritten: the next save would otherwise throw away every watched repo.
            var aside = $"{_path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            _logger.LogWarning(exception, "Couldn't read the watched repos at {Path}; moved it to {Aside} and starting with none", _path, aside);
            try
            {
                File.Move(_path, aside);
            }
            catch (Exception moveException) when (moveException is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(moveException, "Couldn't move {Path} aside", _path);
            }
            return [];
        }
    }

    // Called under the lock. Written beside the file, then moved over it, so a crash mid-write never loses repos.
    private void save()
    {
        Directory.CreateDirectory(_folder);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new SavedRepos(_repos), Json));
        File.Move(temporary, _path, overwrite: true);
    }

    /// <summary>The file's shape: a list under a name, so later settings can sit beside it.</summary>
    /// <param name="Repos">Every watched repo.</param>
    private sealed record SavedRepos(List<StoredRepo>? Repos);
}
