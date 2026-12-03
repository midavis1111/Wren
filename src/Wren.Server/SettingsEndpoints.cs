using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>An account's health, as Settings shows it.</summary>
/// <param name="State">ok, expiringSoon, expired or failing.</param>
/// <param name="ExpiresAt">When an expiring-soon token ends.</param>
/// <param name="Since">When an expired or failing account broke.</param>
/// <param name="Reason">Why a failing account fails: badToken, unreachable or accessDenied.</param>
public sealed record Health(
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ExpiresAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

/// <summary>A GitHub account as Settings lists it. Never the token: only its last four characters.</summary>
/// <param name="Id">Wren's id for it.</param>
/// <param name="Name">What Settings calls it.</param>
/// <param name="Health">How it is now.</param>
/// <param name="CheckedAt">The last check.</param>
/// <param name="LastGoodAt">The last check that passed.</param>
/// <param name="Login">The user the token belongs to.</param>
/// <param name="Owner">The user or org whose repos it reads.</param>
/// <param name="TokenLast4">The token's last four characters.</param>
/// <param name="Permissions">What it proved it can read.</param>
/// <param name="ExpiresAt">When the token ends; null for none.</param>
/// <param name="RepoCount">How many repos it can see.</param>
public sealed record GitHubAccountView(
    string Id, string Name, Health Health, DateTimeOffset CheckedAt, DateTimeOffset? LastGoodAt,
    string Login, string Owner, string TokenLast4, IReadOnlyList<string> Permissions, DateTimeOffset? ExpiresAt, int RepoCount)
{
    /// <summary>Always github.</summary>
    public string Provider => "github";
}

/// <summary>An AWS account as Settings lists it: its profile and region, and what its last good check found. Never a key.</summary>
/// <param name="Id">Wren's id for it.</param>
/// <param name="Name">What Settings calls it.</param>
/// <param name="Health">How it is now.</param>
/// <param name="CheckedAt">The last check.</param>
/// <param name="LastGoodAt">The last check that passed.</param>
/// <param name="Profile">The profile it signs in with.</param>
/// <param name="ProfileKind">sso or keys.</param>
/// <param name="Region">The region it reads.</param>
/// <param name="AccountNumber">The twelve-digit account.</param>
/// <param name="SignedInAs">The user or role it signs in as.</param>
/// <param name="PipelineCount">How many pipelines the region has.</param>
public sealed record AwsAccountView(
    string Id, string Name, Health Health, DateTimeOffset CheckedAt, DateTimeOffset? LastGoodAt,
    string Profile, string ProfileKind, string Region, string AccountNumber, string SignedInAs, int PipelineCount)
{
    /// <summary>Always aws.</summary>
    public string Provider => "aws";

    /// <summary>Pipelines that build a watched repo: none until watched repos (#24, #26).</summary>
    public int PipelinesOnWatched => 0;

    /// <summary>When an SSO sign-in ends: not read yet, so null.</summary>
    public DateTimeOffset? SignInEndsAt => null;
}

/// <summary>
/// The Settings API under <c>/api/settings</c>, as <c>web/src/settingsApi.ts</c> calls it: GitHub accounts (#22) and
/// AWS accounts (#23). Every endpoint sits behind <see cref="SameOriginGuard"/>, reads included, and no answer
/// carries a token or an AWS key.
/// </summary>
public static partial class SettingsEndpoints
{
    /// <summary>A GitHub token this close to its end is expiring soon (spec #20, changed from 14 after the Settings walk).</summary>
    public static readonly TimeSpan ExpiringSoonWithin = TimeSpan.FromDays(7);

    /// <summary>Maps the Settings API.</summary>
    public static void MapSettings(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/api/settings");
        settings.MapGet("", getSettings);
        settings.MapGet("/aws/profiles", (IAwsCredentials aws) => Results.Json(aws.Profiles()));
        settings.MapPost("/accounts/github", addGitHub);
        settings.MapPost("/accounts/aws", addAws);
        settings.MapPut("/accounts/{id}/token", replaceToken);
        settings.MapPut("/accounts/{id}/aws", changeAws);
        settings.MapGet("/checks/{checkId}", getCheck);
        settings.MapPut("/accounts/{id}", rename);
        settings.MapPost("/accounts/{id}/check", checkAccountAsync);
        settings.MapPost("/check", checkEverythingAsync);
        settings.MapDelete("/accounts/{id}", remove);
        mapWatched(settings);
        mapRepoChecks(settings);
        mapFolders(settings);
    }

    /// <summary>The body of an add: a name (empty to name it from the check) and the token.</summary>
    /// <param name="Name">What Settings calls it; empty for Wren to name it.</param>
    /// <param name="Token">The pasted token.</param>
    public sealed record AddGitHubRequest(string? Name, string? Token);

    /// <summary>The body of a token replace.</summary>
    /// <param name="Token">The new token.</param>
    public sealed record ReplaceTokenRequest(string? Token);

    /// <summary>The body of a rename.</summary>
    /// <param name="Name">The new name.</param>
    public sealed record RenameRequest(string? Name);

    /// <summary>The body of an AWS add: a name (empty to name it from the check), a profile and a region.</summary>
    /// <param name="Name">What Settings calls it; empty for Wren to name it.</param>
    /// <param name="Profile">A profile in the AWS config.</param>
    /// <param name="Region">The region to read, "us-west-2".</param>
    public sealed record AddAwsRequest(string? Name, string? Profile, string? Region);

    /// <summary>The body of an AWS profile change.</summary>
    /// <param name="Profile">A profile in the AWS config.</param>
    /// <param name="Region">The region to read.</param>
    public sealed record ChangeAwsRequest(string? Profile, string? Region);

    // us-west-2, eu-central-1, us-gov-west-1, ap-southeast-5: and nothing that could reach past the region in a host name.
    [System.Text.RegularExpressions.GeneratedRegex("^[a-z]{2}(-[a-z]+)+-[0-9]{1,2}$")]
    private static partial System.Text.RegularExpressions.Regex regionShape();

    private static IResult getSettings(AccountStore store, RepoStore repos, FolderOptions folders, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        var accounts = store.All();
        var accountIds = accounts.Select(account => account.Id).ToHashSet();
        return Results.Json(new
        {
            checkedAt = accounts.Count == 0 ? (DateTimeOffset?)null : accounts.Max(account => account.CheckedAt),
            accounts = accounts.Select(account => view(account, now)).ToArray(),
            watched = repos.All().Select(repo => view(repo, accountIds)).ToArray(),
            onThisPc = new { sessions = new { hookInstalledAt = (DateTimeOffset?)null }, roots = folders.Roots },
            candidateCount = accounts.Sum(account => account.GitHub?.RepoCount ?? 0),
        });
    }

    // Checked first; saved only if the check passes.
    private static IResult addGitHub(AddGitHubRequest body, SettingsChecks checks, GitHubCheck check, AccountStore store, TimeProvider clock)
    {
        var token = body.Token?.Trim();
        if (string.IsNullOrEmpty(token))
            return Results.BadRequest();
        var name = body.Name?.Trim() ?? "";

        var checkId = checks.Start(async (progress, cancellationToken) =>
        {
            var result = await check.RunAsync(token, null, progress, cancellationToken);
            if (result.Found is not { } found)
                return new FailedAnswer(result.Failure!);

            var now = clock.GetUtcNow();
            var account = new StoredAccount(
                $"gh-{Guid.NewGuid():N}"[..15], "github", name.Length > 0 ? name : nameFromCheck($"GitHub · {found.Login}", found.Owner, store.All()),
                now, now, null, stored(found, token, AccountStore.Protect(token)));
            store.Put(account);
            return new OkAnswer(view(account, now));
        });
        return Results.Accepted(value: new { checkId });
    }

    // Checked first; saved only if the check passes. The profile and region are saved, never a key.
    private static IResult addAws(AddAwsRequest body, SettingsChecks checks, AwsCheck check, AccountStore store, TimeProvider clock)
    {
        if (awsTarget(body.Profile, body.Region) is not (string profile, string region))
            return Results.BadRequest();
        var name = body.Name?.Trim() ?? "";

        var checkId = checks.Start(async (progress, cancellationToken) =>
        {
            var result = await check.RunAsync(profile, region, progress, cancellationToken);
            if (result.Found is not { } found)
                return new FailedAnswer(result.Failure!);

            var now = clock.GetUtcNow();
            var account = new StoredAccount(
                $"aws-{Guid.NewGuid():N}"[..16], "aws", name.Length > 0 ? name : nameFromCheck($"AWS · {profile}", region, store.All()),
                now, now, null, null, stored(profile, region, found));
            store.Put(account);
            return new OkAnswer(view(account, now));
        });
        return Results.Accepted(value: new { checkId });
    }

    // The new profile and region are checked first; a failed check leaves the old ones in place.
    private static IResult changeAws(string id, ChangeAwsRequest body, SettingsChecks checks, AwsCheck check, AccountStore store, TimeProvider clock)
    {
        if (awsTarget(body.Profile, body.Region) is not (string profile, string region))
            return Results.BadRequest();
        if (store.Find(id)?.Aws is null)
            return Results.NotFound();

        var checkId = checks.Start(async (progress, cancellationToken) =>
        {
            var result = await check.RunAsync(profile, region, progress, cancellationToken);
            if (result.Found is not { } found)
                return new FailedAnswer(result.Failure!);

            var now = clock.GetUtcNow();
            if (!store.Update(id, current => current with { CheckedAt = now, LastGoodAt = now, Failure = null, Aws = stored(profile, region, found) }))
                return new FailedAnswer(new CheckFailure("removed"));
            return new OkAnswer(view(store.Find(id)!, now));
        });
        return Results.Accepted(value: new { checkId });
    }

    /// <summary>A trimmed profile and region, or null when either is missing or the region isn't a region's shape.</summary>
    private static (string Profile, string Region)? awsTarget(string? profile, string? region)
    {
        var trimmedProfile = profile?.Trim();
        var trimmedRegion = region?.Trim();
        if (string.IsNullOrEmpty(trimmedProfile) || string.IsNullOrEmpty(trimmedRegion) || !regionShape().IsMatch(trimmedRegion))
            return null;
        return (trimmedProfile, trimmedRegion);
    }

    // The new token is checked first; a failed check leaves the old one in place.
    private static IResult replaceToken(string id, ReplaceTokenRequest body, SettingsChecks checks, GitHubCheck check, AccountStore store, TimeProvider clock)
    {
        var token = body.Token?.Trim();
        if (string.IsNullOrEmpty(token))
            return Results.BadRequest();
        if (store.Find(id)?.GitHub is null)
            return Results.NotFound();

        var checkId = checks.Start(async (progress, cancellationToken) =>
        {
            var result = await check.RunAsync(token, null, progress, cancellationToken);
            if (result.Found is not { } found)
                return new FailedAnswer(result.Failure!);

            var now = clock.GetUtcNow();
            var github = stored(found, token, AccountStore.Protect(token));
            if (!store.Update(id, current => current with { CheckedAt = now, LastGoodAt = now, Failure = null, GitHub = github }))
                return new FailedAnswer(new CheckFailure("removed"));
            return new OkAnswer(view(store.Find(id)!, now));
        });
        return Results.Accepted(value: new { checkId });
    }

    private static IResult getCheck(string checkId, SettingsChecks checks) =>
        checks.Find(checkId) is { } answer ? Results.Json(answer) : Results.NotFound();

    private static IResult rename(string id, RenameRequest body, AccountStore store)
    {
        var name = body.Name?.Trim();
        if (string.IsNullOrEmpty(name))
            return Results.BadRequest();
        return store.Update(id, current => current with { Name = name }) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> checkAccountAsync(string id, AccountStore store, RepoReader reader, GitHubCheck github, AwsCheck aws, TimeProvider clock, CancellationToken cancellationToken)
    {
        var account = store.Find(id);
        if (account?.GitHub is null && account?.Aws is null)
            return Results.NotFound();
        await recheckAsync(account, store, github, aws, clock, cancellationToken);
        await reader.RefreshAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> checkEverythingAsync(AccountStore store, RepoReader reader, GitHubCheck github, AwsCheck aws, TimeProvider clock, CancellationToken cancellationToken)
    {
        await Task.WhenAll(store.All().Select(account => recheckAsync(account, store, github, aws, clock, cancellationToken)));
        await reader.RefreshAsync(cancellationToken);
        return Results.NoContent();
    }

    // Answers the watched repos that used the account. With unwatch they stop being watched; without, a GitHub
    // account's repos stay flagged "can't be read" and an AWS account's lose their AWS account and its pipelines.
    private static IResult remove(string id, bool? unwatch, AccountStore store, RepoStore repos)
    {
        var account = store.Find(id);
        if (account is null)
            return Results.NotFound();

        var broken = usedBy(account, repos);
        store.Remove(id);
        if (unwatch == true)
            repos.RemoveWhere(repo => broken.Contains(repo.FullName));
        else if (account.Aws is not null)
            repos.UpdateAll(repo => repo.AwsAccountId == id ? repo.OnAwsAccount(null, chosen: false) : repo);
        else
            repos.UpdateAll(repo => repo.GitHubAccountId == id ? repo with { CantRead = true } : repo);
        return Results.Json(new { broken });
    }

    /// <summary>Checks a saved account again, whichever kind it is, and records how it went: its health comes from this.</summary>
    private static Task recheckAsync(StoredAccount account, AccountStore store, GitHubCheck github, AwsCheck aws, TimeProvider clock, CancellationToken cancellationToken) =>
        account.Aws is not null
            ? recheckAwsAsync(account, store, aws, clock, cancellationToken)
            : account.GitHub is not null
                ? recheckGitHubAsync(account, store, github, clock, cancellationToken)
                : Task.CompletedTask;

    private static async Task recheckAwsAsync(StoredAccount account, AccountStore store, AwsCheck check, TimeProvider clock, CancellationToken cancellationToken)
    {
        var aws = account.Aws!;
        var result = await check.RunAsync(aws.Profile, aws.Region, _ => { }, cancellationToken);

        var now = clock.GetUtcNow();
        store.Update(account.Id, current =>
        {
            // A profile or region changed while this check ran is newer than what was checked: keep it.
            if (current.Aws is not { } saved || saved.Profile != aws.Profile || saved.Region != aws.Region)
                return current;
            if (result.Found is { } found)
                return current with { CheckedAt = now, LastGoodAt = now, Failure = null, Aws = stored(aws.Profile, aws.Region, found) };
            return failing(current, result.Failure!.Kind, now);
        });
    }

    /// <summary>A failed check on a saved account: failing since the first failure of this kind in a row.</summary>
    private static StoredAccount failing(StoredAccount current, string kind, DateTimeOffset now) =>
        current with { CheckedAt = now, Failure = new AccountFailure(kind, current.Failure?.Kind == kind ? current.Failure.Since : now) };

    private static async Task recheckGitHubAsync(StoredAccount account, AccountStore store, GitHubCheck check, TimeProvider clock, CancellationToken cancellationToken)
    {
        var github = account.GitHub!;
        GitHubCheckResult result;
        try
        {
            result = await check.RunAsync(AccountStore.Unprotect(github.ProtectedToken), github.ExpiresAt, _ => { }, cancellationToken);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            // Saved by another Windows user or on another PC: as good as a bad token until Mike pastes it again.
            result = new GitHubCheckResult(null, new CheckFailure("badToken"));
        }

        var now = clock.GetUtcNow();
        store.Update(account.Id, current =>
        {
            // A token replaced while this check ran is newer than what was checked: keep it.
            if (current.GitHub?.ProtectedToken != github.ProtectedToken)
                return current;
            if (result.Found is { } found)
                return current with { CheckedAt = now, LastGoodAt = now, Failure = null, GitHub = stored(found, github.TokenLast4, github.ProtectedToken) };

            var failure = result.Failure!;
            var kind = failure.Kind == "missingPermissions" ? "accessDenied" : failure.Kind;
            var expiresAt = failure.Kind == "expired" ? failure.EndedAt : current.GitHub?.ExpiresAt;
            return failing(current, kind, now) with { GitHub = current.GitHub! with { ExpiresAt = expiresAt } };
        });
    }

    /// <summary>
    /// The name for an account added with Name left empty (as <c>nameFromCheck</c> in settingsModel.ts):
    /// "GitHub · login" or "AWS · profile", with " in " and the owner or region after it when that is in use.
    /// </summary>
    private static string nameFromCheck(string name, string where, IReadOnlyList<StoredAccount> accounts) =>
        accounts.Any(account => account.Name == name) ? $"{name} in {where}" : name;

    private static StoredAws stored(string profile, string region, AwsFound found) =>
        new(profile, region, found.ProfileKind, found.AccountNumber, found.SignedInAs, found.PipelineCount);

    // tokenOrLast4: the token, or a saved account's last four when re-checking it.
    private static StoredGitHub stored(GitHubFound found, string tokenOrLast4, string protectedToken) =>
        new(found.Login, found.Owner, tokenOrLast4[^Math.Min(4, tokenOrLast4.Length)..], protectedToken, found.Permissions, found.ExpiresAt, found.RepoCount);

    /// <summary>An account as Settings lists it: a <see cref="GitHubAccountView"/> or an <see cref="AwsAccountView"/>.</summary>
    private static object view(StoredAccount account, DateTimeOffset now)
    {
        if (account.Aws is { } aws)
        {
            return new AwsAccountView(
                account.Id, account.Name, health(account, now), account.CheckedAt, account.LastGoodAt,
                aws.Profile, aws.ProfileKind, aws.Region, aws.AccountNumber, aws.SignedInAs, aws.PipelineCount);
        }
        var github = account.GitHub!;
        return new GitHubAccountView(
            account.Id, account.Name, health(account, now), account.CheckedAt, account.LastGoodAt,
            github.Login, github.Owner, github.TokenLast4, github.Permissions, github.ExpiresAt, github.RepoCount);
    }

    private static Health health(StoredAccount account, DateTimeOffset now)
    {
        var ends = account.GitHub?.ExpiresAt;
        if (account.Failure is { Kind: "expired" } expired)
            return new Health("expired", Since: ends ?? expired.Since);
        if (account.Failure is { } failing)
            return new Health("failing", Since: failing.Since, Reason: failing.Kind);
        if (ends <= now)
            return new Health("expired", Since: ends);
        if (ends - now <= ExpiringSoonWithin)
            return new Health("expiringSoon", ExpiresAt: ends);
        return new Health("ok");
    }
}
