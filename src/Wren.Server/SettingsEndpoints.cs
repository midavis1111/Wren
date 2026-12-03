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

/// <summary>
/// The Settings API under <c>/api/settings</c>, as <c>web/src/settingsApi.ts</c> calls it: GitHub accounts so far
/// (#22). Every endpoint sits behind <see cref="SameOriginGuard"/>, reads included, and no answer carries a token.
/// </summary>
public static class SettingsEndpoints
{
    /// <summary>A GitHub token this close to its end is expiring soon (spec #20, changed from 14 after the Settings walk).</summary>
    public static readonly TimeSpan ExpiringSoonWithin = TimeSpan.FromDays(7);

    /// <summary>Maps the Settings API.</summary>
    public static void MapSettings(this IEndpointRouteBuilder app)
    {
        var settings = app.MapGroup("/api/settings");
        settings.MapGet("", getSettings);
        settings.MapPost("/accounts/github", addGitHub);
        settings.MapPut("/accounts/{id}/token", replaceToken);
        settings.MapGet("/checks/{checkId}", getCheck);
        settings.MapPut("/accounts/{id}", rename);
        settings.MapPost("/accounts/{id}/check", checkAccountAsync);
        settings.MapPost("/check", checkEverythingAsync);
        settings.MapDelete("/accounts/{id}", remove);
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

    private static IResult getSettings(AccountStore store, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        var accounts = store.All();
        return Results.Json(new
        {
            checkedAt = accounts.Count == 0 ? (DateTimeOffset?)null : accounts.Max(account => account.CheckedAt),
            accounts = accounts.Select(account => view(account, now)).ToArray(),
            watched = Array.Empty<object>(),
            onThisPc = new { sessions = new { hookInstalledAt = (DateTimeOffset?)null }, roots = Array.Empty<string>() },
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
                $"gh-{Guid.NewGuid():N}"[..15], "github", name.Length > 0 ? name : nameFromCheck(found, store.All()),
                now, now, null, stored(found, token, AccountStore.Protect(token)));
            store.Put(account);
            return new OkAnswer(view(account, now));
        });
        return Results.Accepted(value: new { checkId });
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

    private static async Task<IResult> checkAccountAsync(string id, AccountStore store, GitHubCheck check, TimeProvider clock, CancellationToken cancellationToken)
    {
        var account = store.Find(id);
        if (account?.GitHub is null)
            return Results.NotFound();
        await recheckAsync(account, store, check, clock, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> checkEverythingAsync(AccountStore store, GitHubCheck check, TimeProvider clock, CancellationToken cancellationToken)
    {
        await Task.WhenAll(store.All().Where(account => account.GitHub is not null).Select(account => recheckAsync(account, store, check, clock, cancellationToken)));
        return Results.NoContent();
    }

    // The unwatch flag waits for watched repos (#24); with none yet, removing an account breaks nothing.
    private static IResult remove(string id, AccountStore store) =>
        store.Remove(id) ? Results.NoContent() : Results.NotFound();

    /// <summary>Checks a saved account again and records how it went: its health comes from this.</summary>
    private static async Task recheckAsync(StoredAccount account, AccountStore store, GitHubCheck check, TimeProvider clock, CancellationToken cancellationToken)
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
            // Failing since the first failure of this kind in a row.
            var since = current.Failure?.Kind == kind ? current.Failure.Since : now;
            var expiresAt = failure.Kind == "expired" ? failure.EndedAt : current.GitHub?.ExpiresAt;
            return current with { CheckedAt = now, Failure = new AccountFailure(kind, since), GitHub = current.GitHub! with { ExpiresAt = expiresAt } };
        });
    }

    /// <summary>
    /// The name for an account added with Name left empty (as <c>nameFromCheck</c> in settingsModel.ts):
    /// "GitHub · login", or with " in owner" after it when that is in use.
    /// </summary>
    private static string nameFromCheck(GitHubFound found, IReadOnlyList<StoredAccount> accounts)
    {
        var name = $"GitHub · {found.Login}";
        return accounts.Any(account => account.Name == name) ? $"{name} in {found.Owner}" : name;
    }

    // tokenOrLast4: the token, or a saved account's last four when re-checking it.
    private static StoredGitHub stored(GitHubFound found, string tokenOrLast4, string protectedToken) =>
        new(found.Login, found.Owner, tokenOrLast4[^Math.Min(4, tokenOrLast4.Length)..], protectedToken, found.Permissions, found.ExpiresAt, found.RepoCount);

    private static GitHubAccountView view(StoredAccount account, DateTimeOffset now)
    {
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
