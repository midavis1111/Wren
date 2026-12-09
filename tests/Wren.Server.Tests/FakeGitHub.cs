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

/// <summary>One step of a fake Actions job.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Status">queued, in_progress or completed.</param>
/// <param name="Conclusion">success or failure, once completed.</param>
/// <param name="Number">Its number in the job.</param>
public sealed record FakeStep(string Name, string Status, string? Conclusion, int Number);

/// <summary>One job of a fake Actions run.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Status">queued, in_progress or completed.</param>
/// <param name="Conclusion">success or failure, once completed.</param>
/// <param name="Steps">Its steps.</param>
public sealed record FakeJob(string Name, string Status, string? Conclusion, FakeStep[] Steps);

/// <summary>One fake Actions run.</summary>
/// <param name="Id">Its run id.</param>
/// <param name="WorkflowId">Its workflow's id.</param>
/// <param name="Path">Its workflow file, ".github/workflows/ci.yml".</param>
/// <param name="Branch">The branch it ran on.</param>
/// <param name="Status">queued, in_progress or completed.</param>
/// <param name="Conclusion">success or failure, once completed.</param>
/// <param name="StartedAt">When it started.</param>
/// <param name="UpdatedAt">When it last changed: when it finished, once completed.</param>
/// <param name="Jobs">Its jobs.</param>
/// <param name="HeadSha">The commit it ran on.</param>
/// <param name="Attempt">Which attempt this is: a re-run keeps the id and counts up.</param>
public sealed record FakeRun(long Id, long WorkflowId, string Path, string Branch, string Status, string? Conclusion, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, FakeJob[] Jobs, string HeadSha = "abc1234", int Attempt = 1, string? HtmlUrl = null);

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

    /// <summary>The Actions runs in each repo (owner/name), newest first; a repo not here has none.</summary>
    public ConcurrentDictionary<string, FakeRun[]> Runs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What it answers as each token's remaining requests this hour; 4,999 unless a test says otherwise.</summary>
    public ConcurrentDictionary<string, int> RateRemaining { get; } = new();

    /// <summary>Tokens it answers with its secondary rate limit: a 403 that says so, with requests still left.</summary>
    public ConcurrentDictionary<string, byte> SecondaryLimited { get; } = new();

    /// <summary>Every request: the token's last four, the path with its query, and the status answered.</summary>
    public ConcurrentQueue<(string Token, string Path, int Status)> Requests { get; } = new();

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
        _app.MapGet("/repos/{owner}/{repo}/actions/runs", (HttpContext context, string owner, string repo) =>
            answer(context, token => token.CanReadActions ? cached(context, runsAnswer(runsOf($"{owner}/{repo}"))) : forbidden()));
        _app.MapGet("/repos/{owner}/{repo}/actions/runs/{id:long}/jobs", (HttpContext context, string owner, string repo, long id) => answer(context, token =>
        {
            var run = runsOf($"{owner}/{repo}").FirstOrDefault(candidate => candidate.Id == id);
            if (run is null || !token.CanReadActions)
                return Results.Json(new { message = "Not Found" }, statusCode: 404);
            return cached(context, new
            {
                total_count = run.Jobs.Length,
                jobs = run.Jobs.Select(job => new
                {
                    name = job.Name,
                    status = job.Status,
                    conclusion = job.Conclusion,
                    steps = job.Steps.Select(step => new { name = step.Name, status = step.Status, conclusion = step.Conclusion, number = step.Number }),
                }),
            });
        }));
        _app.MapGet("/repos/{owner}/{repo}/actions/workflows/{id:long}/runs", (HttpContext context, string owner, string repo, long id, string? status, int? per_page) =>
            answer(context, _ => cached(context, runsAnswer([.. runsOf($"{owner}/{repo}")
                .Where(run => run.WorkflowId == id && (status is null || run.Conclusion == status))
                .Take(per_page ?? 30)]))));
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
        var path = context.Request.Path + context.Request.QueryString;
        var last4 = value.Length >= 4 ? value[^4..] : value;
        if (!Tokens.TryGetValue(value, out var token))
        {
            Requests.Enqueue((last4, path, 401));
            return Results.Json(new { message = "Bad credentials" }, statusCode: 401);
        }
        if (token.Expired)
        {
            Requests.Enqueue((last4, path, 401));
            return Results.Json(new { message = "Token expired" }, statusCode: 401);
        }

        if (token.ExpiresAt is { } ends)
            context.Response.Headers["github-authentication-token-expiration"] = ExpiryHeader(ends);
        context.Response.Headers["x-ratelimit-limit"] = "5000";
        context.Response.Headers["x-ratelimit-remaining"] = (RateRemaining.TryGetValue(value, out var left) ? left : 4999).ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["x-ratelimit-reset"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var result = SecondaryLimited.ContainsKey(value)
            ? Results.Json(new { message = "You have exceeded a secondary rate limit. Please wait a few minutes before you try again." }, statusCode: 403)
            : known(token);
        Requests.Enqueue((last4, path, result is IStatusCodeHttpResult { StatusCode: { } status } ? status : 200));
        return result;
    }

    private FakeRun[] runsOf(string repo) => Runs.TryGetValue(repo, out var runs) ? runs : [];

    private static object runsAnswer(FakeRun[] runs) => new
    {
        total_count = runs.Length,
        workflow_runs = runs.Select(run => new
        {
            id = run.Id,
            name = System.IO.Path.GetFileNameWithoutExtension(run.Path),
            path = run.Path,
            workflow_id = run.WorkflowId,
            head_branch = run.Branch,
            head_sha = run.HeadSha,
            status = run.Status,
            conclusion = run.Conclusion,
            created_at = run.StartedAt,
            updated_at = run.UpdatedAt,
            run_started_at = run.StartedAt,
            run_attempt = run.Attempt,
            html_url = run.HtmlUrl,
        }),
    };

    // An answer with an ETag, as GitHub sends: the same ETag back in If-None-Match gets a 304 with no body.
    private static IResult cached(HttpContext context, object body)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(body);
        var etag = $"\"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16]}\"";
        context.Response.Headers.ETag = etag;
        if (context.Request.Headers.IfNoneMatch.ToString() == etag)
            return Results.StatusCode(304);
        return Results.Text(json, "application/json");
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
