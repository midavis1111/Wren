using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Wren.Server.Tests;

/// <summary>What the fake GitHub knows about one token.</summary>
/// <param name="Login">The user the token belongs to.</param>
/// <param name="Owner">The account its repos belong to: the user, or an org.</param>
/// <param name="RepoCount">How many repos it can see.</param>
/// <param name="ExpiresAt">When it ends; null for no expiry.</param>
/// <param name="Expired">GitHub turns it away as expired.</param>
/// <param name="CanReadActions">False answers 403 when it reads Actions.</param>
public sealed record FakeToken(string Login, string Owner, int RepoCount, DateTimeOffset? ExpiresAt, bool Expired = false, bool CanReadActions = true);

/// <summary>A GitHub Actions workflow in a fake repo.</summary>
/// <param name="Path">Its file, ".github/workflows/ci.yml".</param>
/// <param name="Name">Its name, "CI".</param>
public sealed record FakeWorkflow(string Path, string Name);

/// <summary>
/// A small GitHub REST API on a loopback port, for the calls Wren's token check makes. A token it doesn't know is
/// a bad token. It pages repo lists the way GitHub does, with a Link header.
/// </summary>
public sealed class FakeGitHub : IAsyncLifetime
{
    private WebApplication? _app;

    /// <summary>The tokens it accepts, by token.</summary>
    public ConcurrentDictionary<string, FakeToken> Tokens { get; } = new();

    /// <summary>Every Authorization header it was sent, to check no request went out without one.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Repos (owner/name) the fake stops listing, as when a token loses access to one.</summary>
    public ConcurrentDictionary<string, byte> Hidden { get; } = new();

    /// <summary>The branches on each repo (owner/name); a repo not here has only main.</summary>
    public ConcurrentDictionary<string, string[]> Branches { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Actions workflows in each repo (owner/name); a repo not here has none.</summary>
    public ConcurrentDictionary<string, FakeWorkflow[]> Workflows { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where Wren's GitHub client should point.</summary>
    public string Url { get; private set; } = "";

    /// <summary>A loopback address with nothing listening: GitHub unreachable.</summary>
    public static string UnreachableUrl() => $"http://127.0.0.1:{RunningServer.FreePort()}";

    /// <summary>GitHub's own expiry header format: "2027-02-28 12:00:00 UTC".</summary>
    public static string ExpiryHeader(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        var port = RunningServer.FreePort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        _app = builder.Build();

        _app.MapGet("/user", (HttpContext context) => answer(context, token => Results.Json(new { login = token.Login })));
        _app.MapGet("/user/repos", (HttpContext context, int? page, int? per_page) => answer(context, token => listRepos(context, token, page ?? 1, per_page ?? 30)));
        _app.MapGet("/repos/{owner}/{repo}/actions/runs", (HttpContext context) =>
            answer(context, token => token.CanReadActions ? Results.Json(new { total_count = 0, workflow_runs = Array.Empty<object>() }) : forbidden()));
        _app.MapGet("/repos/{owner}/{repo}/commits", (HttpContext context) => answer(context, _ => Results.Json(Array.Empty<object>())));
        _app.MapGet("/repos/{owner}/{repo}/branches", (HttpContext context, string owner, string repo) =>
            answer(context, _ => Results.Json((Branches.TryGetValue($"{owner}/{repo}", out var names) ? names : ["main"]).Select(name => new { name }))));
        _app.MapGet("/repos/{owner}/{repo}/actions/workflows", (HttpContext context, string owner, string repo) => answer(context, _ =>
        {
            var found = Workflows.TryGetValue($"{owner}/{repo}", out var files) ? files : [];
            return Results.Json(new { total_count = found.Length, workflows = found.Select(file => new { name = file.Name, path = file.Path, state = "active" }) });
        }));

        await _app.StartAsync();
        Url = $"http://127.0.0.1:{port}";
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    private IResult answer(HttpContext context, Func<FakeToken, IResult> known)
    {
        var header = context.Request.Headers.Authorization.ToString();
        Calls.Enqueue(header);
        var value = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : "";
        if (!Tokens.TryGetValue(value, out var token))
            return Results.Json(new { message = "Bad credentials" }, statusCode: 401);
        if (token.Expired)
            return Results.Json(new { message = "Token expired" }, statusCode: 401);

        if (token.ExpiresAt is { } ends)
            context.Response.Headers["github-authentication-token-expiration"] = ExpiryHeader(ends);
        return known(token);
    }

    private static IResult forbidden() => Results.Json(new { message = "Resource not accessible by personal access token" }, statusCode: 403);

    private IResult listRepos(HttpContext context, FakeToken token, int page, int perPage)
    {
        var all = Enumerable.Range(1, token.RepoCount).Select(index => $"repo-{index:000}")
            .Where(name => !Hidden.ContainsKey($"{token.Owner}/{name}")).ToList();
        var slice = all.Skip((page - 1) * perPage).Take(perPage)
            .Select(name => new { name, full_name = $"{token.Owner}/{name}", owner = new { login = token.Owner }, pushed_at = "2026-11-30T14:10:00Z" });
        if (page * perPage < all.Count)
        {
            var request = context.Request;
            context.Response.Headers.Link = $"<{request.Scheme}://{request.Host}/user/repos?per_page={perPage}&page={page + 1}>; rel=\"next\"";
        }
        return Results.Json(slice);
    }
}
