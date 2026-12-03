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
public sealed record FakePipeline(string Name, string Repo, string Branch, int Stages = 3, bool Approval = false);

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

    /// <summary>Every call made to AWS: "profile region action".</summary>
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
            return Task.FromResult(new AwsPipeline(pipeline.Name, pipeline.Stages, pipeline.Approval, [new AwsPipelineSource(pipeline.Repo, pipeline.Branch)]));
        }

        private IReadOnlyList<FakePipeline> definitions() => aws.Pipelines.TryGetValue(profile, out var found) ? found : [];

        private FakeAwsAccount answer(string action)
        {
            aws.Calls.Enqueue($"{profile} {region} {action}");
            if (!aws.Accounts.TryGetValue(profile, out var account) || account.Unreachable)
                throw new AwsReadException("unreachable", action);
            if (account.DeniedAction == action)
                throw new AwsReadException("accessDenied", action);
            return account;
        }
    }
}
