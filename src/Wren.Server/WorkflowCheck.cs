namespace Wren.Server;

/// <summary>A GitHub Actions workflow as saved for a watched repo.</summary>
/// <param name="Path">Its file, ".github/workflows/ci.yml".</param>
/// <param name="Name">Its name, "CI".</param>
public sealed record StoredWorkflow(string Path, string Name)
{
    /// <summary>The file's name without its folder, "ci.yml".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string File => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>
/// Lists each watched repo's GitHub Actions workflows and the branches on its remote, with its GitHub account's token
/// (spec #20: at watch and at every Wren start). A repo with no workflows is "no CI". A read that fails keeps what was
/// saved before: no answer is not "none".
/// </summary>
public sealed class WorkflowCheck(RepoStore repos, IGitHubCredentials credentials, TimeProvider clock, ILogger<WorkflowCheck> logger)
{
    /// <summary>Checks the named repos, or every watched repo when <paramref name="only"/> is null.</summary>
    public async Task RunAsync(IReadOnlyCollection<string>? only, CancellationToken cancellationToken)
    {
        var targets = repos.All().Where(repo => only is null || only.Contains(repo.FullName, StringComparer.OrdinalIgnoreCase)).ToList();
        await Task.WhenAll(targets.Select(repo => checkAsync(repo, cancellationToken)));
    }

    /// <summary>A repo's remote branches; null when there is no client or GitHub didn't answer.</summary>
    public static async Task<List<string>?> ReadBranchesAsync(GitHubClient? client, string fullName, ILogger logger, CancellationToken cancellationToken)
    {
        if (client is null)
            return null;
        try
        {
            return [.. await client.ListBranchesAsync(fullName, cancellationToken)];
        }
        catch (Exception exception) when (failedRead(exception, cancellationToken))
        {
            logger.LogInformation("Couldn't list the branches of {Repo}: {Message}", fullName, exception.Message);
            return null;
        }
    }

    private async Task checkAsync(StoredRepo repo, CancellationToken cancellationToken)
    {
        var client = credentials.ClientFor(repo.GitHubAccountId);
        if (client is null)
            return;
        var branches = await ReadBranchesAsync(client, repo.FullName, logger, cancellationToken);
        var workflows = await readWorkflowsAsync(client, repo.FullName, cancellationToken);
        var now = clock.GetUtcNow();

        repos.Update(repo.FullName, current => current with
        {
            RemoteBranches = branches ?? current.RemoteBranches,
            Workflows = workflows ?? current.Workflows,
            WorkflowsCheckedAt = workflows is null ? current.WorkflowsCheckedAt : now,
        });
    }

    private async Task<List<StoredWorkflow>?> readWorkflowsAsync(GitHubClient client, string fullName, CancellationToken cancellationToken)
    {
        try
        {
            return [.. (await client.ListWorkflowsAsync(fullName, cancellationToken)).Select(workflow => new StoredWorkflow(workflow.Path, workflow.Name))];
        }
        catch (Exception exception) when (failedRead(exception, cancellationToken))
        {
            logger.LogInformation("Couldn't list the workflows of {Repo}: {Message}", fullName, exception.Message);
            return null;
        }
    }

    private static bool failedRead(Exception exception, CancellationToken cancellationToken) =>
        exception is GitHubStatusException or HttpRequestException or System.Text.Json.JsonException
        || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);
}
