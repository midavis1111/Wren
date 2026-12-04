using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, stale and broken sources and accounts (#40): each source and account event in the catalog, fired
/// through the test API and read back as a page would read it, from the board stream. A source goes stale by the
/// server's clock, which these tests move by hand.
/// </summary>
public sealed partial class TestModeTests
{
    private const string WorkGitHub = "sim-gh-work";
    private const string PersonalGitHub = "sim-gh-personal";
    private const string WorkAws = "sim-aws-work";
    private const string PersonalAws = "sim-aws-personal";

    private static readonly string[] Polled = ["localGit", "github", "aws"];

    private static readonly string[] SourceEvents =
    [
        "source-sessions-stale", "source-sessions-breaks", "source-sessions-recovers",
        "source-local-git-stale", "source-local-git-breaks", "source-local-git-recovers",
        "source-github-stale", "source-github-breaks", "source-github-recovers",
        "source-aws-stale", "source-aws-breaks", "source-aws-recovers",
        "account-github-breaks", "account-github-recovers", "account-aws-breaks", "account-aws-recovers",
    ];

    /// <summary>Every source and account event is in the catalog under Sources and accounts, in Ops, each with its label.</summary>
    [Fact]
    public async Task The_catalog_lists_every_source_and_account_event()
    {
        var server = await startAsync();

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var group = Assert.Single(ops.GetProperty("groups").EnumerateArray(), candidate => candidate.GetProperty("name").GetString() == "Sources and accounts");

        Assert.Equal(SourceEvents, group.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(group.GetProperty("events").EnumerateArray(), entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString())));
    }

    /// <summary>
    /// A source made stale stops reading: it stays fresh until two of its read intervals have passed on the server's
    /// clock, then reads stale as of its last good read while the others stay fresh. It stays stale through later
    /// events and more time, until Recover is pressed.
    /// </summary>
    [Theory]
    [InlineData("local-git", "localGit")]
    [InlineData("github", "github")]
    [InlineData("aws", "aws")]
    public async Task A_simulated_source_goes_stale_by_the_clock_and_stays_stale_until_it_recovers(string key, string source)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        var pressedAt = clock.Now;

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, $"source-{key}-stale"));

        // One missed read isn't stale yet.
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("fresh", (await freshElsewhereAsync(server, source, clock.Now)).GetProperty(source).GetProperty("status").GetString());
        Assert.False(eventOf(await stateAsync(server), $"source-{key}-stale").GetProperty("available").GetBoolean());

        // Past two read intervals of every source.
        clock.Advance(TimeSpan.FromSeconds(31));
        var stale = await freshElsewhereAsync(server, source, clock.Now);
        Assert.Equal("stale", stale.GetProperty(source).GetProperty("status").GetString());
        Assert.Equal(pressedAt, stale.GetProperty(source).GetProperty("readAt").GetDateTimeOffset());

        // Nothing brings it back but Recover: not another event, not more time.
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "run-queued"));
        clock.Advance(TimeSpan.FromMinutes(5));
        var later = await freshElsewhereAsync(server, source, clock.Now);
        Assert.Equal("stale", later.GetProperty(source).GetProperty("status").GetString());
        Assert.Equal(pressedAt, later.GetProperty(source).GetProperty("readAt").GetDateTimeOffset());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, $"source-{key}-recovers"));

        var recovered = await freshElsewhereAsync(server, source, clock.Now);
        Assert.Equal("fresh", recovered.GetProperty(source).GetProperty("status").GetString());
        Assert.Equal(clock.Now, recovered.GetProperty(source).GetProperty("readAt").GetDateTimeOffset());
    }

    /// <summary>
    /// A source that breaks reads broken at once, with its reason and its last good read, while the others stay
    /// fresh; it recovers to fresh.
    /// </summary>
    [Theory]
    [InlineData("local-git", "localGit")]
    [InlineData("github", "github")]
    [InlineData("aws", "aws")]
    public async Task A_simulated_source_breaks_and_recovers(string key, string source)
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, $"source-{key}-breaks"));

        var sources = await simulatedSourcesAsync(server);
        var broken = sources.GetProperty(source);
        Assert.Equal("broken", broken.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(broken.GetProperty("problem").GetString()));
        Assert.Equal(JsonValueKind.String, broken.GetProperty("readAt").ValueKind);
        Assert.All(Polled.Where(other => other != source), other => Assert.Equal("fresh", sources.GetProperty(other).GetProperty("status").GetString()));
        Assert.False(eventOf(await stateAsync(server), $"source-{key}-breaks").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, $"source-{key}-recovers"));

        var recovered = (await simulatedSourcesAsync(server)).GetProperty(source);
        Assert.Equal("fresh", recovered.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, recovered.GetProperty("problem").ValueKind);
    }

    /// <summary>A whole source broken is every one of its accounts turned away: each repo says why, with the runs it last read.</summary>
    [Fact]
    public async Task A_broken_github_source_marks_every_account_and_repo_and_keeps_what_it_last_read()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "run-queued");
        var before = (await simulatedSourcesAsync(server)).GetProperty("github").GetProperty("data").GetProperty("repos");

        await fireAsync(server, "source-github-breaks");
        // A run queued while GitHub can't be read isn't read.
        await fireAsync(server, "run-queued");

        var data = (await simulatedSourcesAsync(server)).GetProperty("github").GetProperty("data");
        Assert.All(data.GetProperty("accounts").EnumerateObject(), account => Assert.Equal("broken", account.Value.GetProperty("status").GetString()));
        Assert.All(data.GetProperty("repos").EnumerateObject(), repo =>
        {
            Assert.Equal("broken", repo.Value.GetProperty("status").GetString());
            Assert.False(string.IsNullOrEmpty(repo.Value.GetProperty("problem").GetString()));
            Assert.Equal(before.GetProperty(repo.Name).GetProperty("runs").GetRawText(), repo.Value.GetProperty("runs").GetRawText());
        });
    }

    /// <summary>
    /// One simulated GitHub account's token expires: only its repos are marked, with the reason, while the other
    /// account's repos, the GitHub source itself and every other source stay live. It recovers.
    /// </summary>
    [Fact]
    public async Task One_simulated_github_account_breaks_while_the_other_stays_live()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "account-github-breaks"));

        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        var data = sources.GetProperty("github").GetProperty("data");
        var account = data.GetProperty("accounts").GetProperty(WorkGitHub);
        Assert.Equal("broken", account.GetProperty("status").GetString());
        Assert.Contains("expired", account.GetProperty("problem").GetString());
        Assert.Equal("fresh", data.GetProperty("accounts").GetProperty(PersonalGitHub).GetProperty("status").GetString());
        Assert.All(data.GetProperty("repos").EnumerateObject(), repo =>
        {
            var its = repo.Value.GetProperty("accountId").GetString() == WorkGitHub;
            Assert.Equal(its ? "broken" : "ok", repo.Value.GetProperty("status").GetString());
            Assert.Equal(its ? "Its token expired" : null, repo.Value.GetProperty("problem").GetString());
            Assert.Equal(its ? JsonValueKind.String : JsonValueKind.Null, repo.Value.GetProperty("since").ValueKind);
        });
        Assert.Contains(data.GetProperty("repos").EnumerateObject(), repo => repo.Value.GetProperty("status").GetString() == "broken");
        Assert.Contains(data.GetProperty("repos").EnumerateObject(), repo => repo.Value.GetProperty("status").GetString() == "ok");
        // The same repos' pipelines are read with another account: AWS still reads them.
        Assert.All(sources.GetProperty("aws").GetProperty("data").GetProperty("repos").EnumerateObject(), repo => Assert.Equal("ok", repo.Value.GetProperty("status").GetString()));
        var state = await stateAsync(server);
        Assert.False(eventOf(state, "account-github-breaks").GetProperty("available").GetBoolean());
        Assert.True(eventOf(state, "account-github-recovers").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "account-github-recovers"));

        var recovered = (await simulatedSourcesAsync(server)).GetProperty("github").GetProperty("data");
        Assert.All(recovered.GetProperty("repos").EnumerateObject(), repo => Assert.Equal("ok", repo.Value.GetProperty("status").GetString()));
        Assert.All(recovered.GetProperty("accounts").EnumerateObject(), read => Assert.Equal("fresh", read.Value.GetProperty("status").GetString()));
    }

    /// <summary>
    /// One simulated AWS account's profile isn't found: only its repos' pipelines are marked, with the reason, while
    /// the other account's, the AWS source itself and every other source stay live. It recovers.
    /// </summary>
    [Fact]
    public async Task One_simulated_aws_account_breaks_while_the_other_stays_live()
    {
        var server = await runningPipelineAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "account-aws-breaks"));

        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        var data = sources.GetProperty("aws").GetProperty("data");
        var account = data.GetProperty("accounts").GetProperty(WorkAws);
        Assert.Equal("broken", account.GetProperty("status").GetString());
        Assert.Contains("profile", account.GetProperty("problem").GetString());
        Assert.Equal("fresh", data.GetProperty("accounts").GetProperty(PersonalAws).GetProperty("status").GetString());
        Assert.All(data.GetProperty("repos").EnumerateObject(), repo =>
        {
            var its = repo.Value.GetProperty("accountId").GetString() == WorkAws;
            Assert.Equal(its ? "broken" : "ok", repo.Value.GetProperty("status").GetString());
            Assert.Equal(its ? "Its profile isn’t on this PC" : null, repo.Value.GetProperty("problem").GetString());
        });
        Assert.Contains(data.GetProperty("repos").EnumerateObject(), repo => repo.Value.GetProperty("status").GetString() == "broken");
        Assert.Contains(data.GetProperty("repos").EnumerateObject(), repo => repo.Value.GetProperty("status").GetString() == "ok");
        // The pipeline that was running is still there, as last read.
        Assert.Equal(ProductionPipeline, Assert.Single(pipelinesIn(sources.GetProperty("aws"))).Pipeline.GetProperty("name").GetString());
        Assert.All(sources.GetProperty("github").GetProperty("data").GetProperty("repos").EnumerateObject(), repo => Assert.Equal("ok", repo.Value.GetProperty("status").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "account-aws-recovers"));

        var recovered = (await simulatedSourcesAsync(server)).GetProperty("aws").GetProperty("data");
        Assert.All(recovered.GetProperty("repos").EnumerateObject(), repo => Assert.Equal("ok", repo.Value.GetProperty("status").GetString()));
        Assert.All(recovered.GetProperty("accounts").EnumerateObject(), read => Assert.Equal("fresh", read.Value.GetProperty("status").GetString()));
    }

    /// <summary>
    /// The Sessions source broken shows as it does when Wren can't read the hook's events: the board says broken, its
    /// sessions stay as last understood, and the polled sources stay live. It recovers.
    /// </summary>
    [Fact]
    public async Task The_simulated_sessions_source_breaks_and_recovers()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await using var stream = await BoardStream.OpenAsync(server);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "source-sessions-breaks"));

        var broken = await stream.BoardWhereAsync(board => sourceStatus(board) == "broken");
        Assert.Equal(JsonValueKind.String, broken.GetProperty("source").GetProperty("since").ValueKind);
        Assert.Single(BoardStream.Sessions(broken));
        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        Assert.False(eventOf(await stateAsync(server), "source-sessions-breaks").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "source-sessions-recovers"));

        var recovered = await stream.BoardWhereAsync(board => sourceStatus(board) == "ok");
        Assert.Single(BoardStream.Sessions(recovered));
    }

    /// <summary>
    /// Sessions isn't polled, so its stale is degraded: Claude Code's session files can't be read. The board says so
    /// and keeps its sessions; it recovers.
    /// </summary>
    [Fact]
    public async Task The_simulated_sessions_source_goes_degraded_and_recovers()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await using var stream = await BoardStream.OpenAsync(server);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "source-sessions-stale"));

        var degraded = await stream.BoardWhereAsync(board => sourceStatus(board) == "degraded");
        Assert.Single(BoardStream.Sessions(degraded));
        Assert.False(eventOf(await stateAsync(server), "source-sessions-stale").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "source-sessions-recovers"));

        Assert.Single(BoardStream.Sessions(await stream.BoardWhereAsync(board => sourceStatus(board) == "ok")));
    }

    /// <summary>With every source live nothing can recover; each recover can be pressed once its source or account is off.</summary>
    [Fact]
    public async Task Recover_is_unavailable_and_refused_while_its_source_is_live()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        string[] recovers = [.. SourceEvents.Where(id => id.EndsWith("-recovers", StringComparison.Ordinal))];

        var state = await stateAsync(server);
        foreach (var id in SourceEvents)
        {
            var entry = eventOf(state, id);
            Assert.Equal(!recovers.Contains(id), entry.GetProperty("available").GetBoolean());
            Assert.Equal(recovers.Contains(id), !string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        }
        foreach (var id in recovers)
            Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));

        foreach (var id in new[] { "source-sessions-breaks", "source-local-git-stale", "source-github-breaks", "source-aws-stale", "account-github-breaks", "account-aws-breaks" })
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));

        var off = await stateAsync(server);
        Assert.All(recovers, id => Assert.True(eventOf(off, id).GetProperty("available").GetBoolean()));
    }

    /// <summary>Reset brings every source and account back live.</summary>
    [Fact]
    public async Task Reset_brings_every_source_and_account_back_live()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var id in new[] { "source-sessions-stale", "source-sessions-breaks", "source-local-git-breaks", "source-github-stale", "source-aws-breaks", "account-github-breaks", "account-aws-breaks" })
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        Assert.All(new[] { "github", "aws" }, source =>
        {
            Assert.All(sources.GetProperty(source).GetProperty("data").GetProperty("repos").EnumerateObject(), repo => Assert.Equal("ok", repo.Value.GetProperty("status").GetString()));
            Assert.All(sources.GetProperty(source).GetProperty("data").GetProperty("accounts").EnumerateObject(), read => Assert.Equal("fresh", read.Value.GetProperty("status").GetString()));
        });
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Equal("ok", sourceStatus(await stream.NextBoardAsync()));
        var state = await stateAsync(server);
        Assert.All(SourceEvents, id => Assert.Equal(!id.EndsWith("-recovers", StringComparison.Ordinal), eventOf(state, id).GetProperty("available").GetBoolean()));
    }

    /// <summary>
    /// The real sources' states, the real board's source and what Settings says of Mike's accounts are the same after
    /// every source and account event as before.
    /// </summary>
    [Fact]
    public async Task Simulated_source_and_account_events_leave_the_real_sources_and_accounts_alone()
    {
        var server = await startAsync();
        var before = await realStatesAsync(server);
        var settingsBefore = await settingsAsync(server);

        await setModeAsync(server, true);
        foreach (var id in SourceEvents.Where(id => !id.EndsWith("-recovers", StringComparison.Ordinal)))
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
        await setModeAsync(server, false);

        Assert.Equal(before, await realStatesAsync(server));
        Assert.Equal(settingsBefore, await settingsAsync(server));
    }

    // A host on a clock the test moves, reading its simulated sources often enough to follow it.
    private async Task<RunningServer> startWithClockAsync(ManualClock clock)
    {
        var server = new RunningServer
        {
            DataFolder = _dataFolder,
            KeepDataFolder = true,
            Configure = builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.Configuration["Wren:Ops:SourceCheckInterval"] = "00:00:00.050";
            },
        };
        await server.InitializeAsync();
        _servers.Add(server);
        return server;
    }

    // The simulated sources once every polled source but `source` has read well at `now`: what a page shows after
    // the simulated readers' next turn. Test mode must be on.
    private static async Task<JsonElement> freshElsewhereAsync(RunningServer server, string source, DateTimeOffset now)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        return await stream.SourcesWhereAsync(view => Polled.Where(other => other != source).All(other =>
            view.GetProperty(other).ValueKind == JsonValueKind.Object
            && view.GetProperty(other).GetProperty("status").GetString() == "fresh"
            && view.GetProperty(other).GetProperty("readAt").GetDateTimeOffset() == now));
    }

    // Every simulated polled source as a page connecting now would get them. Test mode must be on.
    private static async Task<JsonElement> simulatedSourcesAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        return await stream.SourcesWhereAsync(view => Polled.All(source => view.GetProperty(source).ValueKind == JsonValueKind.Object));
    }

    private static string? sourceStatus(JsonElement board) => board.GetProperty("source").GetProperty("status").GetString();

    // The real board's source and each real polled source's state, as a page connecting now would get them. Test mode must be off.
    private static async Task<string> realStatesAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.False(await nextModeAsync(stream));
        var board = await stream.NextBoardAsync();
        var sources = await stream.NextEventAsync("sources", Wait);
        var polled = Polled.Select(source => sources.GetProperty(source) is { ValueKind: JsonValueKind.Object } read ? read.GetProperty("status").GetString() : "notConnected");
        return $"{board.GetProperty("source").GetRawText()} {string.Join(' ', polled)}";
    }

    private static async Task<string> settingsAsync(RunningServer server)
    {
        using var response = await sendAsync(server, HttpMethod.Get, "/api/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }
}
