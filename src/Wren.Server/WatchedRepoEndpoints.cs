using System.Net.Http;

namespace Wren.Server;

/// <summary>What one GitHub account can see, as last read.</summary>
/// <param name="Account">The account.</param>
/// <param name="Repos">Every repo it lists; null when it couldn't be read (no token that works, or GitHub not answering).</param>
public sealed record AccountRepos(StoredAccount Account, IReadOnlyList<GitHubRepo>? Repos);

/// <summary>Reads the repo list of every GitHub account, and keeps the watched repos' "can't be read" flags in step with it.</summary>
public sealed class RepoReader(AccountStore accounts, RepoStore repos, IGitHubCredentials credentials, TimeProvider clock, ILogger<RepoReader> logger)
{
    /// <summary>Reads every GitHub account's repos at once; each answers its own failure as a null list.</summary>
    public async Task<IReadOnlyList<AccountRepos>> ReadAllAsync(CancellationToken cancellationToken)
    {
        var github = accounts.All().Where(account => account.GitHub is not null);
        return await Task.WhenAll(github.Select(account => readAsync(account, cancellationToken)));
    }

    /// <summary>
    /// Reads every account's repos, then flags each watched repo its account no longer lists (or whose account is gone)
    /// and unflags the ones it lists again. A repo whose account couldn't be read is left as it was: no answer is not "gone".
    /// </summary>
    public async Task<IReadOnlyList<AccountRepos>> RefreshAsync(CancellationToken cancellationToken)
    {
        var read = await ReadAllAsync(cancellationToken);
        refresh(read);
        return read;
    }

    /// <summary>Applies an already-made read to the watched repos.</summary>
    public void Apply(IReadOnlyList<AccountRepos> read) => refresh(read);

    private void refresh(IReadOnlyList<AccountRepos> read)
    {
        var now = clock.GetUtcNow();
        var known = accounts.All().Select(account => account.Id).ToHashSet();
        repos.UpdateAll(repo =>
        {
            if (!known.Contains(repo.GitHubAccountId))
                return repo with { CantRead = true };
            var mine = read.FirstOrDefault(entry => entry.Account.Id == repo.GitHubAccountId);
            if (mine?.Repos is not { } listed)
                return repo;
            return repo with { CantRead = !listed.Any(found => found.FullName.Equals(repo.FullName, StringComparison.OrdinalIgnoreCase)), ReadAt = now };
        });
    }

    private async Task<AccountRepos> readAsync(StoredAccount account, CancellationToken cancellationToken)
    {
        var client = credentials.ClientFor(account.Id);
        if (client is null)
            return new AccountRepos(account, null);
        try
        {
            return new AccountRepos(account, await client.ListReposAsync(cancellationToken));
        }
        catch (Exception exception) when (exception is GitHubStatusException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Couldn't list the repos for account {AccountId}: {Message}", account.Id, exception.Message);
            return new AccountRepos(account, null);
        }
    }
}

/// <summary>A watched repo as Settings lists it (<c>WatchedRepo</c> in settingsModel.ts).</summary>
/// <param name="Repo">As Ops names it: the name without its owner.</param>
/// <param name="FullName">owner/name on GitHub.</param>
/// <param name="GitHubAccountId">The GitHub account that sees it.</param>
/// <param name="AwsAccountId">The AWS account that builds it; null for none.</param>
/// <param name="WorkBranches">The pattern work branches match.</param>
/// <param name="DeployBranches">Its deploy branches, in order.</param>
/// <param name="Workflows">Its GitHub Actions workflows (#26).</param>
/// <param name="PipelinesCheckedAt">When its pipelines were last checked (#26).</param>
/// <param name="Folder">Where it is on this PC (#25); null when not found.</param>
/// <param name="ReadAt">The last time its account's list was read.</param>
/// <param name="CantRead">Its GitHub account no longer lists it.</param>
/// <param name="Pipelines">Every pipeline found for it, left out ones included (#26).</param>
/// <param name="PipelineCheckFailed">Why the last pipeline check failed, and when; null when it passed (#26).</param>
/// <param name="NoCi">Its workflows were listed and it has none (#26).</param>
/// <param name="Worktrees">Its other folders on this PC: worktrees of the main clone (#25).</param>
/// <param name="AwsChosen">Mike set its AWS account, or chose None: with none, Wren doesn't look for its pipelines.</param>
/// <param name="ClearedFolders">The folders Mike cleared, which Wren never matches again.</param>
public sealed record WatchedRepoView(
    string Repo, string FullName, [property: System.Text.Json.Serialization.JsonPropertyName("githubAccountId")] string GitHubAccountId, string? AwsAccountId, string WorkBranches,
    IReadOnlyList<DeployBranchView> DeployBranches, IReadOnlyList<WorkflowView> Workflows, DateTimeOffset? PipelinesCheckedAt,
    object? Folder, DateTimeOffset? ReadAt, bool CantRead,
    IReadOnlyList<FoundPipelineView> Pipelines, PipelineCheckFailure? PipelineCheckFailed, bool NoCi, IReadOnlyList<FolderView>? Worktrees = null,
    bool AwsChosen = false, IReadOnlyList<string>? ClearedFolders = null);

/// <summary>A deploy branch as Settings lists it (<c>DeployBranch</c> in settingsModel.ts).</summary>
/// <param name="Name">The branch's name.</param>
/// <param name="Exists">Whether it is on the remote; true until the pipeline check (#26) can tell.</param>
/// <param name="LastPushAt">The last push to it; null until known.</param>
/// <param name="Workflows">The workflow files that run on it.</param>
/// <param name="Pipeline">The pipeline that deploys it; null for none.</param>
public sealed record DeployBranchView(string Name, bool Exists, DateTimeOffset? LastPushAt, IReadOnlyList<string> Workflows, object? Pipeline);

/// <summary>The watched-repo half of the Settings API: picking repos from the GitHub accounts (#24).</summary>
public static partial class SettingsEndpoints
{
    /// <summary>Work branches match this until the repo says otherwise.</summary>
    public const string DefaultWorkBranches = "issue-*";

    /// <summary>The body of a watch: every repo that should be watched, as owner/name.</summary>
    /// <param name="Repos">The whole watched list.</param>
    public sealed record SetWatchedRequest(string[]? Repos);

    /// <summary>The body of an AWS account choice for a watched repo.</summary>
    /// <param name="AwsAccountId">An AWS account's id; null to clear.</param>
    public sealed record SetRepoAwsRequest(string? AwsAccountId);

    private static void mapWatched(RouteGroupBuilder settings)
    {
        settings.MapGet("/repos/candidates", getCandidatesAsync);
        settings.MapPut("/watched", setWatchedAsync);
        // A repo's address is its owner/name, which the page sends encoded as one segment (laurenshope%2Frepo) and
        // which some stacks decode to two: both reach the same handler.
        foreach (var name in new[] { "{fullName}", "{owner}/{name}" })
        {
            settings.MapPut($"/watched/{name}/aws", setRepoAws);
            settings.MapDelete($"/watched/{name}", stopWatching);
            settings.MapPost($"/watched/{name}/check", checkRepoAsync);
        }
    }

    // The repo an address names, as owner/name.
    private static string repoNamed(HttpContext context)
    {
        var values = context.Request.RouteValues;
        // Routing leaves an encoded slash encoded.
        return Uri.UnescapeDataString(values["fullName"] as string ?? $"{values["owner"]}/{values["name"]}");
    }

    private static async Task<IResult> getCandidatesAsync(RepoReader reader, RepoStore repos, TimeProvider clock, CancellationToken cancellationToken)
    {
        var read = await reader.RefreshAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var watched = repos.All().Select(repo => repo.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = read.Select(entry => new
        {
            accountId = entry.Account.Id,
            owner = entry.Account.GitHub!.Owner,
            readAt = entry.Repos is null ? (DateTimeOffset?)null : now,
            repos = (entry.Repos ?? []).Select(repo => new
            {
                repo = repo.Name,
                fullName = repo.FullName,
                pushedAt = repo.PushedAt,
                onThisPc = false,
                pipelines = 0,
                watched = watched.Contains(repo.FullName),
            }).ToArray(),
        });
        return Results.Json(new { groups });
    }

    // Repos already watched stay as they are; each new one is watched under the first GitHub account that lists it.
    private static async Task<IResult> setWatchedAsync(
        SetWatchedRequest body, RepoReader reader, RepoStore repos, FolderDiscovery folders, IGitHubCredentials credentials, RepoChecks checks, TimeProvider clock,
        ILogger<RepoReader> logger, CancellationToken cancellationToken)
    {
        if (body.Repos is not { } wanted || wanted.Any(name => !fullNameShape(name)))
            return Results.BadRequest();

        var newOnes = wanted.Where(name => repos.Find(name) is null).ToArray();
        var owners = new Dictionary<string, (string AccountId, GitHubRepo Repo)>(StringComparer.OrdinalIgnoreCase);
        if (newOnes.Length > 0)
        {
            foreach (var entry in await reader.ReadAllAsync(cancellationToken))
            {
                foreach (var repo in entry.Repos ?? [])
                    owners.TryAdd(repo.FullName, (entry.Account.Id, repo));
            }
            if (newOnes.Any(name => !owners.ContainsKey(name)))
                return Results.BadRequest();
        }

        // Each new repo's deploy branches come from its shape (#26); its workflows and pipelines are checked after.
        var shapes = await DeployBranchShapes.PickAllAsync(newOnes.Select(name => (owners[name].Repo.FullName, owners[name].AccountId)), credentials, logger, cancellationToken);
        var now = clock.GetUtcNow();
        repos.SetWatched(wanted, name =>
        {
            var (accountId, repo) = owners[name];
            var (deployBranches, remote) = shapes[repo.FullName];
            return new StoredRepo(repo.FullName, accountId, ReadAt: now, DeployBranches: deployBranches, RemoteBranches: remote);
        });
        if (newOnes.Length > 0)
        {
            await Task.Run(folders.Scan, cancellationToken);
            checks.Start(newOnes);
        }
        return Results.NoContent();
    }

    // A new AWS account drops the old one's pipelines (None leaves it with none) and is checked at once.
    private static IResult setRepoAws(HttpContext context, SetRepoAwsRequest body, RepoStore repos, AccountStore accounts, RepoChecks checks)
    {
        var fullName = repoNamed(context);
        if (repos.Find(fullName) is not { } before)
            return Results.NotFound();
        if (body.AwsAccountId is { } id && accounts.Find(id)?.Aws is null)
            return Results.BadRequest();
        repos.Update(fullName, repo => repo.OnAwsAccount(body.AwsAccountId, chosen: true));
        if (body.AwsAccountId is not null && body.AwsAccountId != before.AwsAccountId)
            checks.Start([fullName]);
        return Results.NoContent();
    }

    private static IResult stopWatching(HttpContext context, RepoStore repos) =>
        repos.Remove(repoNamed(context)) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> checkRepoAsync(HttpContext context, RepoReader reader, RepoStore repos, RepoChecks checks, CancellationToken cancellationToken)
    {
        if (repos.Find(repoNamed(context)) is not { } repo)
            return Results.NotFound();
        await reader.RefreshAsync(cancellationToken);
        await checks.RunAsync([repo.FullName], cancellationToken);
        return Results.NoContent();
    }

    // owner/name, with nothing that could climb out of an address.
    private static bool fullNameShape(string? name) =>
        name is not null && name.Split('/') is [{ Length: > 0 } owner, { Length: > 0 } repo]
        && (owner + repo).All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' or '.');

    private static WatchedRepoView view(StoredRepo repo, IReadOnlySet<string> accountIds) => view(repo, accountIds, GitFolders.Describe(repo.Folders));

    private static WatchedRepoView view(StoredRepo repo, IReadOnlySet<string> accountIds, (FolderView? Main, FolderView[] Worktrees) folders) => new(
        repo.FullName[(repo.FullName.IndexOf('/') + 1)..], repo.FullName, repo.GitHubAccountId, repo.AwsAccountId, DefaultWorkBranches,
        deployBranchViews(repo), workflowViews(repo), repo.PipelinesCheckedAt, folders.Main, repo.ReadAt, repo.CantRead || !accountIds.Contains(repo.GitHubAccountId),
        foundPipelineViews(repo), repo.PipelineCheckFailed, noCi(repo), folders.Worktrees, repo.AwsChosen, repo.ClearedFolders ?? []);

    /// <summary>The watched repos that use an account, as owner/name.</summary>
    private static string[] usedBy(StoredAccount account, RepoStore repos) =>
        [.. repos.All().Where(repo => account.Aws is not null ? repo.AwsAccountId == account.Id : repo.GitHubAccountId == account.Id).Select(repo => repo.FullName)];
}
