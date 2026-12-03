namespace Wren.Server;

/// <summary>What a passing AWS check found.</summary>
/// <param name="ProfileKind">sso or keys.</param>
/// <param name="AccountNumber">The twelve-digit account the profile signs in to.</param>
/// <param name="SignedInAs">The user or role it signs in as.</param>
/// <param name="PipelineCount">How many pipelines the region has.</param>
public sealed record AwsFound(string ProfileKind, string AccountNumber, string SignedInAs, int PipelineCount);

/// <summary>How an AWS check ended: <see cref="Found"/> or <see cref="Failure"/>, never both.</summary>
/// <param name="Found">What a passing check found.</param>
/// <param name="Failure">Why a failing check failed.</param>
public sealed record AwsCheckResult(AwsFound? Found, CheckFailure? Failure);

/// <summary>
/// Checks an AWS profile in a region: that it is on this PC, who it signs in as (STS GetCallerIdentity), and how many
/// pipelines it can see (CodePipeline ListPipelines). Reads only.
/// </summary>
public sealed class AwsCheck(IAwsCredentials credentials, TimeProvider clock)
{
    /// <summary>Runs the check, reporting its steps as it goes.</summary>
    public async Task<AwsCheckResult> RunAsync(string profile, string region, Action<IReadOnlyList<CheckStep>> progress, CancellationToken cancellationToken)
    {
        var steps = new CheckSteps(progress, $"Reading the profile {profile}", "Asking AWS who it signs in as", $"Listing pipelines in {region}");
        try
        {
            var kind = credentials.Profiles().FirstOrDefault(candidate => candidate.Name == profile)?.Kind;
            var reader = kind is null ? null : credentials.ReaderFor(profile, region);
            if (reader is null)
                return failed(new CheckFailure("profileNotFound", Profile: profile));
            steps.Done($"Found {profile} ({(kind == "sso" ? "SSO" : "access keys")})");

            var identity = await reader.GetCallerIdentityAsync(cancellationToken);
            var signedInAs = SignedInAs(identity.Arn);
            steps.Done($"Signed in to {identity.Account} as {signedInAs}");

            var count = await reader.CountPipelinesAsync(cancellationToken);
            steps.Done(count == 1 ? $"1 pipeline in {region}" : $"{count} pipelines in {region}");

            return new AwsCheckResult(new AwsFound(kind!, identity.Account, signedInAs, count), null);
        }
        catch (AwsReadException exception)
        {
            return failed(exception.Kind switch
            {
                "accessDenied" => new CheckFailure("accessDenied", Action: exception.Action),
                "signedOut" => new CheckFailure("signedOut", Profile: profile, Since: clock.GetUtcNow()),
                _ => new CheckFailure("unreachable"),
            });
        }
    }

    /// <summary>
    /// Who an ARN names: the user for arn:aws:iam::1:user/wren-laurenshope, the role for
    /// arn:aws:sts::1:assumed-role/WrenRead/session.
    /// </summary>
    public static string SignedInAs(string arn)
    {
        var resource = arn.Split(':', 6) is { Length: 6 } parts ? parts[5] : arn;
        var pieces = resource.Split('/');
        return pieces is ["assumed-role", var role, ..] ? role : pieces[^1];
    }

    private static AwsCheckResult failed(CheckFailure failure) => new(null, failure);
}
