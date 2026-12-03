using System.Net;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>What a passing GitHub check found.</summary>
/// <param name="Login">The user the token belongs to.</param>
/// <param name="Owner">The user or org whose repos it reads.</param>
/// <param name="RepoCount">How many repos it can see.</param>
/// <param name="Permissions">What it proved it can read.</param>
/// <param name="ExpiresAt">When the token ends; null for none.</param>
public sealed record GitHubFound(string Login, string Owner, int RepoCount, IReadOnlyList<string> Permissions, DateTimeOffset? ExpiresAt);

/// <summary>
/// Why a check failed, as the Settings pages name it. GitHub: badToken, expired (with <see cref="EndedAt"/>),
/// missingPermissions (with <see cref="Missing"/>) or unreachable. AWS: profileNotFound (with <see cref="Profile"/>),
/// accessDenied (with <see cref="Action"/>), signedOut (with <see cref="Profile"/> and <see cref="Since"/>) or unreachable.
/// </summary>
/// <param name="Kind">The failure's name.</param>
/// <param name="EndedAt">When an expired token ended.</param>
/// <param name="Missing">The read permissions a token lacks.</param>
/// <param name="Profile">The AWS profile that isn't on this PC, or whose sign-in ended.</param>
/// <param name="Action">The AWS action that was refused, "codepipeline:ListPipelines".</param>
/// <param name="Since">When an AWS sign-in was found ended.</param>
public sealed record CheckFailure(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Missing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Profile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Action = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null);

/// <summary>How a GitHub check ended: <see cref="Found"/> or <see cref="Failure"/>, never both.</summary>
/// <param name="Found">What a passing check found.</param>
/// <param name="Failure">Why a failing check failed.</param>
public sealed record GitHubCheckResult(GitHubFound? Found, CheckFailure? Failure);

/// <summary>One line of a running check, as the Add account dialog draws it.</summary>
/// <param name="Text">What the step is doing, or found.</param>
/// <param name="State">done, running or pending.</param>
public sealed record CheckStep(string Text, string State);

/// <summary>
/// Checks a GitHub token: who it belongs to, which repos it can see, that it can read Actions and contents, and when
/// it ends. Reads only.
/// </summary>
public sealed class GitHubCheck(GitHubClients clients, TimeProvider clock)
{
    /// <summary>
    /// Runs the check. <paramref name="knownExpiry"/> is when a saved token was last said to end: GitHub turns an
    /// expired token away like a bad one, so a turned-away token past that time is expired.
    /// </summary>
    public async Task<GitHubCheckResult> RunAsync(string token, DateTimeOffset? knownExpiry, Action<IReadOnlyList<CheckStep>> progress, CancellationToken cancellationToken)
    {
        var steps = new CheckSteps(progress,"Asking GitHub about the token", "Reading which repos it can see", "Checking it can read Actions and contents", "Checking when it expires");
        var client = clients.For(token);
        try
        {
            var login = await client.GetLoginAsync(cancellationToken);
            steps.Done($"GitHub answered · {login}");

            var repos = await client.ListReposAsync(cancellationToken);
            var owners = repos.Select(repo => repo.Owner).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // A fine-grained token reads one owner's repos; anything else is named for its user.
            var owner = owners.Count == 1 ? owners[0] : login;
            steps.Done(repos.Count == 1 ? $"It can see 1 repo in {owner}" : $"It can see {repos.Count} repos in {owner}");

            var permissions = new List<string> { "metadata" };
            if (repos.Count > 0)
            {
                var first = repos[0].FullName;
                var missing = new List<string>();
                if (!await client.CanReadAsync($"repos/{first}/actions/runs?per_page=1", cancellationToken))
                    missing.Add("Actions: read");
                if (!await client.CanReadAsync($"repos/{first}/commits?per_page=1", cancellationToken))
                    missing.Add("Contents: read");
                if (missing.Count > 0)
                    return failed(new CheckFailure("missingPermissions", Missing: missing));
                permissions.AddRange(["contents", "actions"]);
            }
            steps.Done("It can read Actions and contents");

            var expiresAt = client.ExpiresAt;
            if (expiresAt is { } ends && ends <= clock.GetUtcNow())
                return failed(new CheckFailure("expired", ends));
            steps.Done(expiresAt is null ? "It never expires" : "It has an expiry date");

            return new GitHubCheckResult(new GitHubFound(login, owner, repos.Count, permissions, expiresAt), null);
        }
        catch (GitHubStatusException exception) when (exception.Status is HttpStatusCode.Unauthorized)
        {
            var now = clock.GetUtcNow();
            var saysExpired = exception.GitHubMessage?.Contains("expired", StringComparison.OrdinalIgnoreCase) == true;
            if (saysExpired || knownExpiry <= now)
                return failed(new CheckFailure("expired", knownExpiry ?? now));
            return failed(new CheckFailure("badToken"));
        }
        catch (GitHubStatusException exception) when (exception.Status is HttpStatusCode.Forbidden && steps.Current == 0)
        {
            // Turned away at the door, not over one permission: a token GitHub won't take.
            return failed(new CheckFailure("badToken"));
        }
        catch (Exception exception) when (exception is GitHubStatusException or HttpRequestException or System.Text.Json.JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // No answer, a timeout, a server error or an answer Wren can't read: GitHub isn't answering as GitHub.
            return failed(new CheckFailure("unreachable"));
        }
    }

    private static GitHubCheckResult failed(CheckFailure failure) => new(null, failure);
}

/// <summary>A check's steps, as the Add account dialog draws them: each is pending, then running, then done with what it found.</summary>
public sealed class CheckSteps
{
    private readonly Action<IReadOnlyList<CheckStep>> _progress;
    private readonly string[] _texts;

    /// <summary>Starts the first step and reports them all.</summary>
    public CheckSteps(Action<IReadOnlyList<CheckStep>> progress, params string[] texts)
    {
        _progress = progress;
        _texts = texts;
        report();
    }

    /// <summary>The step running now.</summary>
    public int Current { get; private set; }

    /// <summary>Ends the running step, saying what it found, and starts the next.</summary>
    public void Done(string found)
    {
        _texts[Current] = found;
        Current++;
        report();
    }

    private void report() =>
        _progress(_texts.Select((text, index) => new CheckStep(text, index < Current ? "done" : index == Current ? "running" : "pending")).ToList());
}
