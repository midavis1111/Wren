using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, GitHub Actions runs (#37): each run event in the catalog, fired through the test API and read back as a
/// page would read it, from the board stream's sources.
/// </summary>
public sealed partial class TestModeTests
{
    private static readonly string[] RunEvents =
        ["run-queued", "run-starts", "run-advances", "run-passes", "run-fails", "run-cancelled", "run-slow", "runs-start-together"];

    /// <summary>Every run event is in the catalog under GitHub, in Ops, each with its label.</summary>
    [Fact]
    public async Task The_catalog_lists_every_run_event_under_github()
    {
        var server = await startAsync();

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var github = Assert.Single(ops.GetProperty("groups").EnumerateArray(), group => group.GetProperty("name").GetString() == "GitHub");

        Assert.Equal(RunEvents, github.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(github.GetProperty("events").EnumerateArray(), entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString())));
    }

    /// <summary>A queued run shows on a simulated repo with no job or step yet, and the GitHub source is fresh.</summary>
    [Fact]
    public async Task A_simulated_run_is_queued()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-queued"));

        var github = await simulatedGitHubAsync(server);
        Assert.Equal("fresh", github.GetProperty("status").GetString());
        var (repo, run) = Assert.Single(runsIn(github));
        Assert.Contains(repo, Simulator.Repos.Select(simulated => simulated.Name));
        Assert.Equal("queued", run.GetProperty("status").GetString());
        Assert.EndsWith(".yml", run.GetProperty("workflow").GetString());
        Assert.False(string.IsNullOrEmpty(run.GetProperty("branch").GetString()));
        Assert.Equal(JsonValueKind.Null, run.GetProperty("job").ValueKind);
        Assert.Equal(JsonValueKind.Null, run.GetProperty("step").ValueKind);
    }

    /// <summary>A queued run starts: running on its first job's first step, on pace against its usual time.</summary>
    [Fact]
    public async Task A_simulated_run_starts_on_its_first_step()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "run-queued");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-starts"));

        var (_, run) = Assert.Single(runsIn(await simulatedGitHubAsync(server)));
        Assert.Equal("running", run.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(run.GetProperty("job").GetString()));
        Assert.Equal(1, run.GetProperty("step").GetProperty("number").GetInt32());
        Assert.True(run.GetProperty("step").GetProperty("total").GetInt32() > 1);
        Assert.True(elapsedSeconds(run) < run.GetProperty("usualSeconds").GetInt32());
        // Nothing is queued any more.
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "run-starts"));
    }

    /// <summary>A running run moves a step at a time, on to its next job, until it has no step left.</summary>
    [Fact]
    public async Task A_simulated_run_advances_through_its_steps_and_jobs()
    {
        var server = await runningRunAsync();
        var at = new List<(string? Job, int Step)> { position(Assert.Single(runsIn(await simulatedGitHubAsync(server))).Run) };

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-advances"));
        at.Add(position(Assert.Single(runsIn(await simulatedGitHubAsync(server))).Run));
        Assert.Equal((at[0].Job, 2), at[1]);

        while (await fireAsync(server, "run-advances") == HttpStatusCode.NoContent)
        {
            at.Add(position(Assert.Single(runsIn(await simulatedGitHubAsync(server))).Run));
            Assert.True(at.Count < 50, "The run never ran out of steps.");
        }

        Assert.Equal(at.Count, at.Distinct().Count());
        Assert.True(at.Select(place => place.Job).Distinct().Count() > 1, "The run never moved to another job.");
        Assert.False(eventOf(await stateAsync(server), "run-advances").GetProperty("available").GetBoolean());
    }

    /// <summary>
    /// Several workflows start at once on one repo, each with its job and step, one with a name long enough to wrap;
    /// advancing moves only one of them.
    /// </summary>
    [Fact]
    public async Task Several_simulated_workflows_start_at_once_and_advancing_moves_only_one()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "runs-start-together"));

        var started = runsIn(await simulatedGitHubAsync(server));
        Assert.True(started.Count >= 2);
        Assert.Single(started.Select(entry => entry.Repo).Distinct());
        Assert.Equal(started.Count, started.Select(entry => entry.Run.GetProperty("workflow").GetString()).Distinct().Count());
        Assert.Equal(started.Count, started.Select(entry => entry.Run.GetProperty("id").GetInt64()).Distinct().Count());
        Assert.All(started, entry =>
        {
            Assert.Equal("running", entry.Run.GetProperty("status").GetString());
            Assert.False(string.IsNullOrEmpty(entry.Run.GetProperty("job").GetString()));
            Assert.False(string.IsNullOrEmpty(entry.Run.GetProperty("step").GetProperty("name").GetString()));
        });
        Assert.Contains(started, entry => entry.Run.GetProperty("workflow").GetString()!.Length >= 40);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-advances"));

        var advanced = runsIn(await simulatedGitHubAsync(server)).ToDictionary(entry => entry.Run.GetProperty("id").GetInt64(), entry => position(entry.Run));
        Assert.Single(started, entry => advanced[entry.Run.GetProperty("id").GetInt64()] != position(entry.Run));
    }

    /// <summary>A running run fails at the step it was on: its job, its step, how long it ran, and a failed finished run.</summary>
    [Fact]
    public async Task A_simulated_run_fails_at_its_step()
    {
        var server = await runningRunAsync();
        await fireAsync(server, "run-advances");
        var before = Assert.Single(runsIn(await simulatedGitHubAsync(server))).Run;

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-fails"));

        var github = await simulatedGitHubAsync(server);
        var (repo, failed) = Assert.Single(runsIn(github));
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal(position(before), position(failed));
        Assert.Equal(before.GetProperty("step").GetProperty("name").GetString(), failed.GetProperty("step").GetProperty("name").GetString());
        Assert.True(failed.GetProperty("ranSeconds").GetInt32() >= 0);
        var finished = Assert.Single(github.GetProperty("data").GetProperty("repos").GetProperty(repo).GetProperty("finished").EnumerateArray());
        Assert.False(finished.GetProperty("passed").GetBoolean());
        Assert.Equal(failed.GetProperty("branch").GetString(), finished.GetProperty("branch").GetString());
        // Nothing is running any more.
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "run-fails"));
    }

    /// <summary>A running run passes: it leaves the runs, and shows as a passed finished run on its branch.</summary>
    [Fact]
    public async Task A_simulated_run_passes()
    {
        var server = await runningRunAsync();
        var running = Assert.Single(runsIn(await simulatedGitHubAsync(server)));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-passes"));

        var github = await simulatedGitHubAsync(server);
        Assert.Empty(runsIn(github));
        var repo = github.GetProperty("data").GetProperty("repos").GetProperty(running.Repo);
        Assert.Equal(1, repo.GetProperty("passed").GetProperty("count").GetInt32());
        Assert.Equal([running.Run.GetProperty("branch").GetString()], repo.GetProperty("passed").GetProperty("branches").EnumerateArray().Select(branch => branch.GetString()));
        Assert.True(Assert.Single(repo.GetProperty("finished").EnumerateArray()).GetProperty("passed").GetBoolean());
    }

    /// <summary>A run of the same workflow on the same branch that passes after a failure replaces it: only the latest shows.</summary>
    [Fact]
    public async Task A_later_simulated_pass_replaces_an_earlier_failure_of_the_same_workflow()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "runs-start-together");
        var count = runsIn(await simulatedGitHubAsync(server)).Count;
        // The newest fails; started together again, its workflow runs again and is the newest again.
        await fireAsync(server, "run-fails");
        await fireAsync(server, "runs-start-together");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-passes"));

        var github = await simulatedGitHubAsync(server);
        var runs = runsIn(github);
        Assert.DoesNotContain(runs, entry => entry.Run.GetProperty("status").GetString() == "failed");
        Assert.Equal(count * 2 - 2, runs.Count);
        var repo = github.GetProperty("data").GetProperty("repos").GetProperty(runs[0].Repo);
        Assert.True(Assert.Single(repo.GetProperty("finished").EnumerateArray()).GetProperty("passed").GetBoolean());
    }

    /// <summary>A cancelled run leaves Ops altogether, queued or running: neither failed nor passed.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_simulated_run_is_cancelled(bool running)
    {
        var server = running ? await runningRunAsync() : await startAsync();
        if (!running)
        {
            await setModeAsync(server, true);
            await fireAsync(server, "run-queued");
        }
        var repo = Assert.Single(runsIn(await simulatedGitHubAsync(server))).Repo;

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-cancelled"));

        var github = await simulatedGitHubAsync(server);
        Assert.Empty(runsIn(github));
        var read = github.GetProperty("data").GetProperty("repos").GetProperty(repo);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("passed").ValueKind);
        Assert.Empty(read.GetProperty("finished").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "run-cancelled"));
    }

    /// <summary>The slow run has run far past twice its usual time, which is what Ops flags; a normal one beside it hasn't.</summary>
    [Fact]
    public async Task A_simulated_slow_run_is_past_twice_its_usual_time_and_a_normal_one_is_not()
    {
        var server = await runningRunAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-slow"));
        await fireAsync(server, "run-queued");
        await fireAsync(server, "run-starts");

        var runs = runsIn(await simulatedGitHubAsync(server)).Select(entry => entry.Run).OrderBy(run => run.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(2, runs.Count);
        Assert.All(runs, run => Assert.Equal("running", run.GetProperty("status").GetString()));
        Assert.True(elapsedSeconds(runs[0]) > runs[0].GetProperty("usualSeconds").GetInt32() * 3);
        Assert.True(elapsedSeconds(runs[1]) < runs[1].GetProperty("usualSeconds").GetInt32());
    }

    /// <summary>A run event with no run to act on is unavailable, with its reason, and refused.</summary>
    [Theory]
    [InlineData("run-starts")]
    [InlineData("run-advances")]
    [InlineData("run-passes")]
    [InlineData("run-fails")]
    [InlineData("run-cancelled")]
    [InlineData("run-slow")]
    public async Task A_run_event_with_no_target_is_unavailable_and_refused(string id)
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var entry = eventOf(await stateAsync(server), id);
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));
        Assert.Empty(runsIn(await simulatedGitHubAsync(server)));
    }

    /// <summary>The events that act on a running run have no target while the only run is queued.</summary>
    [Theory]
    [InlineData("run-advances")]
    [InlineData("run-passes")]
    [InlineData("run-fails")]
    [InlineData("run-slow")]
    public async Task An_event_for_a_running_run_is_refused_while_the_only_run_is_queued(string id)
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "run-queued");

        Assert.False(eventOf(await stateAsync(server), id).GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));
    }

    /// <summary>A run lands on the newest simulated session's repo and branch, so a situation builds step by step.</summary>
    [Fact]
    public async Task A_simulated_run_lands_on_the_newest_sessions_branch()
    {
        var server = await workingSessionAsync();
        var session = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));

        await fireAsync(server, "run-queued");

        var (repo, run) = Assert.Single(runsIn(await simulatedGitHubAsync(server)));
        Assert.Equal(session.GetProperty("branch").GetString(), run.GetProperty("branch").GetString());
        var row = Assert.Single((await simulatedBoardAsync(server)).GetProperty("repos").EnumerateArray());
        Assert.Equal(row.GetProperty("repo").GetString(), repo);
    }

    /// <summary>Reset clears the simulated runs.</summary>
    [Fact]
    public async Task Reset_clears_the_simulated_runs()
    {
        var server = await runningRunAsync();
        await fireAsync(server, "run-fails");

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        var github = await simulatedGitHubAsync(server);
        Assert.Empty(runsIn(github));
        Assert.All(github.GetProperty("data").GetProperty("repos").EnumerateObject(), repo => Assert.Empty(repo.Value.GetProperty("finished").EnumerateArray()));
    }

    /// <summary>
    /// No simulated run sends a request to GitHub, and the real GitHub source reads the same after them as before.
    /// </summary>
    [Fact]
    public async Task Simulated_runs_send_nothing_to_github_and_leave_the_real_source_alone()
    {
        var gitHub = new FakeGitHub();
        await gitHub.InitializeAsync();
        try
        {
            var server = new RunningServer
            {
                DataFolder = _dataFolder,
                KeepDataFolder = true,
                Configure = builder =>
                {
                    builder.Configuration["Wren:GitHub:ApiUrl"] = gitHub.Url;
                    builder.Configuration["Wren:Ops:GitHubInterval"] = "00:00:00.1";
                },
            };
            await server.InitializeAsync();
            _servers.Add(server);
            var before = await realGitHubAsync(server);

            await setModeAsync(server, true);
            foreach (var id in new[] { "runs-start-together", "run-queued", "run-starts", "run-advances", "run-slow", "run-fails", "run-passes", "run-cancelled" })
                Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
            // Long enough for the real reader to have read several times over.
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await setModeAsync(server, false);

            Assert.Empty(gitHub.Requests);
            Assert.Equal(before, await realGitHubAsync(server));
        }
        finally
        {
            await gitHub.DisposeAsync();
        }
    }

    // A host in test mode with one simulated run, running on its first step.
    private async Task<RunningServer> runningRunAsync()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-queued"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-starts"));
        return server;
    }

    // The simulated GitHub source as a page connecting now would get it. Test mode must be on.
    private static async Task<JsonElement> simulatedGitHubAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        return (await stream.SourcesWhereAsync(view => view.GetProperty("github").ValueKind == JsonValueKind.Object)).GetProperty("github");
    }

    // The real GitHub source as a page connecting now would get it, as JSON. Test mode must be off.
    private static async Task<string> realGitHubAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.False(await nextModeAsync(stream));
        return (await stream.NextEventAsync("sources", Wait)).GetProperty("github").GetRawText();
    }

    // Every run the GitHub source shows, with its repo.
    private static IReadOnlyList<(string Repo, JsonElement Run)> runsIn(JsonElement github) =>
        github.GetProperty("data").GetProperty("repos").EnumerateObject()
            .SelectMany(repo => repo.Value.GetProperty("runs").EnumerateArray().Select(run => (repo.Name, run)))
            .ToList();

    // The job and step number a run is on.
    private static (string? Job, int Step) position(JsonElement run) =>
        (run.GetProperty("job").GetString(), run.GetProperty("step").GetProperty("number").GetInt32());

    private static double elapsedSeconds(JsonElement run) =>
        (DateTimeOffset.UtcNow - run.GetProperty("startedAt").GetDateTimeOffset()).TotalSeconds;
}
