using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>How a watched repo's folders read.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocalGitStatus>))]
public enum LocalGitStatus
{
    /// <summary>Every folder read.</summary>
    [JsonStringEnumMemberName("ok")]
    Ok,

    /// <summary>A folder is there but won't read; the others still show. A folder that is gone isn't broken.</summary>
    [JsonStringEnumMemberName("broken")]
    Broken,

    /// <summary>Wren found no folder for it: its CI and deploys show, but no git state.</summary>
    [JsonStringEnumMemberName("notOnPc")]
    NotOnPc,
}

/// <summary>One folder of a watched repo (its main clone or a worktree) as Local git last read it.</summary>
/// <param name="Path">The folder.</param>
/// <param name="Branch">The branch checked out; a short commit id when detached.</param>
/// <param name="IsMain">The main clone, not a worktree.</param>
/// <param name="Missing">The folder is gone or won't read; the counts are then zero.</param>
/// <param name="Uncommitted">Files changed, added or untracked, not committed.</param>
/// <param name="Unpushed">Commits on its branch that are on no branch of origin, as last fetched.</param>
/// <param name="Ahead">Commits on its branch not on origin's first deploy branch, as last fetched; null when that branch was never fetched.</param>
/// <param name="Behind">Commits on origin's first deploy branch, as last fetched, not on its branch; null likewise.</param>
/// <param name="MergedInto">The deploy branches, as last fetched, that already have every commit on its branch; null when not read.</param>
/// <param name="Gone">The folder isn't there any more: a deleted worktree, which is normal and not a failure.</param>
public sealed record LocalGitFolder(
    string Path, string Branch, bool IsMain, bool Missing, int Uncommitted, int Unpushed, int? Ahead, int? Behind, IReadOnlyList<string>? MergedInto = null,
    bool Gone = false);

/// <summary>A watched repo's folders on this PC, as Local git last read them.</summary>
/// <param name="Repo">owner/name.</param>
/// <param name="Status">Ok, broken (a folder is there but won't read) or not on this PC.</param>
/// <param name="Since">When it went broken; null otherwise.</param>
/// <param name="Problem">What is broken, in a few words; null otherwise.</param>
/// <param name="Against">The deploy branch ahead and behind are counted against: the repo's first.</param>
/// <param name="LastFetchAt">When Mike last fetched (FETCH_HEAD's time); null when never. Wren never fetches.</param>
/// <param name="MergedBranches">Local branches merged into its last deploy branch (as last fetched) that could be cleaned up; null when that branch was never fetched.</param>
/// <param name="Folders">Its main clone first, then its worktrees.</param>
/// <param name="DeployBranches">Its deploy branches in order, as Settings lists them: the path of work's steps.</param>
/// <param name="Deploys">A pipeline is bound to one of its deploy branches, or it has GitHub Actions workflows; false means it never deploys.</param>
public sealed record LocalGitRepo(
    string Repo, LocalGitStatus Status, DateTimeOffset? Since, string? Problem, string Against, DateTimeOffset? LastFetchAt, int? MergedBranches,
    IReadOnlyList<LocalGitFolder> Folders, IReadOnlyList<string>? DeployBranches = null, bool Deploys = false);

/// <summary>
/// Reads every watched repo's folders (found by <see cref="FolderDiscovery"/>) every
/// <see cref="OpsOptions.LocalGitInterval"/>, with read-only git, and reports to <see cref="OpsSources"/>. Never fetches.
/// </summary>
public sealed class LocalGitReader(RepoStore repos, IGitRunner git, OpsSources sources, TimeProvider clock, OpsOptions options, ILogger<LocalGitReader> logger)
    : BackgroundService
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _brokenSince = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.LocalGitInterval);
        try
        {
            do
                await ReadOnceAsync(stoppingToken);
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }

    /// <summary>Reads every watched repo once and reports the result.</summary>
    public async Task ReadOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var found = new ConcurrentDictionary<string, LocalGitRepo>(StringComparer.OrdinalIgnoreCase);
            var pass = new Pass();
            await Parallel.ForEachAsync(repos.All(), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (repo, token) =>
                found[repo.FullName] = await readRepoAsync(repo, pass, token));

            // git was tried and never answered (hung, say): not a good read, so the last good one stays on show.
            // A git error is an answer: its folder shows as one that won't read.
            if (pass.Tried > 0 && pass.Answered == 0)
            {
                logger.LogWarning("Local git: no folder could be read with git");
                sources.LocalGitFailed();
                return;
            }
            sources.LocalGitRead(new Dictionary<string, LocalGitRepo>(found, StringComparer.OrdinalIgnoreCase));
        }
        catch (GitNotFoundException exception)
        {
            logger.LogWarning(exception, "Local git: git couldn't be started");
            sources.LocalGitBroken("git couldn't be started");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // One bad read must not stop the next; two read intervals of them make the source stale.
            logger.LogWarning(exception, "Local git: the read failed");
            sources.LocalGitFailed();
        }
    }

    // How many folders one pass tried with git, and how many git answered for (with a read or an error).
    private sealed class Pass
    {
        public int Tried;
        public int Answered;
    }

    private async Task<LocalGitRepo> readRepoAsync(StoredRepo repo, Pass pass, CancellationToken cancellationToken)
    {
        // A repo with no deploy branches has no path steps; its counts are still against main.
        var deploy = repo.DeployBranchList();
        var against = deploy.Count > 0 ? deploy[0] : "main";
        var deploys = repo.BoundPipelines().Any(bound => bound.Pipeline is not null) || (repo.Workflows?.Count ?? 0) > 0;
        var folders = repo.Folders ?? [];
        if (folders.Count == 0)
        {
            _brokenSince.TryRemove(repo.FullName, out _);
            return new LocalGitRepo(repo.FullName, LocalGitStatus.NotOnPc, null, null, against, null, null, [], deploy, deploys);
        }

        var read = new List<LocalGitFolder>();
        var inspected = new List<GitFolder>();
        string? problem = null;
        foreach (var path in folders)
        {
            // A folder that is gone (a deleted worktree) is normal: its row says so, and the repo isn't broken.
            if (!Directory.Exists(path))
            {
                read.Add(new LocalGitFolder(path, "", false, true, 0, 0, null, null, Gone: true));
                continue;
            }
            var folder = GitFolders.Inspect(path);
            if (folder is null)
            {
                // It is there, but isn't a git folder any more.
                read.Add(new LocalGitFolder(path, "", false, true, 0, 0, null, null));
                problem ??= $"Couldn’t read {path}";
                continue;
            }
            Interlocked.Increment(ref pass.Tried);
            try
            {
                read.Add(await readFolderAsync(folder, against, deploy, cancellationToken));
                inspected.Add(folder);
                Interlocked.Increment(ref pass.Answered);
            }
            catch (Exception exception) when (exception is GitCommandException or TimeoutException)
            {
                if (exception is GitCommandException)
                    Interlocked.Increment(ref pass.Answered);
                logger.LogInformation(exception, "Local git: couldn't read {Folder}", path);
                read.Add(new LocalGitFolder(path, folder.Branch, folder.IsMain, true, 0, 0, null, null));
                problem ??= $"Couldn’t read {path}";
            }
        }

        var home = inspected.FirstOrDefault(folder => folder.IsMain) ?? inspected.FirstOrDefault();
        var merged = home is null ? null : await mergedAsync(home.Path, deploy.Count > 0 ? deploy[^1] : against, deploy, inspected.Select(folder => folder.Branch), cancellationToken);
        // FETCH_HEAD is per folder: a fetch run in a worktree writes the worktree's own, not the main clone's.
        var lastFetch = inspected.SelectMany(folder => new[] { folder.CommonDir, folder.GitDir }).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Select(fetchedAt).Max();

        DateTimeOffset? since = null;
        if (problem is not null)
            since = _brokenSince.GetOrAdd(repo.FullName, _ => clock.GetUtcNow());
        else
            _brokenSince.TryRemove(repo.FullName, out _);

        // The main clone first, then worktrees in the order they were found.
        var ordered = read.OrderBy(folder => folder.IsMain ? 0 : 1).ToList();
        return new LocalGitRepo(repo.FullName, problem is null ? LocalGitStatus.Ok : LocalGitStatus.Broken, since, problem, against, lastFetch, merged, ordered, deploy, deploys);
    }

    private async Task<LocalGitFolder> readFolderAsync(GitFolder folder, string against, IReadOnlyList<string> deploy, CancellationToken cancellationToken)
    {
        var status = await git.RunAsync(folder.Path, ["status", "--porcelain=v1", "-z", "--untracked-files=normal"], cancellationToken);

        int unpushed;
        try
        {
            unpushed = int.Parse((await git.RunAsync(folder.Path, ["rev-list", "--count", "HEAD", "--not", "--remotes=origin"], cancellationToken)).Trim());
        }
        catch (GitCommandException)
        {
            // No commit yet: nothing to push.
            unpushed = 0;
        }

        int? ahead = null;
        int? behind = null;
        try
        {
            var counts = (await git.RunAsync(folder.Path, ["rev-list", "--left-right", "--count", $"HEAD...refs/remotes/origin/{against}"], cancellationToken))
                .Split((char[])['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (counts.Length == 2)
            {
                ahead = int.Parse(counts[0]);
                behind = int.Parse(counts[1]);
            }
        }
        catch (GitCommandException)
        {
            // origin's deploy branch was never fetched here.
        }

        // The deploy branches that already have all of its commits: the path of work's merged steps.
        var mergedInto = new List<string>();
        foreach (var branch in deploy)
        {
            try
            {
                var missing = int.Parse((await git.RunAsync(folder.Path, ["rev-list", "--count", "HEAD", "--not", $"refs/remotes/origin/{branch}"], cancellationToken)).Trim());
                if (missing == 0)
                    mergedInto.Add(branch);
            }
            catch (GitCommandException)
            {
                // That deploy branch was never fetched here, or there is no commit yet.
            }
        }

        return new LocalGitFolder(folder.Path, folder.Branch, folder.IsMain, false, CountChanges(status), unpushed, ahead, behind, mergedInto);
    }

    /// <summary>
    /// How many files <c>git status --porcelain=v1 -z</c> lists: one entry each, and a rename or copy carries its
    /// old path as one more.
    /// </summary>
    public static int CountChanges(string porcelain)
    {
        var entries = porcelain.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var count = 0;
        for (var index = 0; index < entries.Length; index++)
        {
            count++;
            if (entries[index].Length > 0 && entries[index][0] is 'R' or 'C')
                index++;
        }
        return count;
    }

    // Local branches merged into origin's last deploy branch, leaving out it, the deploy branches and checked-out ones.
    private async Task<int?> mergedAsync(string folder, string last, IReadOnlyList<string> deploy, IEnumerable<string> checkedOut, CancellationToken cancellationToken)
    {
        try
        {
            var output = await git.RunAsync(folder, ["for-each-ref", $"--merged=refs/remotes/origin/{last}", "--format=%(refname:short)", "refs/heads/"], cancellationToken);
            var keep = new HashSet<string>(deploy.Concat(checkedOut).Append(last), StringComparer.Ordinal);
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Count(branch => !keep.Contains(branch));
        }
        catch (Exception exception) when (exception is GitCommandException or TimeoutException)
        {
            return null;
        }
    }

    private static DateTimeOffset? fetchedAt(string commonDir)
    {
        var file = Path.Combine(commonDir, "FETCH_HEAD");
        return File.Exists(file) ? new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero) : null;
    }
}
