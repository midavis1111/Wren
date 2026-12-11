using System.Collections.Concurrent;

namespace Wren.Server.Tests;

/// <summary>How the fake AWS answers for one profile.</summary>
/// <param name="Account">The twelve-digit account it signs in to.</param>
/// <param name="Arn">Who GetCallerIdentity says it is.</param>
/// <param name="Pipelines">How many pipelines ListPipelines finds.</param>
/// <param name="DeniedAction">An action AWS answers AccessDenied to (sts:GetCallerIdentity or codepipeline:ListPipelines).</param>
/// <param name="Unreachable">AWS doesn't answer at all.</param>
public sealed record FakeAwsAccount(string Account, string Arn, int Pipelines, string? DeniedAction = null, bool Unreachable = false);

/// <summary>A pipeline in a fake AWS account, sourcing one repo and branch.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Repo">The repo its source action reads, owner/name.</param>
/// <param name="Branch">The branch it builds.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One stage waits for approval.</param>
/// <param name="Beanstalk">Its Elastic Beanstalk deploy action; null when it deploys another way.</param>
public sealed record FakePipeline(string Name, string Repo, string Branch, int Stages = 3, bool Approval = false, AwsBeanstalkTarget? Beanstalk = null);

/// <summary>One execution of a fake pipeline, as ListPipelineExecutions lists it.</summary>
/// <param name="Id">Its execution id.</param>
/// <param name="Status">InProgress, Succeeded, Failed, Stopped or Superseded.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="UpdatedAt">When it last changed: when it ended, once it has.</param>
/// <param name="Commit">The commit it deploys.</param>
/// <param name="Title">The commit's message.</param>
public sealed record FakeExecution(string Id, string Status, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, string Commit = "9f3c2a1b7e", string Title = "Merge pull request #12");

/// <summary>One stage of a fake pipeline, as GetPipelineState gives it, with its one action.</summary>
/// <param name="Name">The stage's name.</param>
/// <param name="ExecutionId">The execution it last ran for; null if it never ran.</param>
/// <param name="Status">InProgress, Succeeded, Failed or Stopped; null if it never ran.</param>
/// <param name="ChangedAt">When its action last changed state.</param>
/// <param name="AwaitingApproval">Its action is a manual approval waiting on someone.</param>
/// <param name="BuildId">The CodeBuild build its action ran; null for another kind of action.</param>
/// <param name="Error">Its action's error message, when it failed.</param>
public sealed record FakeStageState(string Name, string? ExecutionId, string? Status, DateTimeOffset? ChangedAt = null, bool AwaitingApproval = false, string? BuildId = null, string? Error = null);

/// <summary>
/// AWS faked behind the credentials piece. Profiles are read for real, by Wren's own
/// <see cref="ProfileAwsCredentials"/> from the test's AWS files, so a profile that isn't there is not found; only
/// the calls to AWS are faked, per profile.
/// </summary>
public sealed class FakeAws(string credentialsFile) : IAwsCredentials
{
    private readonly ProfileAwsCredentials _profiles = new(new AwsOptions(credentialsFile), Microsoft.Extensions.Logging.Abstractions.NullLogger<ProfileAwsCredentials>.Instance);

    /// <summary>How AWS answers each profile; a profile not here answers as unreachable.</summary>
    public ConcurrentDictionary<string, FakeAwsAccount> Accounts { get; } = new();

    /// <summary>The pipelines each profile's account has, for ListPipelines and GetPipeline; none for a profile not here.</summary>
    public ConcurrentDictionary<string, FakePipeline[]> Pipelines { get; } = new();

    /// <summary>Each pipeline's executions, newest first, by pipeline name.</summary>
    public ConcurrentDictionary<string, FakeExecution[]> Executions { get; } = new();

    /// <summary>Each pipeline's stages as GetPipelineState gives them, by pipeline name.</summary>
    public ConcurrentDictionary<string, FakeStageState[]> States { get; } = new();

    /// <summary>Pipelines deleted from AWS since Wren saved them, by name: reading one answers not found.</summary>
    public ConcurrentDictionary<string, byte> GonePipelines { get; } = new();

    /// <summary>Each CodeBuild build's CloudWatch log, oldest line first, by build id.</summary>
    public ConcurrentDictionary<string, string[]> BuildLogs { get; } = new();

    /// <summary>Each Beanstalk environment's events, in any order, by environment name.</summary>
    public ConcurrentDictionary<string, AwsBeanstalkEvent[]> BeanstalkEvents { get; } = new();

    /// <summary>Each Beanstalk environment's instances, as DescribeInstancesHealth gives them, by environment name (#67).</summary>
    public ConcurrentDictionary<string, AwsInstanceHealth[]> BeanstalkInstances { get; } = new();

    /// <summary>Each Beanstalk environment's status, as DescribeEnvironments gives it, by environment name; Ready when not here.</summary>
    public ConcurrentDictionary<string, string> BeanstalkStatuses { get; } = new();

    /// <summary>Every DescribeEvents call's environment and start time, in order: a history read reaches weeks back (#69).</summary>
    public ConcurrentQueue<(string Environment, DateTimeOffset Since)> BeanstalkEventReads { get; } = new();

    /// <summary>Every call made to AWS: "profile region action", with the pipeline or build it names after that.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <inheritdoc />
    public IReadOnlyList<AwsProfile> Profiles() => _profiles.Profiles();

    /// <inheritdoc />
    public IAwsReader? ReaderFor(string profile, string region) =>
        Profiles().Any(candidate => candidate.Name == profile) ? new Reader(this, profile, region) : null;

    private sealed class Reader(FakeAws aws, string profile, string region) : IAwsReader
    {
        public Task<AwsCallerIdentity> GetCallerIdentityAsync(CancellationToken cancellationToken)
        {
            var account = answer("sts:GetCallerIdentity");
            return Task.FromResult(new AwsCallerIdentity(account.Account, account.Arn));
        }

        public Task<int> CountPipelinesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(answer("codepipeline:ListPipelines").Pipelines);

        public Task<IReadOnlyList<string>> ListPipelineNamesAsync(CancellationToken cancellationToken)
        {
            answer("codepipeline:ListPipelines");
            return Task.FromResult<IReadOnlyList<string>>([.. definitions().Select(pipeline => pipeline.Name)]);
        }

        public Task<AwsPipeline> GetPipelineAsync(string name, CancellationToken cancellationToken)
        {
            answer("codepipeline:GetPipeline");
            var pipeline = definitions().Single(candidate => candidate.Name == name);
            return Task.FromResult(new AwsPipeline(pipeline.Name, pipeline.Stages, pipeline.Approval, [new AwsPipelineSource(pipeline.Repo, pipeline.Branch)], pipeline.Beanstalk));
        }

        public Task<IReadOnlyList<AwsExecution>> ListPipelineExecutionsAsync(string pipeline, int max, CancellationToken cancellationToken)
        {
            answer("codepipeline:ListPipelineExecutions", pipeline);
            if (aws.GonePipelines.ContainsKey(pipeline))
                throw new AwsReadException("notFound", "codepipeline:ListPipelineExecutions");
            var found = aws.Executions.TryGetValue(pipeline, out var executions) ? executions : [];
            return Task.FromResult<IReadOnlyList<AwsExecution>>([.. found.Take(max).Select(execution =>
                new AwsExecution(execution.Id, execution.Status, execution.StartedAt, execution.UpdatedAt, execution.Commit, execution.Title))]);
        }

        public Task<IReadOnlyList<AwsStageState>> GetPipelineStateAsync(string pipeline, CancellationToken cancellationToken)
        {
            answer("codepipeline:GetPipelineState", pipeline);
            var found = aws.States.TryGetValue(pipeline, out var stages) ? stages : [];
            return Task.FromResult<IReadOnlyList<AwsStageState>>([.. found.Select(stage => new AwsStageState(stage.Name, stage.ExecutionId, stage.Status,
                [new AwsActionState(stage.Name, stage.Status, stage.ChangedAt, stage.AwaitingApproval, stage.BuildId, stage.Error)]))]);
        }

        public Task<IReadOnlyList<string>> GetBuildLogTailAsync(string buildId, int lines, CancellationToken cancellationToken)
        {
            answer("logs:GetLogEvents", buildId);
            var found = aws.BuildLogs.TryGetValue(buildId, out var log) ? log : [];
            return Task.FromResult<IReadOnlyList<string>>([.. found.TakeLast(lines)]);
        }

        public Task<IReadOnlyList<AwsBeanstalkEvent>> DescribeEventsAsync(string application, string environment, DateTimeOffset since, CancellationToken cancellationToken)
        {
            answer("elasticbeanstalk:DescribeEvents", environment);
            aws.BeanstalkEventReads.Enqueue((environment, since));
            var found = aws.BeanstalkEvents.TryGetValue(environment, out var events) ? events : [];
            // Newest first, as DescribeEvents answers.
            return Task.FromResult<IReadOnlyList<AwsBeanstalkEvent>>([.. found.Where(item => item.At >= since).OrderByDescending(item => item.At)]);
        }

        public Task<IReadOnlyList<AwsInstanceHealth>> DescribeInstancesHealthAsync(string environment, CancellationToken cancellationToken)
        {
            answer("elasticbeanstalk:DescribeInstancesHealth", environment);
            return Task.FromResult<IReadOnlyList<AwsInstanceHealth>>(aws.BeanstalkInstances.TryGetValue(environment, out var instances) ? instances : []);
        }

        public Task<IReadOnlyList<AwsEnvironment>> DescribeEnvironmentsAsync(IReadOnlyList<string> environments, CancellationToken cancellationToken)
        {
            answer("elasticbeanstalk:DescribeEnvironments", string.Join(",", environments));
            return Task.FromResult<IReadOnlyList<AwsEnvironment>>([.. environments.Select(name =>
                new AwsEnvironment(name, aws.BeanstalkStatuses.TryGetValue(name, out var status) ? status : "Ready", DateTimeOffset.UtcNow))]);
        }

        private IReadOnlyList<FakePipeline> definitions() => aws.Pipelines.TryGetValue(profile, out var found) ? found : [];

        private FakeAwsAccount answer(string action, string? what = null)
        {
            aws.Calls.Enqueue(what is null ? $"{profile} {region} {action}" : $"{profile} {region} {action} {what}");
            if (!aws.Accounts.TryGetValue(profile, out var account) || account.Unreachable)
                throw new AwsReadException("unreachable", action);
            if (account.DeniedAction == action)
                throw new AwsReadException("accessDenied", action);
            return account;
        }
    }
}
