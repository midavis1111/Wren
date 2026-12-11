using System.Net;
using System.Text.Json;
using Amazon;
using Amazon.CloudWatchLogs;
using Amazon.CloudWatchLogs.Model;
using Amazon.CodeBuild;
using Amazon.CodeBuild.Model;
using Amazon.CodePipeline;
using Amazon.CodePipeline.Model;
using Amazon.ElasticBeanstalk;
using Beanstalk = Amazon.ElasticBeanstalk.Model;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;

namespace Wren.Server;

/// <summary>Where Wren finds the AWS profiles, from <c>Wren:Aws</c>. Tests point it at their own files.</summary>
/// <param name="CredentialsFile">
/// The shared credentials file; its <c>config</c> is read from the same folder. Null for the AWS CLI's own
/// (~/.aws/credentials and ~/.aws/config, or what AWS_SHARED_CREDENTIALS_FILE and AWS_CONFIG_FILE say).
/// </param>
/// <param name="ServiceUrl">
/// For the browser tests only: a loopback address every AWS call goes to, in place of AWS. Null (off) by default; it
/// comes from the host's own configuration at startup, never from a request, and a non-loopback address stops the host.
/// </param>
public sealed record AwsOptions(string? CredentialsFile, Uri? ServiceUrl = null)
{
    /// <summary>Reads <c>Wren:Aws</c>.</summary>
    public static AwsOptions From(IConfiguration configuration)
    {
        var file = configuration.GetValue<string?>("Wren:Aws:CredentialsFile");
        var url = configuration.GetValue<string?>("Wren:Aws:ServiceUrl");
        Uri? serviceUrl = null;
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out serviceUrl) || serviceUrl.Scheme != Uri.UriSchemeHttp || !serviceUrl.IsLoopback)
                throw new System.InvalidOperationException("Wren:Aws:ServiceUrl must be an http address on this PC (loopback).");
        }
        return new AwsOptions(string.IsNullOrWhiteSpace(file) ? null : file, serviceUrl);
    }
}

/// <summary>A profile on this PC, as Add account lists it. Never its keys.</summary>
/// <param name="Name">The profile's name.</param>
/// <param name="Kind">sso, or keys for anything else (access keys, an assumed role).</param>
/// <param name="Account">The SSO account id; empty when the profile doesn't say (the check finds it).</param>
/// <param name="Region">The profile's region; empty when it has none.</param>
public sealed record AwsProfile(string Name, string Kind, string Account, string Region);

/// <summary>Who a profile signs in as.</summary>
/// <param name="Account">The twelve-digit account.</param>
/// <param name="Arn">The user or role it signs in as.</param>
public sealed record AwsCallerIdentity(string Account, string Arn);

/// <summary>
/// An AWS read that failed, named as Settings names it: accessDenied (with <see cref="Action"/>), signedOut or
/// unreachable.
/// </summary>
/// <param name="kind">The failure's name.</param>
/// <param name="action">The AWS action that failed, "codepipeline:ListPipelines".</param>
/// <param name="inner">What the SDK threw.</param>
public sealed class AwsReadException(string kind, string action, Exception? inner = null) : Exception($"{action}: {kind}", inner)
{
    /// <summary>accessDenied, signedOut or unreachable.</summary>
    public string Kind { get; } = kind;

    /// <summary>The AWS action that failed.</summary>
    public string Action { get; } = action;
}

/// <summary>Reads one AWS account, signed in as one profile in one region. Reads only; failures are <see cref="AwsReadException"/>.</summary>
public interface IAwsReader
{
    /// <summary>STS GetCallerIdentity: who the profile signs in as.</summary>
    Task<AwsCallerIdentity> GetCallerIdentityAsync(CancellationToken cancellationToken);

    /// <summary>CodePipeline ListPipelines, every page: how many pipelines the region has.</summary>
    Task<int> CountPipelinesAsync(CancellationToken cancellationToken);

    /// <summary>CodePipeline ListPipelines, every page: every pipeline's name.</summary>
    Task<IReadOnlyList<string>> ListPipelineNamesAsync(CancellationToken cancellationToken);

    /// <summary>CodePipeline GetPipeline: one pipeline's stages and where its source actions read from.</summary>
    Task<AwsPipeline> GetPipelineAsync(string name, CancellationToken cancellationToken);

    /// <summary>CodePipeline ListPipelineExecutions: a pipeline's latest executions, newest first, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<AwsExecution>> ListPipelineExecutionsAsync(string pipeline, int max, CancellationToken cancellationToken);

    /// <summary>CodePipeline GetPipelineState: each stage's latest execution and its actions, in order.</summary>
    Task<IReadOnlyList<AwsStageState>> GetPipelineStateAsync(string pipeline, CancellationToken cancellationToken);

    /// <summary>CodeBuild BatchGetBuilds, then CloudWatch Logs GetLogEvents: the last <paramref name="lines"/> lines of a build's log.</summary>
    Task<IReadOnlyList<string>> GetBuildLogTailAsync(string buildId, int lines, CancellationToken cancellationToken);

    /// <summary>Elastic Beanstalk DescribeEvents, every page: one environment's events since a time, in the order AWS gives them.</summary>
    Task<IReadOnlyList<AwsBeanstalkEvent>> DescribeEventsAsync(string application, string environment, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>Elastic Beanstalk DescribeInstancesHealth, every page: one environment's instances, old and new (#67).</summary>
    Task<IReadOnlyList<AwsInstanceHealth>> DescribeInstancesHealthAsync(string environment, CancellationToken cancellationToken);

    /// <summary>Elastic Beanstalk DescribeEnvironments: the named environments' status, in one call, to find config updates.</summary>
    Task<IReadOnlyList<AwsEnvironment>> DescribeEnvironmentsAsync(IReadOnlyList<string> environments, CancellationToken cancellationToken);
}

/// <summary>A Beanstalk environment, as DescribeEnvironments gives it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Status">Launching, Updating, Ready, Terminating, Terminated, Aborting, LinkingFrom or LinkingTo.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record AwsEnvironment(string Name, string Status, DateTimeOffset UpdatedAt);

/// <summary>One Elastic Beanstalk event, as DescribeEvents gives it.</summary>
/// <param name="At">When Beanstalk logged it.</param>
/// <param name="Severity">TRACE, DEBUG, INFO, WARN, ERROR or FATAL.</param>
/// <param name="Message">What it says.</param>
public sealed record AwsBeanstalkEvent(DateTimeOffset At, string Severity, string Message);

/// <summary>One instance of a Beanstalk environment, as DescribeInstancesHealth gives it (#67).</summary>
/// <param name="Id">Its instance id.</param>
/// <param name="HealthStatus">Its enhanced health: Ok, Warning, Degraded, Severe, Info, Pending, Unknown or NoData.</param>
/// <param name="LaunchedAt">When it launched; null when AWS doesn't say.</param>
/// <param name="VersionLabel">The application version deployed on it; null when none is yet.</param>
public sealed record AwsInstanceHealth(string Id, string HealthStatus, DateTimeOffset? LaunchedAt, string? VersionLabel);

/// <summary>A pipeline's Elastic Beanstalk deploy action, from GetPipeline (#65).</summary>
/// <param name="Stage">The stage it is in, "Deploy".</param>
/// <param name="Action">Its name in that stage, "Deploy-2025".</param>
/// <param name="Application">The Beanstalk application it deploys, "laurens_hope".</param>
/// <param name="Environment">The Beanstalk environment it deploys to, "LaurensHope-Production-2025".</param>
public sealed record AwsBeanstalkTarget(string Stage, string Action, string Application, string Environment);

/// <summary>One pipeline execution, as ListPipelineExecutions lists it.</summary>
/// <param name="Id">Its execution id.</param>
/// <param name="Status">AWS's word for it: InProgress, Succeeded, Failed, Stopped, Stopping, Superseded or Cancelled.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="Commit">The commit its source revision names; null when it has none.</param>
/// <param name="Title">The first line of that commit's message; null when AWS doesn't give it.</param>
public sealed record AwsExecution(string Id, string Status, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, string? Commit, string? Title);

/// <summary>One stage of a pipeline, as GetPipelineState gives it.</summary>
/// <param name="Name">The stage's name.</param>
/// <param name="ExecutionId">The pipeline execution it last ran for; null if it never ran.</param>
/// <param name="Status">Its last run's status (InProgress, Succeeded, Failed, Stopped...); null if it never ran.</param>
/// <param name="Actions">Its actions.</param>
public sealed record AwsStageState(string Name, string? ExecutionId, string? Status, IReadOnlyList<AwsActionState> Actions);

/// <summary>One action of a stage, as GetPipelineState gives it.</summary>
/// <param name="Name">The action's name.</param>
/// <param name="Status">Its latest status; null if it never ran.</param>
/// <param name="ChangedAt">When its status last changed.</param>
/// <param name="AwaitingApproval">A manual approval waiting on someone (AWS gives it a token).</param>
/// <param name="BuildId">The CodeBuild build it ran, "project:uuid"; null for another kind of action.</param>
/// <param name="Error">Its error message, when it failed.</param>
public sealed record AwsActionState(string Name, string? Status, DateTimeOffset? ChangedAt, bool AwaitingApproval, string? BuildId, string? Error);

/// <summary>A pipeline as GetPipeline describes it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One of its stages waits for a manual approval.</param>
/// <param name="Sources">Where its source actions read from.</param>
/// <param name="Beanstalk">Its Elastic Beanstalk deploy action; null when it deploys another way.</param>
public sealed record AwsPipeline(string Name, int Stages, bool Approval, IReadOnlyList<AwsPipelineSource> Sources, AwsBeanstalkTarget? Beanstalk = null);

/// <summary>A pipeline source action's repo and branch.</summary>
/// <param name="Repo">owner/name.</param>
/// <param name="Branch">The branch it builds.</param>
public sealed record AwsPipelineSource(string Repo, string Branch);

/// <summary>
/// How Wren signs in to AWS: the one swappable piece. Today it is named profiles on this PC, through the AWS SDK's
/// profile chain; moving to another sign-in changes only the class behind this.
/// </summary>
public interface IAwsCredentials
{
    /// <summary>Every profile on this PC, read fresh each time.</summary>
    IReadOnlyList<AwsProfile> Profiles();

    /// <summary>A reader signed in as the profile, in the region; null when there is no such profile.</summary>
    IAwsReader? ReaderFor(string profile, string region);
}

/// <summary>Named profiles from the AWS CLI's files, through the SDK. Wren keeps none of their keys.</summary>
public sealed class ProfileAwsCredentials(AwsOptions options, ILogger<ProfileAwsCredentials> logger) : IAwsCredentials
{
    /// <summary>How long Wren waits for AWS, as the Add account dialog says.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public IReadOnlyList<AwsProfile> Profiles()
    {
        try
        {
            return [.. file().ListProfiles()
                .Select(profile => new AwsProfile(profile.Name, isSso(profile) ? "sso" : "keys", profile.Options.SsoAccountId ?? "", profile.Region?.SystemName ?? ""))
                .OrderBy(profile => profile.Name, StringComparer.Ordinal)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't read the AWS profiles");
            return [];
        }
    }

    /// <inheritdoc />
    public IAwsReader? ReaderFor(string profile, string region)
    {
        var source = file();
        if (!source.TryGetProfile(profile, out var found))
            return null;
        if (!AWSCredentialsFactory.TryGetAWSCredentials(found, source, out var credentials))
            throw new AwsReadException("signedOut", "sts:GetCallerIdentity");
        return new SdkAwsReader(credentials, RegionEndpoint.GetBySystemName(region), options.ServiceUrl);
    }

    private SharedCredentialsFile file() =>
        options.CredentialsFile is { } path ? new SharedCredentialsFile(path) : new SharedCredentialsFile();

    private static bool isSso(CredentialProfile profile) =>
        !string.IsNullOrEmpty(profile.Options.SsoStartUrl) || !string.IsNullOrEmpty(profile.Options.SsoSession);
}

/// <summary>Reads AWS through the SDK, naming every failure as an <see cref="AwsReadException"/>.</summary>
public sealed class SdkAwsReader(AWSCredentials credentials, RegionEndpoint region, Uri? serviceUrl = null) : IAwsReader
{
    /// <inheritdoc />
    public Task<AwsCallerIdentity> GetCallerIdentityAsync(CancellationToken cancellationToken) =>
        readAsync("sts:GetCallerIdentity", async () =>
        {
            var config = new AmazonSecurityTokenServiceConfig { RegionEndpoint = region, Timeout = ProfileAwsCredentials.Timeout, MaxErrorRetry = 1 };
            if (serviceUrl is not null)
            {
                config.ServiceURL = serviceUrl.ToString();
                config.AuthenticationRegion = region.SystemName;
            }
            using var sts = new AmazonSecurityTokenServiceClient(credentials, config);
            var identity = await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest(), cancellationToken);
            return new AwsCallerIdentity(identity.Account, identity.Arn);
        }, cancellationToken);

    /// <inheritdoc />
    public Task<int> CountPipelinesAsync(CancellationToken cancellationToken) =>
        readAsync("codepipeline:ListPipelines", async () => (await listPipelineNamesAsync(cancellationToken)).Count, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListPipelineNamesAsync(CancellationToken cancellationToken) =>
        readAsync("codepipeline:ListPipelines", () => listPipelineNamesAsync(cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<AwsPipeline> GetPipelineAsync(string name, CancellationToken cancellationToken) =>
        readAsync("codepipeline:GetPipeline", async () =>
        {
            using var pipelines = codePipeline();
            var answer = await pipelines.GetPipelineAsync(new GetPipelineRequest { Name = name }, cancellationToken);
            var stages = answer.Pipeline?.Stages ?? [];
            var actions = stages.SelectMany(stage => stage.Actions ?? []).ToList();
            var sources = actions
                .Where(action => action.ActionTypeId?.Category == ActionCategory.Source)
                .Select(action => source(action.Configuration ?? []))
                .OfType<AwsPipelineSource>()
                .ToList();
            var approval = actions.Any(action => action.ActionTypeId?.Category == ActionCategory.Approval);
            var beanstalk = stages
                .SelectMany(stage => (stage.Actions ?? []).Select(action => beanstalkTarget(stage.Name, action)))
                .OfType<AwsBeanstalkTarget>()
                .FirstOrDefault();
            return new AwsPipeline(name, stages.Count, approval, sources, beanstalk);
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AwsExecution>> ListPipelineExecutionsAsync(string pipeline, int max, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<AwsExecution>>("codepipeline:ListPipelineExecutions", async () =>
        {
            using var pipelines = codePipeline();
            var answer = await pipelines.ListPipelineExecutionsAsync(new ListPipelineExecutionsRequest { PipelineName = pipeline, MaxResults = max }, cancellationToken);
            return [.. (answer.PipelineExecutionSummaries ?? []).Select(summary =>
            {
                var revision = summary.SourceRevisions?.FirstOrDefault();
                var started = summary.StartTime is { } start ? new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc)) : DateTimeOffset.UtcNow;
                var updated = summary.LastUpdateTime is { } last ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc)) : started;
                return new AwsExecution(summary.PipelineExecutionId, summary.Status?.Value ?? "", started, updated, revision?.RevisionId, title(revision?.RevisionSummary));
            })];
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AwsStageState>> GetPipelineStateAsync(string pipeline, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<AwsStageState>>("codepipeline:GetPipelineState", async () =>
        {
            using var pipelines = codePipeline();
            var answer = await pipelines.GetPipelineStateAsync(new GetPipelineStateRequest { Name = pipeline }, cancellationToken);
            return [.. (answer.StageStates ?? []).Select(stage => new AwsStageState(
                stage.StageName,
                stage.LatestExecution?.PipelineExecutionId,
                stage.LatestExecution?.Status?.Value,
                [.. (stage.ActionStates ?? []).Select(action =>
                {
                    var latest = action.LatestExecution;
                    var codeBuild = action.EntityUrl?.Contains("codebuild", StringComparison.OrdinalIgnoreCase) == true;
                    return new AwsActionState(
                        action.ActionName,
                        latest?.Status?.Value,
                        latest?.LastStatusChange is { } changed ? new DateTimeOffset(DateTime.SpecifyKind(changed, DateTimeKind.Utc)) : null,
                        !string.IsNullOrEmpty(latest?.Token),
                        codeBuild ? latest?.ExternalExecutionId : null,
                        latest?.ErrorDetails?.Message);
                })]))];
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetBuildLogTailAsync(string buildId, int lines, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<string>>("logs:GetLogEvents", async () =>
        {
            using var builds = new AmazonCodeBuildClient(credentials, configure(new AmazonCodeBuildConfig()));
            var found = await builds.BatchGetBuildsAsync(new BatchGetBuildsRequest { Ids = [buildId] }, cancellationToken);
            var logs = found.Builds?.FirstOrDefault()?.Logs;
            if (string.IsNullOrEmpty(logs?.GroupName) || string.IsNullOrEmpty(logs.StreamName))
                return [];
            using var cloudWatch = new AmazonCloudWatchLogsClient(credentials, configure(new AmazonCloudWatchLogsConfig()));
            var events = await cloudWatch.GetLogEventsAsync(
                new GetLogEventsRequest { LogGroupName = logs.GroupName, LogStreamName = logs.StreamName, StartFromHead = false, Limit = lines }, cancellationToken);
            return [.. (events.Events ?? []).Select(line => line.Message.TrimEnd('\r', '\n'))];
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AwsBeanstalkEvent>> DescribeEventsAsync(string application, string environment, DateTimeOffset since, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<AwsBeanstalkEvent>>("elasticbeanstalk:DescribeEvents", async () =>
        {
            using var beanstalk = new AmazonElasticBeanstalkClient(credentials, configure(new AmazonElasticBeanstalkConfig()));
            var events = new List<AwsBeanstalkEvent>();
            string? next = null;
            do
            {
                var page = await beanstalk.DescribeEventsAsync(new Beanstalk.DescribeEventsRequest
                {
                    ApplicationName = application,
                    EnvironmentName = environment,
                    StartTime = since.UtcDateTime,
                    MaxRecords = 1000,
                    NextToken = next,
                }, cancellationToken);
                events.AddRange((page.Events ?? []).Select(item => new AwsBeanstalkEvent(
                    item.EventDate is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : since,
                    item.Severity?.Value ?? "",
                    item.Message ?? "")));
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));
            return events;
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AwsInstanceHealth>> DescribeInstancesHealthAsync(string environment, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<AwsInstanceHealth>>("elasticbeanstalk:DescribeInstancesHealth", async () =>
        {
            using var beanstalk = new AmazonElasticBeanstalkClient(credentials, configure(new AmazonElasticBeanstalkConfig()));
            var instances = new List<AwsInstanceHealth>();
            string? next = null;
            do
            {
                var page = await beanstalk.DescribeInstancesHealthAsync(new Beanstalk.DescribeInstancesHealthRequest
                {
                    EnvironmentName = environment,
                    AttributeNames = ["HealthStatus", "LaunchedAt", "Deployment"],
                    NextToken = next,
                }, cancellationToken);
                instances.AddRange((page.InstanceHealthList ?? []).Select(item => new AwsInstanceHealth(
                    item.InstanceId ?? "",
                    item.HealthStatus ?? "",
                    item.LaunchedAt is { } launched ? new DateTimeOffset(DateTime.SpecifyKind(launched, DateTimeKind.Utc)) : null,
                    string.IsNullOrEmpty(item.Deployment?.VersionLabel) ? null : item.Deployment.VersionLabel)));
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));
            return instances;
        }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AwsEnvironment>> DescribeEnvironmentsAsync(IReadOnlyList<string> environments, CancellationToken cancellationToken) =>
        readAsync<IReadOnlyList<AwsEnvironment>>("elasticbeanstalk:DescribeEnvironments", async () =>
        {
            using var beanstalk = new AmazonElasticBeanstalkClient(credentials, configure(new AmazonElasticBeanstalkConfig()));
            var answer = await beanstalk.DescribeEnvironmentsAsync(new Beanstalk.DescribeEnvironmentsRequest
            {
                EnvironmentNames = [.. environments],
                IncludeDeleted = false,
            }, cancellationToken);
            return [.. (answer.Environments ?? []).Select(item => new AwsEnvironment(
                item.EnvironmentName ?? "",
                item.Status?.Value ?? "",
                item.DateUpdated is { } updated ? new DateTimeOffset(DateTime.SpecifyKind(updated, DateTimeKind.Utc)) : DateTimeOffset.UtcNow))];
        }, cancellationToken);

    // A deploy action whose provider is Elastic Beanstalk names its application and environment in its configuration.
    private static AwsBeanstalkTarget? beanstalkTarget(string stage, ActionDeclaration action) =>
        action.ActionTypeId is { Category: var category, Provider: "ElasticBeanstalk" } && category == ActionCategory.Deploy
        && action.Configuration is { } configuration
        && configuration.TryGetValue("ApplicationName", out var application)
        && configuration.TryGetValue("EnvironmentName", out var environment)
            ? new AwsBeanstalkTarget(stage, action.Name, application, environment)
            : null;

    // CodePipeline's revision summary from a CodeStar connection is JSON with the commit message; older sources give the message itself.
    private static string? title(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
            return null;
        var message = summary;
        if (summary.TrimStart().StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(summary);
                message = json.RootElement.TryGetProperty("CommitMessage", out var commit) ? commit.GetString() ?? "" : "";
            }
            catch (JsonException)
            {
                return null;
            }
        }
        var first = message.Split('\n', 2)[0].Trim();
        return first.Length == 0 ? null : first;
    }

    // A CodeStar connection names the repo as FullRepositoryId and BranchName; the old GitHub (v1) action as Owner, Repo and Branch.
    private static AwsPipelineSource? source(Dictionary<string, string> configuration)
    {
        if (configuration.TryGetValue("FullRepositoryId", out var repo) && configuration.TryGetValue("BranchName", out var branch))
            return new AwsPipelineSource(repo, branch);
        if (configuration.TryGetValue("Owner", out var owner) && configuration.TryGetValue("Repo", out var name) && configuration.TryGetValue("Branch", out var oldBranch))
            return new AwsPipelineSource($"{owner}/{name}", oldBranch);
        return null;
    }

    private async Task<IReadOnlyList<string>> listPipelineNamesAsync(CancellationToken cancellationToken)
    {
        using var pipelines = codePipeline();
        var names = new List<string>();
        string? next = null;
        do
        {
            var page = await pipelines.ListPipelinesAsync(new ListPipelinesRequest { NextToken = next }, cancellationToken);
            names.AddRange((page.Pipelines ?? []).Select(pipeline => pipeline.Name));
            next = page.NextToken;
        }
        while (!string.IsNullOrEmpty(next));
        return names;
    }

    private AmazonCodePipelineClient codePipeline() => new(credentials, configure(new AmazonCodePipelineConfig()));

    // Every client: this region, Wren's timeout, one retry, and the browser tests' fake when there is one.
    private T configure<T>(T config) where T : ClientConfig
    {
        config.RegionEndpoint = region;
        config.Timeout = ProfileAwsCredentials.Timeout;
        config.MaxErrorRetry = 1;
        if (serviceUrl is not null)
        {
            config.ServiceURL = serviceUrl.ToString();
            config.AuthenticationRegion = region.SystemName;
        }
        return config;
    }

    /// <summary>What a failed AWS call means to Settings. Read, not run against real AWS: the tests fake the reader.</summary>
    public static AwsReadException Name(Exception exception, string action)
    {
        var kind = exception switch
        {
            AmazonServiceException { StatusCode: >= HttpStatusCode.InternalServerError } => "unreachable",
            AmazonServiceException { ErrorCode: "ExpiredToken" or "ExpiredTokenException" } => "signedOut",
            // The pipeline is gone from AWS: only it can't be read, the profile is fine.
            AmazonServiceException { ErrorCode: "PipelineNotFoundException" } => "notFound",
            // Too many calls at once: waiting fixes it.
            AmazonServiceException { ErrorCode: "ThrottlingException" or "Throttling" or "TooManyRequestsException" } => "unreachable",
            AmazonServiceException { StatusCode: HttpStatusCode.TooManyRequests } => "unreachable",
            // AccessDenied, and keys AWS doesn't take (InvalidClientTokenId, SignatureDoesNotMatch): this profile may not read.
            AmazonServiceException => "accessDenied",
            // No answer: the SDK wraps the network error, or gives up on time.
            AmazonClientException { InnerException: HttpRequestException or TimeoutException or TaskCanceledException } => "unreachable",
            HttpRequestException or TimeoutException or TaskCanceledException => "unreachable",
            // The SDK couldn't get credentials from the profile: an SSO sign-in that ended, or keys that are missing.
            AmazonClientException => "signedOut",
            _ => "unreachable",
        };
        return new AwsReadException(kind, action, exception);
    }

    // A cancel Wren asked for (it is stopping) goes up as it is; any other failure is named.
    private static async Task<T> readAsync<T>(string action, Func<Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (exception is AmazonClientException or HttpRequestException or TimeoutException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw Name(exception, action);
        }
    }
}
