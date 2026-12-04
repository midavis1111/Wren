using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>Where Wren reads GitHub, from <c>Wren:GitHub</c>. Tests point it at a fake on loopback.</summary>
/// <param name="ApiUrl">The REST API's base address; https://api.github.com by default.</param>
public sealed record GitHubOptions(Uri ApiUrl)
{
    /// <summary>The name Wren's GitHub HttpClient is registered under.</summary>
    public const string ClientName = "github";

    /// <summary>Reads <c>Wren:GitHub</c>, filling in defaults.</summary>
    public static GitHubOptions From(IConfiguration configuration)
    {
        var url = configuration.GetValue<string?>("Wren:GitHub:ApiUrl");
        return new GitHubOptions(new Uri(string.IsNullOrWhiteSpace(url) ? "https://api.github.com/" : url.TrimEnd('/') + "/"));
    }
}

/// <summary>GitHub answered with an error status.</summary>
/// <param name="status">The status GitHub answered.</param>
/// <param name="message">GitHub's own message, if it sent one.</param>
public sealed class GitHubStatusException(HttpStatusCode status, string? message) : Exception($"GitHub answered {(int)status}: {message}")
{
    /// <summary>The status GitHub answered.</summary>
    public HttpStatusCode Status { get; } = status;

    /// <summary>GitHub's own message ("Bad credentials"), if it sent one.</summary>
    public string? GitHubMessage { get; } = message;
}

/// <summary>A repo a token can see.</summary>
/// <param name="FullName">owner/name.</param>
/// <param name="Owner">The owner's login.</param>
/// <param name="PushedAt">When it was last pushed to; null for none.</param>
public sealed record GitHubRepo(string FullName, string Owner, DateTimeOffset? PushedAt = null)
{
    /// <summary>The repo's name without its owner.</summary>
    public string Name => FullName[(FullName.IndexOf('/') + 1)..];
}

/// <summary>
/// Reads GitHub's REST API with one token. Every call is a GET: Wren never writes to GitHub. Errors come back as
/// <see cref="GitHubStatusException"/>, and no answer at all as <see cref="HttpRequestException"/> or a timeout.
/// </summary>
public sealed class GitHubClient(HttpClient http, string token)
{
    /// <summary>The header GitHub puts a token's expiry in, on every answer to that token.</summary>
    public const string ExpiryHeader = "github-authentication-token-expiration";

    private const int PageSize = 100;

    /// <summary>When the token ends, from the last answer that said; null until one has, or for no expiry.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>The login of the user the token belongs to.</summary>
    public async Task<string> GetLoginAsync(CancellationToken cancellationToken)
    {
        using var response = await sendAsync(new Uri("user", UriKind.Relative), cancellationToken);
        var user = await response.Content.ReadFromJsonAsync<UserAnswer>(cancellationToken);
        return user?.Login ?? throw new GitHubStatusException(response.StatusCode, "No login in the answer");
    }

    /// <summary>Every repo the token can see, following GitHub's pages.</summary>
    public async Task<IReadOnlyList<GitHubRepo>> ListReposAsync(CancellationToken cancellationToken)
    {
        var repos = new List<GitHubRepo>();
        Uri? next = new($"user/repos?per_page={PageSize}", UriKind.Relative);
        while (next is not null)
        {
            using var response = await sendAsync(next, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<RepoAnswer>>(cancellationToken) ?? [];
            repos.AddRange(page.Where(repo => repo.FullName is not null).Select(repo => new GitHubRepo(repo.FullName!, repo.Owner?.Login ?? "", repo.PushedAt)));
            next = nextPage(response);
        }
        return repos;
    }

    /// <summary>Every branch on a repo's remote (owner/name), following GitHub's pages.</summary>
    public async Task<IReadOnlyList<string>> ListBranchesAsync(string fullName, CancellationToken cancellationToken)
    {
        var branches = new List<string>();
        Uri? next = new($"repos/{fullName}/branches?per_page={PageSize}", UriKind.Relative);
        while (next is not null)
        {
            using var response = await sendAsync(next, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<BranchAnswer>>(cancellationToken) ?? [];
            branches.AddRange(page.Where(branch => branch.Name is not null).Select(branch => branch.Name!));
            next = nextPage(response);
        }
        return branches;
    }

    /// <summary>A repo's GitHub Actions workflows (owner/name), following GitHub's pages.</summary>
    public async Task<IReadOnlyList<GitHubWorkflow>> ListWorkflowsAsync(string fullName, CancellationToken cancellationToken)
    {
        var workflows = new List<GitHubWorkflow>();
        Uri? next = new($"repos/{fullName}/actions/workflows?per_page={PageSize}", UriKind.Relative);
        while (next is not null)
        {
            using var response = await sendAsync(next, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<WorkflowsAnswer>(cancellationToken);
            workflows.AddRange((page?.Workflows ?? []).Where(workflow => workflow.Path is not null).Select(workflow => new GitHubWorkflow(workflow.Path!, workflow.Name ?? workflow.Path!)));
            next = nextPage(response);
        }
        return workflows;
    }

    /// <summary>
    /// Whether the token may read a path: false for 403 or 404 (GitHub hides what a token can't see), true for any
    /// answer that isn't an error. 409, an empty repo's commits, is a read that worked.
    /// </summary>
    public async Task<bool> CanReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await sendAsync(new Uri(path, UriKind.Relative), cancellationToken);
            return true;
        }
        catch (GitHubStatusException exception) when (exception.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (GitHubStatusException exception) when (exception.Status is HttpStatusCode.Conflict)
        {
            return true;
        }
    }

    /// <summary>
    /// Reads GitHub's expiry header: "2027-02-28 12:00:00 UTC", or with an offset, "2027-02-28 12:00:00 -0700".
    /// Null when it can't be read.
    /// </summary>
    public static DateTimeOffset? ParseExpiry(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        if (text.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase))
            text = text[..^4] + " +00:00";
        else if (text.Length > 5 && text[^5] is '+' or '-' && text[^4..].All(char.IsAsciiDigit))
            text = text.Insert(text.Length - 2, ":");
        return DateTimeOffset.TryParseExact(text, "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>How many requests the token has left this hour, from the last answer; null until one said.</summary>
    public int? RateRemaining { get; private set; }

    /// <summary>The token's hourly limit, from the last answer; null until one said.</summary>
    public int? RateLimit { get; private set; }

    /// <summary>When the token's hourly count starts again, from the last answer; null until one said.</summary>
    public DateTimeOffset? RateResetAt { get; private set; }

    /// <summary>
    /// A GET that sends <paramref name="etag"/> as If-None-Match: GitHub answers 304 when nothing changed, which
    /// doesn't count against the token's limit. Answers the body (null for a 304) and the new ETag.
    /// </summary>
    public async Task<ConditionalAnswer> GetIfChangedAsync(string path, string? etag, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (etag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var response = await http.SendAsync(request, cancellationToken);
        readHeaders(response);
        if (response.StatusCode == HttpStatusCode.NotModified)
            return new ConditionalAnswer(true, etag, null);
        if (!response.IsSuccessStatusCode)
            throw new GitHubStatusException(response.StatusCode, await readMessageAsync(response, cancellationToken));
        return new ConditionalAnswer(false, response.Headers.ETag?.ToString(), await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private void readHeaders(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues(ExpiryHeader, out var expiry))
            ExpiresAt = ParseExpiry(expiry.FirstOrDefault());
        if (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && int.TryParse(remaining.FirstOrDefault(), out var left))
            RateRemaining = left;
        if (response.Headers.TryGetValues("x-ratelimit-limit", out var limit) && int.TryParse(limit.FirstOrDefault(), out var hourly))
            RateLimit = hourly;
        if (response.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var seconds))
            RateResetAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private async Task<HttpResponseMessage> sendAsync(Uri address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await http.SendAsync(request, cancellationToken);
        readHeaders(response);
        if (response.IsSuccessStatusCode)
            return response;

        using (response)
            throw new GitHubStatusException(response.StatusCode, await readMessageAsync(response, cancellationToken));
    }

    private static async Task<string?> readMessageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorAnswer>(cancellationToken);
            return error?.Message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The Link header's rel="next". Followed only on GitHub's own host, so the token never goes anywhere else.
    private Uri? nextPage(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var links))
            return null;
        foreach (var part in string.Join(",", links).Split(','))
        {
            var pieces = part.Split(';', StringSplitOptions.TrimEntries);
            if (pieces.Length < 2 || !pieces.Skip(1).Any(piece => piece.Equals("rel=\"next\"", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!Uri.TryCreate(pieces[0].Trim('<', '>'), UriKind.Absolute, out var next))
                return null;
            var home = http.BaseAddress!;
            return next.Scheme == home.Scheme && next.Authority.Equals(home.Authority, StringComparison.OrdinalIgnoreCase) ? next : null;
        }
        return null;
    }

    private sealed record UserAnswer(string? Login);

    private sealed record OwnerAnswer(string? Login);

    private sealed record RepoAnswer([property: JsonPropertyName("full_name")] string? FullName, OwnerAnswer? Owner, [property: JsonPropertyName("pushed_at")] DateTimeOffset? PushedAt = null);

    private sealed record ErrorAnswer(string? Message);

    private sealed record BranchAnswer(string? Name);

    private sealed record WorkflowAnswer(string? Name, string? Path);

    private sealed record WorkflowsAnswer(List<WorkflowAnswer>? Workflows);
}

/// <summary>What a conditional GET answered.</summary>
/// <param name="NotModified">GitHub answered 304: nothing changed since the ETag sent.</param>
/// <param name="ETag">The ETag to send next time.</param>
/// <param name="Body">The answer's JSON; null for a 304.</param>
public sealed record ConditionalAnswer(bool NotModified, string? ETag, string? Body);

/// <summary>A GitHub Actions workflow in a repo.</summary>
/// <param name="Path">Its file, ".github/workflows/ci.yml".</param>
/// <param name="Name">Its name, "CI".</param>
public sealed record GitHubWorkflow(string Path, string Name);

/// <summary>Makes GitHub clients on Wren's GitHub HttpClient.</summary>
public sealed class GitHubClients(IHttpClientFactory factory)
{
    /// <summary>A client that reads with this token.</summary>
    public GitHubClient For(string token) => new(factory.CreateClient(GitHubOptions.ClientName), token);
}

/// <summary>
/// Hands out a GitHub client for an account, reading with its saved token: how Ops (Spec B) reads GitHub. The one
/// place a saved token is decrypted for use.
/// </summary>
public interface IGitHubCredentials
{
    /// <summary>A client for the account; null when there is no such GitHub account or its token can't be decrypted.</summary>
    GitHubClient? ClientFor(string accountId);
}

/// <summary>Credentials from <see cref="AccountStore"/>.</summary>
public sealed class GitHubCredentials(AccountStore store, GitHubClients clients, ILogger<GitHubCredentials> logger) : IGitHubCredentials
{
    /// <inheritdoc />
    public GitHubClient? ClientFor(string accountId)
    {
        var github = store.Find(accountId)?.GitHub;
        if (github is null)
            return null;
        try
        {
            return clients.For(AccountStore.Unprotect(github.ProtectedToken));
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException)
        {
            // Saved by another Windows user, or on another PC: Mike pastes the token again.
            logger.LogWarning("The token for account {AccountId} can't be decrypted here", accountId);
            return null;
        }
    }
}
