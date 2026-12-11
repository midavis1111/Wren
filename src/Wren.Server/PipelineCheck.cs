namespace Wren.Server;

/// <summary>A pipeline whose source is a watched repo, as the last good check found it.</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Branch">The branch its source action builds.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One of its stages waits for approval.</param>
/// <param name="Beanstalk">Its Elastic Beanstalk deploy action (#65); null when it deploys another way.</param>
public sealed record StoredPipeline(string Name, string Branch, int Stages, bool Approval, AwsBeanstalkTarget? Beanstalk = null);

/// <summary>Why the last pipeline check of a repo failed, and when.</summary>
/// <param name="Reason">accessDenied, signedOut, unreachable or profileNotFound.</param>
/// <param name="Action">The AWS action that failed, "codepipeline:GetPipeline"; null when none was reached.</param>
/// <param name="At">When the check failed.</param>
public sealed record PipelineCheckFailure(string Reason, string? Action, DateTimeOffset At);

/// <summary>
/// Finds the pipelines that build each watched repo (spec #20: at watch and at every Wren start). For every pipeline in
/// the repo's AWS account it reads GetPipeline and matches the source action's repo; the branch it builds is saved with
/// it, and Settings binds it to the deploy branch of that name. A repo whose AWS account Mike has never set is looked for
/// in every AWS account, and takes the first one that builds it; once he sets or clears it, that choice sticks. A failed read keeps the last result and records the failure.
/// Left-out pipelines are kept by name on the repo, so a check never brings one back.
/// </summary>
public sealed class PipelineCheck(RepoStore repos, AccountStore accounts, IAwsCredentials credentials, TimeProvider clock, ILogger<PipelineCheck> logger)
{
    /// <summary>Checks the named repos, or every watched repo when <paramref name="only"/> is null.</summary>
    public async Task RunAsync(IReadOnlyCollection<string>? only, CancellationToken cancellationToken)
    {
        var targets = repos.All().Where(repo => only is null || only.Contains(repo.FullName, StringComparer.OrdinalIgnoreCase)).ToList();
        var aws = accounts.All().Where(account => account.Aws is not null).ToList();
        if (targets.Count == 0 || aws.Count == 0)
            return;

        // Each AWS account is read once, however many repos it is checked for.
        var needed = targets.SelectMany(repo => accountsFor(repo, aws)).Distinct().ToList();
        var reads = (await Task.WhenAll(needed.Select(account => readAsync(account, cancellationToken))))
            .ToDictionary(read => read.AccountId);

        var now = clock.GetUtcNow();
        foreach (var repo in targets)
        {
            var mine = accountsFor(repo, aws).Select(account => reads[account.Id]).ToList();
            if (mine.Count == 0)
                continue;
            repos.Update(repo.FullName, current => apply(current, repo.AwsAccountId, mine, now));
        }
    }

    private static IEnumerable<StoredAccount> accountsFor(StoredRepo repo, IReadOnlyList<StoredAccount> aws) =>
        repo.AwsAccountId is { } id ? aws.Where(account => account.Id == id) : repo.AwsChosen ? [] : aws;

    private static StoredRepo apply(StoredRepo current, string? checkedFor, IReadOnlyList<AccountRead> reads, DateTimeOffset now)
    {
        // Its AWS account changed while this ran: what was read is for another account.
        if (current.AwsAccountId != checkedFor || (checkedFor is null && current.AwsChosen))
            return current;

        var found = reads
            .Where(read => read.Pipelines is not null)
            .Select(read => (read.AccountId, Pipelines: matching(read.Pipelines!, current.FullName)))
            .FirstOrDefault(entry => checkedFor is not null || entry.Pipelines.Count > 0);
        var failed = reads.FirstOrDefault(read => read.Failure is not null)?.Failure;

        // A failure with nothing found keeps the last result; a repo with no AWS account that was found elsewhere takes that one.
        if (failed is not null && found.AccountId is null)
            return current with { PipelineCheckFailed = failed with { At = now } };
        if (checkedFor is null && found.AccountId is null)
            return current with { Pipelines = [], PipelinesCheckedAt = now, PipelineCheckFailed = null };
        return current with
        {
            AwsAccountId = found.AccountId,
            Pipelines = found.Pipelines,
            PipelinesCheckedAt = now,
            PipelineCheckFailed = null,
        };
    }

    private static List<StoredPipeline> matching(IReadOnlyList<AwsPipeline> pipelines, string fullName) =>
        [.. pipelines
            .Select(pipeline => (pipeline, source: pipeline.Sources.FirstOrDefault(source => source.Repo.Equals(fullName, StringComparison.OrdinalIgnoreCase))))
            .Where(entry => entry.source is not null)
            .Select(entry => new StoredPipeline(entry.pipeline.Name, entry.source!.Branch, entry.pipeline.Stages, entry.pipeline.Approval, entry.pipeline.Beanstalk))];

    private async Task<AccountRead> readAsync(StoredAccount account, CancellationToken cancellationToken)
    {
        var aws = account.Aws!;
        try
        {
            var reader = credentials.ReaderFor(aws.Profile, aws.Region);
            if (reader is null)
                return new AccountRead(account.Id, null, new PipelineCheckFailure("profileNotFound", null, default));
            var names = await reader.ListPipelineNamesAsync(cancellationToken);
            var pipelines = await Task.WhenAll(names.Select(name => reader.GetPipelineAsync(name, cancellationToken)));
            return new AccountRead(account.Id, pipelines, null);
        }
        catch (AwsReadException exception)
        {
            logger.LogInformation("Couldn't check the pipelines in account {AccountId}: {Message}", account.Id, exception.Message);
            // A pipeline deleted between the list and its read: the next check lists without it.
            var kind = exception.Kind == "notFound" ? "unreachable" : exception.Kind;
            return new AccountRead(account.Id, null, new PipelineCheckFailure(kind, exception.Action, default));
        }
    }

    /// <summary>One AWS account's pipelines, or why they couldn't be read.</summary>
    /// <param name="AccountId">The AWS account.</param>
    /// <param name="Pipelines">Every pipeline in it; null when the read failed.</param>
    /// <param name="Failure">Why the read failed; null when it didn't.</param>
    private sealed record AccountRead(string AccountId, IReadOnlyList<AwsPipeline>? Pipelines, PipelineCheckFailure? Failure);
}
