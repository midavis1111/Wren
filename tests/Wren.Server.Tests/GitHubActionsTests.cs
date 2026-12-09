using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Wren.Server.Tests;

/// <summary>
/// The GitHub source (#31), through the running host and its board stream, against the fake GitHub: runs read every
/// 200 milliseconds here (every 15 seconds for real).
/// </summary>
public sealed class GitHubActionsTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string PersonalToken = "github_pat_11PERSONAL0fakeTokenForWrenTestsOnly_ps02";
    private const string Repo = "laurenshope/repo-001";
    private const string Personal = "midavis1111/repo-001";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <inheritdoc />
    protected override void ConfigureHost(WebApplicationBuilder builder)
    {
        builder.Configuration["Wren:Ops:GitHubInterval"] = "00:00:00.2";
        builder.Configuration["Wren:Ops:SourceCheckInterval"] = "00:00:00.2";
    }

    private async Task<string> WatchAsync(string token, string owner, params string[] repos)
    {
        GitHub.Tokens[token] = new FakeToken(owner, owner, 3, InNinetyDays);
        var added = await AddGitHubAsync(token);
        var watched = (await SettingsAsync()).GetProperty("watched").EnumerateArray().Select(repo => repo.GetProperty("fullName").GetString()!);
        await ReadAsync("PUT", "/watched", new { repos = watched.Concat(repos).ToArray() }, HttpStatusCode.NoContent);
        return added.GetProperty("account").GetProperty("id").GetString()!;
    }

    private static JsonElement? RepoIn(JsonElement sources, string repo) =>
        sources.GetProperty("github") is { ValueKind: JsonValueKind.Object } github
        && github.GetProperty("data").GetProperty("repos").TryGetProperty(repo, out var found) ? found : null;

    private static JsonElement[] Runs(JsonElement repo) => [.. repo.GetProperty("runs").EnumerateArray()];

    private static FakeStep[] Steps(int total, int at, string atName, string status = "in_progress", string? conclusion = null) =>
    [
        .. Enumerable.Range(1, total).Select(number => number < at
            ? new FakeStep($"Step {number}", "completed", "success", number)
            : number == at ? new FakeStep(atName, status, conclusion, number) : new FakeStep($"Step {number}", status == "in_progress" ? "queued" : "completed", status == "in_progress" ? null : "skipped", number)),
    ];

    private static FakeRun Running(long id, long workflow, string file, string branch, string job, int total, int at, string step, int minutesAgo) =>
        new(id, workflow, $".github/workflows/{file}", branch, "in_progress", null, Now.AddMinutes(-minutesAgo), Now, [new FakeJob(job, "in_progress", null, Steps(total, at, step))]);

    private static FakeRun Finished(long id, long workflow, string file, string branch, bool passed, int minutesAgo, int ranMinutes = 4, FakeJob[]? jobs = null) =>
        new(id, workflow, $".github/workflows/{file}", branch, "completed", passed ? "success" : "failure", Now.AddMinutes(-minutesAgo - ranMinutes), Now.AddMinutes(-minutesAgo), jobs ?? []);

    /// <summary>Two runs started at once on one repo both show as running, each with its job and step.</summary>
    [Fact]
    public async Task Two_runs_at_once_both_show_running_with_their_job_and_step()
    {
        GitHub.Runs[Repo] =
        [
            Running(2, 20, "e2e.yml", "main", "e2e", 4, 3, "Playwright tests", 1),
            Running(1, 10, "ci.yml", "issue-7", "build", 3, 2, "Unit tests", 1),
        ];
        await WatchAsync(WorkToken, "laurenshope", Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found).Length == 2), Repo)!.Value;

        var runs = Runs(repo);
        Assert.All(runs, run => Assert.Equal("running", run.GetProperty("status").GetString()));
        var e2e = runs.Single(run => run.GetProperty("workflow").GetString() == "e2e.yml");
        Assert.Equal("e2e", e2e.GetProperty("job").GetString());
        Assert.Equal("Playwright tests", e2e.GetProperty("step").GetProperty("name").GetString());
        Assert.Equal(3, e2e.GetProperty("step").GetProperty("number").GetInt32());
        Assert.Equal(4, e2e.GetProperty("step").GetProperty("total").GetInt32());
        var ci = runs.Single(run => run.GetProperty("workflow").GetString() == "ci.yml");
        Assert.Equal("issue-7", ci.GetProperty("branch").GetString());
        Assert.Equal("Unit tests", ci.GetProperty("step").GetProperty("name").GetString());
    }

    /// <summary>
    /// A failed run shows the step it failed at, and only the latest finished run of each workflow on a branch that
    /// matters (a deploy branch, or one with a session) shows.
    /// </summary>
    [Fact]
    public async Task A_failed_run_shows_its_step_and_only_the_latest_finished_runs_on_branches_that_matter_show()
    {
        var failedJobs = new[] { new FakeJob("test", "completed", "failure", Steps(7, 5, "Integration tests", "completed", "failure")) };
        GitHub.Runs[Repo] =
        [
            Finished(6, 10, "ci.yml", "main", passed: true, minutesAgo: 5),
            Finished(5, 20, "e2e.yml", "main", passed: true, minutesAgo: 6),
            Finished(4, 10, "ci.yml", "issue-7", passed: false, minutesAgo: 9, jobs: failedJobs),
            // Older than the latest on main: not shown.
            Finished(3, 10, "ci.yml", "main", passed: false, minutesAgo: 30, jobs: failedJobs),
            // No session, no unpushed work, not a deploy branch: not shown.
            Finished(2, 10, "ci.yml", "old-idea", passed: false, minutesAgo: 40, jobs: failedJobs),
        ];
        await WatchAsync(WorkToken, "laurenshope", Repo);
        using var posted = await SessionEvents.PostAsync(Server, SessionEvents.Prompt("s7", Repo, "issue-7"));

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found).Length == 1), Repo)!.Value;

        var failed = Assert.Single(Runs(repo));
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal("issue-7", failed.GetProperty("branch").GetString());
        Assert.Equal("test", failed.GetProperty("job").GetString());
        Assert.Equal("Integration tests", failed.GetProperty("step").GetProperty("name").GetString());
        Assert.Equal(5, failed.GetProperty("step").GetProperty("number").GetInt32());
        Assert.Equal(240, failed.GetProperty("ranSeconds").GetInt32());

        var passed = repo.GetProperty("passed");
        Assert.Equal(2, passed.GetProperty("count").GetInt32());
        Assert.Equal(["main"], passed.GetProperty("branches").EnumerateArray().Select(branch => branch.GetString()));
        Assert.Equal(3, repo.GetProperty("finished").GetArrayLength());
        Assert.DoesNotContain(repo.GetProperty("finished").EnumerateArray(), run => run.GetProperty("branch").GetString() == "old-idea");
    }

    /// <summary>A running run carries its workflow's usual time: the median of its last 10 passing runs.</summary>
    [Fact]
    public async Task A_running_run_carries_the_median_of_its_workflows_last_ten_passing_runs()
    {
        // Twelve passing runs, newest first, taking 4 to 15 minutes; the last 10 take 4 to 13, so the median is 8.5 min.
        var passing = Enumerable.Range(0, 12).Select(index => Finished(100 + index, 10, "ci.yml", "old-branch", passed: true, minutesAgo: 60 + index * 30, ranMinutes: 4 + index));
        GitHub.Runs[Repo] = [Running(1, 10, "ci.yml", "issue-7", "build", 3, 2, "Unit tests", 30), .. passing];
        await WatchAsync(WorkToken, "laurenshope", Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found).Length == 1), Repo)!.Value;

        Assert.Equal(510, Runs(repo)[0].GetProperty("usualSeconds").GetInt32());
        Assert.Equal(10, Runs(repo)[0].GetProperty("usualRuns").GetInt32());
    }

    /// <summary>Every run carries its own page on GitHub, for the Edge's Open link: the one GitHub gives, else the usual one.</summary>
    [Fact]
    public async Task Every_run_carries_its_page_on_GitHub()
    {
        var failedJobs = new[] { new FakeJob("test", "completed", "failure", Steps(7, 5, "Integration tests", "completed", "failure")) };
        GitHub.Runs[Repo] = [Running(41, 10, "ci.yml", "main", "build", 3, 2, "Unit tests", 30) with { HtmlUrl = "https://github.example/laurenshope/repo-001/actions/runs/41" }, Finished(40, 10, "ci.yml", "main", passed: false, minutesAgo: 9, jobs: failedJobs)];
        await WatchAsync(WorkToken, "laurenshope", Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found).Length == 2), Repo)!.Value;

        Assert.Equal(
            ["https://github.example/laurenshope/repo-001/actions/runs/41", "https://github.com/laurenshope/repo-001/actions/runs/40"],
            Runs(repo).Select(run => run.GetProperty("url").GetString()));
        // A running run with no passing history has no usual time, from no runs.
        Assert.Equal(0, Runs(repo)[0].GetProperty("usualRuns").GetInt32());
    }

    /// <summary>An unchanged repo is answered with a 304, and an account whose remaining rate is low isn't read again for now.</summary>
    [Fact]
    public async Task An_unchanged_repo_gets_a_304_and_a_low_rate_makes_Wren_back_off()
    {
        GitHub.Runs[Repo] = [Finished(1, 10, "ci.yml", "main", passed: true, minutesAgo: 5)];
        await WatchAsync(WorkToken, "laurenshope", Repo);
        const string RunsPath = "/repos/laurenshope/repo-001/actions/runs?per_page=50";

        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null);
        await waitForAsync(() => GitHub.Requests.Any(request => request.Path == RunsPath && request.Status == 304));

        // Low on requests: after the next read, Wren waits for the count to start over.
        GitHub.RateRemaining[WorkToken] = 10;
        var seen = GitHub.Requests.Count(request => request.Path == RunsPath);
        await waitForAsync(() => GitHub.Requests.Count(request => request.Path == RunsPath) > seen);
        var after = GitHub.Requests.Count(request => request.Path == RunsPath);
        await Task.Delay(1500);
        Assert.Equal(after, GitHub.Requests.Count(request => request.Path == RunsPath));
    }

    /// <summary>An expired token marks only its account's repos broken and its health expired; the other account's repos stay fresh.</summary>
    [Fact]
    public async Task An_expired_token_breaks_only_its_own_repos_and_marks_its_account_expired()
    {
        GitHub.Runs[Repo] = [Finished(1, 10, "ci.yml", "main", passed: true, minutesAgo: 5)];
        GitHub.Runs[Personal] = [Finished(2, 10, "ci.yml", "main", passed: true, minutesAgo: 5)];
        var work = await WatchAsync(WorkToken, "laurenshope", Repo);
        var personal = await WatchAsync(PersonalToken, "midavis1111", Personal);
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null && RepoIn(candidate, Personal) is not null);

        GitHub.Tokens[WorkToken] = GitHub.Tokens[WorkToken] with { Expired = true };

        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && found.GetProperty("status").GetString() == "broken");
        var github = sources.GetProperty("github");
        Assert.Equal("fresh", github.GetProperty("status").GetString());
        Assert.Equal("Its token expired", RepoIn(sources, Repo)!.Value.GetProperty("problem").GetString());
        Assert.Equal("ok", RepoIn(sources, Personal)!.Value.GetProperty("status").GetString());
        var accounts = github.GetProperty("data").GetProperty("accounts");
        Assert.Equal("broken", accounts.GetProperty(work).GetProperty("status").GetString());
        Assert.Equal("fresh", accounts.GetProperty(personal).GetProperty("status").GetString());

        var health = (await AccountsAsync()).Single(account => account.GetProperty("id").GetString() == work).GetProperty("health");
        Assert.Equal("expired", health.GetProperty("state").GetString());
    }

    /// <summary>A failed run that is run again and fails at another step shows the new step: a re-run keeps the run's id.</summary>
    [Fact]
    public async Task A_rerun_that_fails_again_shows_the_step_its_latest_attempt_failed_at()
    {
        var first = Finished(4, 10, "ci.yml", "main", passed: false, minutesAgo: 9, jobs: [new FakeJob("test", "completed", "failure", Steps(7, 5, "Integration tests", "completed", "failure"))]);
        GitHub.Runs[Repo] = [first];
        await WatchAsync(WorkToken, "laurenshope", Repo);
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found) is [var run] && run.GetProperty("step").GetProperty("name").GetString() == "Integration tests");

        GitHub.Runs[Repo] = [first with { Attempt = 2, UpdatedAt = Now, Jobs = [new FakeJob("build", "completed", "failure", Steps(4, 2, "Compile", "completed", "failure"))] }];

        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found) is [var run] && run.GetProperty("step").GetProperty("name").GetString() == "Compile"), Repo)!.Value;
        Assert.Equal("build", Runs(repo)[0].GetProperty("job").GetString());
    }

    /// <summary>GitHub's secondary rate limit (a 403 with requests left) isn't the repo's fault: it stays readable, and Wren waits.</summary>
    [Fact]
    public async Task A_secondary_rate_limit_leaves_the_repo_ok_and_makes_Wren_wait()
    {
        GitHub.Runs[Repo] = [Finished(1, 10, "ci.yml", "main", passed: true, minutesAgo: 5)];
        await WatchAsync(WorkToken, "laurenshope", Repo);
        const string RunsPath = "/repos/laurenshope/repo-001/actions/runs?per_page=50";
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null);

        GitHub.SecondaryLimited[WorkToken] = 0;
        await waitForAsync(() => GitHub.Requests.Any(request => request.Path == RunsPath && request.Status == 403));

        // Every read after it still shows the repo as it was, and no more requests go out for now.
        var asked = GitHub.Requests.Count(request => request.Path == RunsPath);
        for (var events = 0; events < 20; events++)
        {
            var sources = await stream.NextEventAsync("sources", TimeSpan.FromSeconds(5));
            Assert.Equal("ok", RepoIn(sources, Repo)!.Value.GetProperty("status").GetString());
        }
        Assert.Equal(asked, GitHub.Requests.Count(request => request.Path == RunsPath));
    }

    /// <summary>What Wren keeps of GitHub's answers doesn't grow with every run: a run that ended takes its kept answers with it.</summary>
    [Fact]
    public async Task A_run_that_ended_no_longer_has_its_answers_kept()
    {
        GitHub.Runs[Repo] = [Running(1, 10, "ci.yml", "main", "build", 3, 2, "Unit tests", 1)];
        await WatchAsync(WorkToken, "laurenshope", Repo);
        var reader = Server.Services.GetServices<IHostedService>().OfType<GitHubReader>().Single();
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Runs(found).Length == 1);

        // The run list, the run's jobs and its workflow's passing runs.
        Assert.Equal(3, reader.KeptAnswers);

        GitHub.Runs[Repo] = [Finished(1, 10, "ci.yml", "main", passed: true, minutesAgo: 0)];
        await waitForAsync(() => reader.KeptAnswers == 1);

        // A repo no longer watched keeps nothing.
        await ReadAsync("PUT", "/watched", new { repos = Array.Empty<string>() }, HttpStatusCode.NoContent);
        await waitForAsync(() => reader.KeptAnswers == 0);
    }

    private static async Task waitForAsync(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting");
            await Task.Delay(50);
        }
    }
}
