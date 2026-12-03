using System.Net;
using Amazon;
using Amazon.CodePipeline;
using Amazon.CodePipeline.Model;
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
                throw new InvalidOperationException("Wren:Aws:ServiceUrl must be an http address on this PC (loopback).");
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
}

/// <summary>A pipeline as GetPipeline describes it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One of its stages waits for a manual approval.</param>
/// <param name="Sources">Where its source actions read from.</param>
public sealed record AwsPipeline(string Name, int Stages, bool Approval, IReadOnlyList<AwsPipelineSource> Sources);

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
            return new AwsPipeline(name, stages.Count, approval, sources);
        }, cancellationToken);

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

    private AmazonCodePipelineClient codePipeline()
    {
        var config = new AmazonCodePipelineConfig { RegionEndpoint = region, Timeout = ProfileAwsCredentials.Timeout, MaxErrorRetry = 1 };
        if (serviceUrl is not null)
        {
            config.ServiceURL = serviceUrl.ToString();
            config.AuthenticationRegion = region.SystemName;
        }
        return new AmazonCodePipelineClient(credentials, config);
    }

    /// <summary>What a failed AWS call means to Settings. Read, not run against real AWS: the tests fake the reader.</summary>
    public static AwsReadException Name(Exception exception, string action)
    {
        var kind = exception switch
        {
            AmazonServiceException { StatusCode: >= HttpStatusCode.InternalServerError } => "unreachable",
            AmazonServiceException { ErrorCode: "ExpiredToken" or "ExpiredTokenException" } => "signedOut",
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
