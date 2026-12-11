using System.Collections.Concurrent;

namespace Wren.Server;

/// <summary>One stage of a pipeline run, as Ops shows it.</summary>
/// <param name="Name">The stage's name in the pipeline.</param>
/// <param name="State">done, running, waiting (an approval waiting on someone), failed, notStarted or notReached.</param>
/// <param name="Seconds">How long it has been running or waiting; null otherwise.</param>
public sealed record PipelineStageView(string Name, string State, int? Seconds);

/// <summary>A bound pipeline's latest run, as Ops shows it.</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Branch">The deploy branch it is bound to.</param>
/// <param name="Status">running, waiting (on an approval), failed, succeeded, stopped or superseded.</param>
/// <param name="Title">The first line of the commit message it deploys; null when AWS doesn't say.</param>
/// <param name="Commit">The commit it deploys, seven characters; null when AWS doesn't say.</param>
/// <param name="StartedAt">When the run started.</param>
/// <param name="FinishedAt">When it ended; null while it runs.</param>
/// <param name="StageNumber">The stage it is on, or failed at, counted from 1; null when finished well.</param>
/// <param name="Stages">Every stage, in order.</param>
/// <param name="FailedStage">The stage it failed at; null otherwise.</param>
/// <param name="Error">The failed action's message; null otherwise.</param>
/// <param name="LogLines">For a failed CodeBuild action, the last lines of its build's log; null otherwise.</param>
/// <param name="Url">The pipeline's page in the AWS console, in its account's region.</param>
/// <param name="Deploy">
/// Where its Elastic Beanstalk deploy stands (#65), while its Beanstalk Deploy action runs and on the run it finished;
/// null for a pipeline that deploys another way, before its deploy starts, or when Beanstalk can't be read.
/// </param>
/// <param name="ConfigUpdate">
/// Not a pipeline run: Beanstalk updating the pipeline's environment by itself (a config change from the Console or the
/// EB CLI), shown on the pipeline while it runs, with no stages or commit.
/// </param>
public sealed record PipelineRunView(
    string Name, string Branch, string Status, string? Title, string? Commit, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int? StageNumber,
    IReadOnlyList<PipelineStageView> Stages, string? FailedStage, string? Error, IReadOnlyList<string>? LogLines, string Url,
    BeanstalkDeployView? Deploy = null, bool ConfigUpdate = false)
{
    /// <summary>A pipeline's page in the AWS console.</summary>
    public static string PageOf(string pipeline, string region) =>
        $"https://{region}.console.aws.amazon.com/codesuite/codepipeline/pipelines/{Uri.EscapeDataString(pipeline)}/view?region={region}";
}

/// <summary>A watched repo's bound pipelines, as the AWS source last read them.</summary>
/// <param name="Repo">owner/name.</param>
/// <param name="AccountId">The AWS account it is read with.</param>
/// <param name="Status">ok, or broken when its account can't be read.</param>
/// <param name="Since">When it went broken; null otherwise.</param>
/// <param name="Problem">Why it is broken, in a few words; null otherwise.</param>
/// <param name="Pipelines">The latest run of each bound pipeline that has run.</param>
public sealed record AwsRepo(string Repo, string AccountId, string Status, DateTimeOffset? Since, string? Problem, IReadOnlyList<PipelineRunView> Pipelines);

/// <summary>What the AWS source read: each watched repo's pipelines, and each AWS account's state.</summary>
/// <param name="Repos">By owner/name.</param>
/// <param name="Accounts">By account id.</param>
public sealed record AwsSource(IReadOnlyDictionary<string, AwsRepo> Repos, IReadOnlyDictionary<string, AccountRead> Accounts)
{
    /// <summary>Nothing read yet.</summary>
    public static AwsSource Empty { get; } = new(new Dictionary<string, AwsRepo>(), new Dictionary<string, AccountRead>());
}

/// <summary>
/// Reads the pipelines bound to every watched repo's deploy branches every <see cref="OpsOptions.AwsInterval"/>, signed in
/// as its AWS account's profile, and reports to <see cref="OpsSources"/>. A running pipeline's state is read every time; a
/// finished one's state, and a failed build's log, are read once. A pipeline whose Deploy action is Elastic Beanstalk has
/// its environment's events and instance health read too, only while that action runs, and once more for the finished run
/// (#65, #67); its past events once per deploy, for the finish time (#69). Every tick, one DescribeEnvironments per
/// account finds those environments updating with no pipeline run (a config change): such an update shows on its
/// pipeline, read the same way, until it ends. A profile AWS turns away marks only its own repos broken, and its health in Settings.
/// </summary>
public sealed class AwsPipelineReader(
    RepoStore repos, AccountStore accounts, IAwsCredentials credentials, OpsSources sources, TimeProvider clock, OpsOptions options,
    ILogger<AwsPipelineReader> logger) : BackgroundService
{
    /// <summary>How many of a pipeline's latest executions are listed.</summary>
    public const int ExecutionsPerRead = 5;

    /// <summary>How many lines of a failed build's log show.</summary>
    public const int LogLines = 20;

    // The failures this reader puts on an account's health, and so may take off again.
    private static readonly string[] OwnKinds = ["accessDenied", "signedOut", "profileNotFound", "unreachable"];

    private readonly ConcurrentDictionary<string, PipelineRunView> _finished = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SourceSlot<bool>> _accountSlots = new();
    private readonly ConcurrentDictionary<string, byte> _healthSet = new();
    private readonly ConcurrentDictionary<string, AwsRepo> _repos = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _brokenSince = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DeployMemo> _deploys = new(StringComparer.Ordinal);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.AwsInterval);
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

    /// <summary>Reads every watched repo's bound pipelines once, account by account, and reports the result.</summary>
    public async Task ReadOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var aws = accounts.All().Where(account => account.Aws is not null).ToDictionary(account => account.Id);
            // A repo whose account has no pipeline bound for it isn't read: Ops leaves out its Pipeline section, as
            // Settings says, where a repo with a bound pipeline that hasn't run says nothing is deploying.
            var watched = repos.All()
                .Where(repo => repo.AwsAccountId is { } id && aws.ContainsKey(id) && repo.BoundPipelines().Any(bound => bound.Pipeline is not null))
                .ToList();
            var groups = watched.GroupBy(repo => repo.AwsAccountId!).ToList();
            var results = await Task.WhenAll(groups.Select(group => readAccountAsync(aws[group.Key], [.. group], cancellationToken)));

            // Repos no longer watched, no longer on an AWS account, or with no pipeline bound any more, leave.
            foreach (var gone in _repos.Keys.Where(name => !watched.Any(repo => repo.FullName.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList())
                _repos.TryRemove(gone, out _);

            var now = clock.GetUtcNow();
            var accountViews = new Dictionary<string, AccountRead>();
            foreach (var group in groups)
            {
                if (_accountSlots.TryGetValue(group.Key, out var slot))
                {
                    lock (slot)
                    {
                        if (slot.View(now) is { } view)
                            accountViews[group.Key] = new AccountRead(view.Status, view.Since, view.ReadAt, view.Problem);
                    }
                }
            }
            var data = new AwsSource(new Dictionary<string, AwsRepo>(_repos, StringComparer.OrdinalIgnoreCase), accountViews);

            if (groups.Count == 0)
                sources.AwsNotConnected();
            else if (results.Contains(AccountResult.Read))
                sources.AwsRead(data);
            else if (results.All(result => result == AccountResult.Broken))
                sources.AwsBroken(groups.Count == 1 ? "Its AWS account can’t be read" : "No AWS account can be read", data);
            else
                sources.AwsFailed(data);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "AWS: the read failed");
            sources.AwsFailed(null);
        }
    }

    private enum AccountResult
    {
        Read,
        Failed,
        Broken,
    }

    private async Task<AccountResult> readAccountAsync(StoredAccount account, IReadOnlyList<StoredRepo> watched, CancellationToken cancellationToken)
    {
        var slot = _accountSlots.GetOrAdd(account.Id, _ => new SourceSlot<bool>(false, OpsOptions.StaleAfter(options.AwsInterval)));
        var aws = account.Aws!;
        try
        {
            var reader = credentials.ReaderFor(aws.Profile, aws.Region);
            if (reader is null)
                return brokenAccount(account.Id, slot, watched, "Its profile isn’t on this PC", "profileNotFound");

            var updating = await updatingAsync(reader, watched, account.Id, cancellationToken);
            var read = new Dictionary<string, AwsRepo>(StringComparer.OrdinalIgnoreCase);
            foreach (var repo in watched)
            {
                var runs = new List<PipelineRunView>();
                foreach (var (branch, pipeline) in repo.BoundPipelines())
                {
                    if (pipeline is null)
                        continue;
                    try
                    {
                        if (await readPipelineAsync(reader, pipeline, branch, aws.Region, updating, cancellationToken) is { } run)
                            runs.Add(run);
                    }
                    catch (AwsReadException exception) when (exception.Kind == "notFound")
                    {
                        // Deleted or renamed in AWS: only it stops showing, until Settings' next check drops it.
                        logger.LogInformation("AWS: pipeline {Pipeline} is no longer in account {AccountId}", pipeline.Name, account.Id);
                    }
                }
                read[repo.FullName] = new AwsRepo(repo.FullName, account.Id, "ok", null, null, runs);
            }
            foreach (var (name, repo) in read)
            {
                _brokenSince.TryRemove(name, out _);
                _repos[name] = repo;
            }
        }
        catch (AwsReadException exception) when (exception.Kind is "accessDenied" or "signedOut")
        {
            logger.LogInformation("AWS: account {AccountId} can't read its pipelines: {Message}", account.Id, exception.Message);
            var problem = exception.Kind == "signedOut" ? "Its profile is signed out" : "Its profile may not read its pipelines";
            return brokenAccount(account.Id, slot, watched, problem, exception.Kind);
        }
        catch (AwsReadException exception)
        {
            // No answer: waiting may fix it, and two read intervals of it make the account stale.
            logger.LogInformation("AWS: couldn't read with account {AccountId}: {Message}", account.Id, exception.Message);
            lock (slot)
                slot.Failed(clock.GetUtcNow());
            return AccountResult.Failed;
        }

        lock (slot)
            slot.Good(clock.GetUtcNow(), true);
        clearHealth(account.Id);
        return AccountResult.Read;
    }

    // The Beanstalk environments the account's bound pipelines deploy to that are updating now, in one call a tick; none
    // to ask about, no call. Wren may not read them (its policy not updated yet): none, and nothing else changes.
    private async Task<IReadOnlyDictionary<string, AwsEnvironment>> updatingAsync(
        IAwsReader reader, IReadOnlyList<StoredRepo> watched, string accountId, CancellationToken cancellationToken)
    {
        var environments = watched
            .SelectMany(repo => repo.BoundPipelines())
            .Select(bound => bound.Pipeline?.Beanstalk?.Environment)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (environments.Count == 0)
            return new Dictionary<string, AwsEnvironment>();
        try
        {
            return (await reader.DescribeEnvironmentsAsync(environments, cancellationToken))
                .Where(environment => environment.Status == "Updating")
                .ToDictionary(environment => environment.Name, StringComparer.Ordinal);
        }
        catch (AwsReadException exception) when (exception.Kind == "accessDenied")
        {
            logger.LogInformation("AWS: account {AccountId} can't read its Beanstalk environments: {Message}", accountId, exception.Message);
            return new Dictionary<string, AwsEnvironment>();
        }
    }

    // The pipeline's latest run, or, while Beanstalk updates its environment and the pipeline isn't running (a config
    // change from the Console or the EB CLI), that update as a run of its own.
    private async Task<PipelineRunView?> readPipelineAsync(
        IAwsReader reader, StoredPipeline stored, string branch, string region, IReadOnlyDictionary<string, AwsEnvironment> updating, CancellationToken cancellationToken)
    {
        var run = await readRunAsync(reader, stored, branch, region, cancellationToken);
        if (stored.Beanstalk is { } target && updating.TryGetValue(target.Environment, out var environment) && run?.Status is not ("running" or "waiting"))
            return await configUpdateAsync(reader, stored, target, environment, branch, region, cancellationToken) ?? run;
        return run;
    }

    /// <summary>How far back a config update's events are read for its start: longer than any Lauren's Hope update takes.</summary>
    public static readonly TimeSpan ConfigLookback = TimeSpan.FromHours(2);

    // A config update's run: started at its update's start, with the deploy progress line when it replaces servers.
    // A change that replaces none logs no update start, so it shows with no line, from its own event or the
    // environment's last change. Null when Wren may not read its events: the pipeline shows its own run.
    private async Task<PipelineRunView?> configUpdateAsync(
        IAwsReader reader, StoredPipeline stored, AwsBeanstalkTarget target, AwsEnvironment environment, string branch, string region, CancellationToken cancellationToken)
    {
        try
        {
            var events = await reader.DescribeEventsAsync(target.Application, target.Environment, clock.GetUtcNow() - ConfigLookback, cancellationToken);
            var ordered = events.OrderBy(item => item.At).ToList();
            var startedAt = ordered.LastOrDefault(item => item.Message.Contains("configuration settings", StringComparison.Ordinal))?.At ?? environment.UpdatedAt;
            BeanstalkDeployView? deploy = null;
            if (ordered.LastOrDefault(BeanstalkSteps.IsUpdateStart) is { } start)
            {
                deploy = await beanstalkAsync(reader, target, ordered, start.At, true, cancellationToken);
                // An update that already ended isn't this one.
                if (deploy is { FinishedAt: not null })
                    deploy = null;
                else if (deploy is not null)
                    startedAt = start.At;
            }
            return new PipelineRunView(
                stored.Name, branch, "running", null, null, startedAt, null, null, [], null, null, null, PipelineRunView.PageOf(stored.Name, region), deploy, ConfigUpdate: true);
        }
        catch (AwsReadException exception) when (exception.Kind == "accessDenied")
        {
            logger.LogInformation("AWS: can't read Beanstalk environment {Environment}: {Message}", target.Environment, exception.Message);
            return null;
        }
    }

    // The pipeline's latest execution: read every time while it runs, once when it has finished.
    private async Task<PipelineRunView?> readRunAsync(IAwsReader reader, StoredPipeline stored, string branch, string region, CancellationToken cancellationToken)
    {
        var pipeline = stored.Name;
        var executions = await reader.ListPipelineExecutionsAsync(pipeline, ExecutionsPerRead, cancellationToken);
        if (executions.FirstOrDefault() is not { } latest)
            return null;

        var key = $"{pipeline}/{latest.Id}";
        var running = latest.Status is "InProgress" or "Stopping";
        if (!running && _finished.TryGetValue(key, out var finished))
            return finished with { Branch = branch };

        var states = await reader.GetPipelineStateAsync(pipeline, cancellationToken);
        var run = view(pipeline, branch, latest, states, clock.GetUtcNow()) with { Url = PipelineRunView.PageOf(pipeline, region) };
        if (stored.Beanstalk is { } target)
            run = run with { Deploy = await deployAsync(reader, target, latest, states, running, cancellationToken) };
        if (running)
            return run;

        if (run.Status == "failed" && failedBuild(latest, states) is { } buildId)
            run = run with { LogLines = await logTailAsync(reader, buildId, cancellationToken) };

        // Only the latest finished execution of each pipeline is kept.
        foreach (var old in _finished.Keys.Where(candidate => candidate.StartsWith(pipeline + "/", StringComparison.Ordinal) && candidate != key).ToList())
            _finished.TryRemove(old, out _);
        _finished[key] = run;
        return run;
    }

    // The run's Beanstalk deploy: read while its Deploy action runs, and for a finished run whose Deploy action ran. A
    // running pipeline past its Deploy action shows none until the run finishes. Beanstalk Wren may not read (its policy
    // not updated yet) drops the progress and nothing else.
    private async Task<BeanstalkDeployView?> deployAsync(
        IAwsReader reader, AwsBeanstalkTarget target, AwsExecution execution, IReadOnlyList<AwsStageState> states, bool running, CancellationToken cancellationToken)
    {
        var action = states.FirstOrDefault(stage => stage.Name == target.Stage && stage.ExecutionId == execution.Id)?
            .Actions.FirstOrDefault(candidate => candidate.Name == target.Action);
        // While it runs, its update is the first after the action started; once finished, the action's time is its end,
        // so the update is the first after the run started.
        DateTimeOffset? after = action switch
        {
            { Status: "InProgress", ChangedAt: { } started } => started,
            { Status: not null and not "InProgress" } when !running => execution.StartedAt,
            _ => null,
        };
        if (after is null)
            return null;
        try
        {
            var events = await reader.DescribeEventsAsync(target.Application, target.Environment, after.Value - BeanstalkSteps.Grace, cancellationToken);
            return await beanstalkAsync(reader, target, events, after.Value, running, cancellationToken);
        }
        catch (AwsReadException exception) when (exception.Kind == "accessDenied")
        {
            logger.LogInformation("AWS: can't read Beanstalk environment {Environment}: {Message}", target.Environment, exception.Message);
            return null;
        }
    }

    // Where the update that started at or after `after` stands, from its events and the environment's instances; null
    // before Beanstalk logs its start.
    private async Task<BeanstalkDeployView?> beanstalkAsync(
        IAwsReader reader, AwsBeanstalkTarget target, IReadOnlyList<AwsBeanstalkEvent> events, DateTimeOffset after, bool running, CancellationToken cancellationToken)
    {
        if (BeanstalkSteps.Read(target.Environment, events, after, null) is not { StartedAt: { } startedAt })
            return null;
        var instances = await reader.DescribeInstancesHealthAsync(target.Environment, cancellationToken);

        // What this deploy has learned so far: the servers it started with, then its history, read once.
        var memo = _deploys.TryGetValue(target.Environment, out var known) && known.StartedAt == startedAt ? known : new DeployMemo(startedAt, null, null);
        var deploy = BeanstalkSteps.Read(target.Environment, events, after, memo.Target, instances)!;
        // The read never counts fewer than the memo, so its count replaces the memo's (one read too low grows back).
        memo = memo with { Target = deploy.Target ?? memo.Target };
        if (running && !deploy.Failed && deploy.FinishedAt is null)
        {
            if (memo.History is null)
            {
                var past = await reader.DescribeEventsAsync(target.Application, target.Environment, startedAt - BeanstalkHistory.Window, cancellationToken);
                memo = memo with { History = BeanstalkHistory.From(past, startedAt) };
            }
            deploy = BeanstalkSteps.Read(target.Environment, events, after, memo.Target, instances, memo.History, clock.GetUtcNow())!;
        }
        _deploys[target.Environment] = memo;
        return deploy;
    }

    /// <summary>What one Beanstalk deploy has read that doesn't change while it runs, kept per environment.</summary>
    /// <param name="StartedAt">When its update started: a new one replaces this.</param>
    /// <param name="Target">The servers serving when it started, from its first instance read (#67), raised when a later read counts more.</param>
    /// <param name="History">Its environment's past deploys, read once (#69).</param>
    private sealed record DeployMemo(DateTimeOffset StartedAt, int? Target, BeanstalkHistory? History);

    // A log Wren may not read (no CloudWatch Logs permission) shows nothing; the pipeline still shows.
    private async Task<IReadOnlyList<string>?> logTailAsync(IAwsReader reader, string buildId, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.GetBuildLogTailAsync(buildId, LogLines, cancellationToken);
        }
        catch (AwsReadException exception) when (exception.Kind == "accessDenied")
        {
            logger.LogInformation("AWS: can't read the log of build {BuildId}: {Message}", buildId, exception.Message);
            return null;
        }
    }

    private static string? failedBuild(AwsExecution execution, IReadOnlyList<AwsStageState> states) =>
        states.Where(stage => stage.ExecutionId == execution.Id && stage.Status == "Failed")
            .SelectMany(stage => stage.Actions)
            .FirstOrDefault(action => action.Status == "Failed" && action.BuildId is not null)?.BuildId;

    private static PipelineRunView view(string pipeline, string branch, AwsExecution execution, IReadOnlyList<AwsStageState> states, DateTimeOffset now)
    {
        var stages = states.Select(stage =>
        {
            if (stage.ExecutionId != execution.Id)
                return new PipelineStageView(stage.Name, execution.Status == "Succeeded" ? "done" : "notReached", null);
            var waiting = stage.Actions.Any(action => action.AwaitingApproval);
            var state = stage.Status switch
            {
                "InProgress" or "Stopping" => waiting ? "waiting" : "running",
                "Succeeded" => "done",
                "Failed" or "Stopped" or "Cancelled" => "failed",
                _ => "notStarted",
            };
            int? seconds = null;
            if (state is "running" or "waiting"
                && stage.Actions.Where(action => action.Status == "InProgress" && action.ChangedAt is not null).Select(action => action.ChangedAt!.Value).DefaultIfEmpty().Min() is { } since
                && since != default)
                seconds = (int)Math.Max(0, (now - since).TotalSeconds);
            return new PipelineStageView(stage.Name, state, seconds);
        }).ToList();

        var current = stages.FindIndex(stage => stage.State is "running" or "waiting" or "failed");
        var failed = stages.FirstOrDefault(stage => stage.State == "failed");
        var error = failed is null ? null
            : states.Single(stage => stage.Name == failed.Name).Actions.FirstOrDefault(action => action.Error is not null)?.Error;
        var status = execution.Status switch
        {
            "InProgress" or "Stopping" => stages.Any(stage => stage.State == "waiting") ? "waiting" : "running",
            "Succeeded" => "succeeded",
            "Failed" => "failed",
            "Superseded" => "superseded",
            _ => "stopped",
        };
        var commit = execution.Commit is { Length: > 7 } full ? full[..7] : execution.Commit;
        return new PipelineRunView(
            pipeline, branch, status, execution.Title, commit, execution.StartedAt, status is "running" or "waiting" ? null : execution.UpdatedAt,
            current < 0 ? null : current + 1, stages, failed?.Name, error, null, "");
    }

    private AccountResult brokenAccount(string accountId, SourceSlot<bool> slot, IReadOnlyList<StoredRepo> watched, string problem, string kind)
    {
        var now = clock.GetUtcNow();
        lock (slot)
            slot.Broken(now, problem);
        foreach (var repo in watched)
        {
            var since = _brokenSince.GetOrAdd(repo.FullName, _ => now);
            var last = _repos.TryGetValue(repo.FullName, out var known) ? known.Pipelines : [];
            _repos[repo.FullName] = new AwsRepo(repo.FullName, accountId, "broken", since, problem, last);
        }
        // Settings shows the account's health from this, as if its own check had failed.
        _healthSet[accountId] = 0;
        accounts.Update(accountId, current => current.Failure?.Kind == kind ? current : current with { CheckedAt = now, Failure = new AccountFailure(kind, now) });
        return AccountResult.Broken;
    }

    // A good read proves the profile works again, if this reader was the one that said it didn't.
    private void clearHealth(string accountId)
    {
        if (!_healthSet.TryRemove(accountId, out _))
            return;
        var now = clock.GetUtcNow();
        accounts.Update(accountId, current => current.Failure is { } failure && OwnKinds.Contains(failure.Kind)
            ? current with { CheckedAt = now, LastGoodAt = now, Failure = null }
            : current);
    }
}
