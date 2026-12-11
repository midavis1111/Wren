using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode (#34, first slice #35): one switch swaps the board stream to simulated data, simulations are fired
/// through the test API, and nothing simulated reaches the real board or its saved file. Driven from outside, as a
/// page would: the test API over HTTP, and what the board stream then sends.
/// </summary>
public sealed partial class TestModeTests : IAsyncLifetime
{
    private const string TestPath = "/api/test";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly string _dataFolder = RunningServer.NewDataFolder();
    private readonly List<RunningServer> _servers = [];

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
        if (Directory.Exists(_dataFolder))
            Directory.Delete(_dataFolder, recursive: true);
    }

    /// <summary>A page that connects is told test mode is off, and Wren starts that way.</summary>
    [Fact]
    public async Task Wren_starts_in_real_mode_and_the_stream_says_so()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        Assert.False(await nextModeAsync(stream));
        Assert.False((await stateAsync(server)).GetProperty("testMode").GetBoolean());
    }

    /// <summary>
    /// Turning test mode on swaps every open page to the simulated board, empty at first; turning it off returns the
    /// real board, with what happened on it meanwhile.
    /// </summary>
    [Fact]
    public async Task Switching_mode_swaps_what_every_stream_sends_and_back()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "real-1"));
        await using var first = await BoardStream.OpenAsync(server);
        await using var second = await BoardStream.OpenAsync(server);
        Assert.NotNull(BoardStream.Session(await first.NextBoardAsync(), "real-1"));

        await setModeAsync(server, true);

        foreach (var stream in new[] { first, second })
        {
            await modeAsync(stream, true);
            Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
        }

        // The real board carries on while test mode is on, unseen.
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "real-2"));
        await setModeAsync(server, false);

        foreach (var stream in new[] { first, second })
        {
            await modeAsync(stream, false);
            var board = await stream.NextBoardAsync();
            Assert.NotNull(BoardStream.Session(board, "real-1"));
            Assert.NotNull(BoardStream.Session(board, "real-2"));
        }
    }

    /// <summary>"A session starts" then "goes Working" puts a Working session on a simulated repo's row, in every page.</summary>
    [Fact]
    public async Task A_simulated_session_starts_and_goes_working_in_every_stream()
    {
        var server = await startAsync();
        await using var first = await BoardStream.OpenAsync(server);
        await using var second = await BoardStream.OpenAsync(server);
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start"));
        foreach (var stream in new[] { first, second })
        {
            var started = await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 1);
            Assert.Equal("yourTurn", BoardStream.Sessions(started)[0].GetProperty("state").GetString());
        }

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-working"));
        var repos = await simulatedReposAsync(server);
        foreach (var stream in new[] { first, second })
        {
            var working = await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Any(session => session.GetProperty("state").GetString() == "working"));
            var row = Assert.Single(working.GetProperty("repos").EnumerateArray());
            Assert.Contains(row.GetProperty("repo").GetString(), repos);
            Assert.False(string.IsNullOrEmpty(BoardStream.Sessions(working)[0].GetProperty("lastPrompt").GetString()));
        }
    }

    /// <summary>The simulated sources carry the simulated repos, with their own deploy branches: nothing from real Settings.</summary>
    [Fact]
    public async Task Simulated_sources_carry_simulated_repos_with_their_own_settings()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await setModeAsync(server, true);
        await modeAsync(stream, true);

        var sources = await stream.SourcesWhereAsync(view => view.GetProperty("localGit").ValueKind == JsonValueKind.Object);

        var localGit = sources.GetProperty("localGit");
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var repos = localGit.GetProperty("data").EnumerateObject().ToList();
        Assert.NotEmpty(repos);
        Assert.All(repos, repo => Assert.NotEmpty(repo.Value.GetProperty("deployBranches").EnumerateArray()));
        Assert.Equal("fresh", sources.GetProperty("github").GetProperty("status").GetString());
        Assert.Equal("fresh", sources.GetProperty("aws").GetProperty("status").GetString());
        // A repo with a pipeline names the simulated AWS account it is read with.
        Assert.Contains(sources.GetProperty("aws").GetProperty("data").GetProperty("repos").EnumerateObject(),
            repo => sources.GetProperty("aws").GetProperty("data").GetProperty("accounts").TryGetProperty(repo.Value.GetProperty("accountId").GetString()!, out _));
    }

    /// <summary>A real session event posted while test mode is on reaches the real board and not the simulated one.</summary>
    [Fact]
    public async Task A_real_event_in_test_mode_reaches_the_real_board_only()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await setModeAsync(server, true);
        await modeAsync(stream, true);
        await stream.NextBoardAsync();

        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "real-1"));
        await fireAsync(server, "session-start");

        var simulated = await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 1);
        Assert.Null(BoardStream.Session(simulated, "real-1"));

        await setModeAsync(server, false);
        await modeAsync(stream, false);
        var real = await stream.NextBoardAsync();
        Assert.Equal("real-1", Assert.Single(BoardStream.Sessions(real)).GetProperty("id").GetString());
    }

    /// <summary>Nothing simulated is written to the saved board file, and a restart starts in real mode.</summary>
    [Fact]
    public async Task Simulated_data_is_never_saved_and_a_restart_is_in_real_mode()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "real-1"));
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await fireAsync(server, "session-working");
        var simulatedId = await simulatedSessionIdAsync(server);

        var saved = File.ReadAllText(Path.Combine(_dataFolder, "ops-board.json"));
        Assert.Contains("real-1", saved);
        Assert.DoesNotContain(simulatedId, saved);

        await server.DisposeAsync();
        _servers.Remove(server);
        var restarted = await startAsync();
        await using var stream = await BoardStream.OpenAsync(restarted);

        Assert.False(await nextModeAsync(stream));
        var board = await stream.NextBoardAsync();
        Assert.Equal("real-1", Assert.Single(BoardStream.Sessions(board)).GetProperty("id").GetString());
        Assert.False((await stateAsync(restarted)).GetProperty("testMode").GetBoolean());
    }

    /// <summary>Reset clears the simulated board.</summary>
    [Fact]
    public async Task Reset_clears_the_simulated_board()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 1);

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 0);
        Assert.False(eventOf(await stateAsync(server), "session-working").GetProperty("available").GetBoolean());
    }

    /// <summary>The test API takes only requests from Wren's own pages: no website can turn test mode on or fire an event.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("origin:https://evil.example")]
    [InlineData("site:cross-site")]
    public async Task The_test_api_refuses_requests_without_wrens_own_origin(string headers)
    {
        var server = await startAsync();
        var calls = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, TestPath, null),
            (HttpMethod.Put, $"{TestPath}/mode", new { on = true }),
            (HttpMethod.Post, $"{TestPath}/events", new { id = "session-start" }),
            (HttpMethod.Post, $"{TestPath}/reset", null),
        };

        foreach (var (method, path, body) in calls)
        {
            using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{server.Port}{path}");
            if (body is not null)
                request.Content = JsonContent.Create(body);
            Headers.Apply(request, headers);
            using var response = await server.SendAsync(request);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.False((await stateAsync(server)).GetProperty("testMode").GetBoolean());
    }

    /// <summary>Firing an event while test mode is off is refused, and changes nothing.</summary>
    [Fact]
    public async Task An_event_is_refused_while_test_mode_is_off()
    {
        var server = await startAsync();

        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "session-start"));

        await setModeAsync(server, true);
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>An event that can't apply (Working with no session) is marked unavailable in the catalog and refused.</summary>
    [Fact]
    public async Task An_event_that_cannot_apply_is_unavailable_and_refused()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var working = eventOf(await stateAsync(server), "session-working");
        Assert.False(working.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(working.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "session-working"));

        await fireAsync(server, "session-start");
        Assert.True(eventOf(await stateAsync(server), "session-working").GetProperty("available").GetBoolean());
    }

    /// <summary>An id the catalog doesn't have, and a body Wren can't read, are refused.</summary>
    [Fact]
    public async Task An_unknown_event_and_a_bad_body_are_refused()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NotFound, await fireAsync(server, "no-such-event"));
        using var noId = await sendAsync(server, HttpMethod.Post, $"{TestPath}/events", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noId.StatusCode);
        using var noMode = await sendAsync(server, HttpMethod.Put, $"{TestPath}/mode", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noMode.StatusCode);
    }

    /// <summary>The catalog groups events by area and source; Work's area is there, with nothing in it yet.</summary>
    [Fact]
    public async Task The_catalog_groups_events_by_area_and_source()
    {
        var server = await startAsync();

        var areas = (await stateAsync(server)).GetProperty("areas").EnumerateArray().ToList();

        Assert.Equal(["ops", "work"], areas.Select(area => area.GetProperty("id").GetString()));
        var sessions = Assert.Single(areas[0].GetProperty("groups").EnumerateArray(), group => group.GetProperty("name").GetString() == "Claude sessions");
        string[] expected =
        [
            "session-start", "session-start-same-branch", "session-working", "session-your-turn", "session-needs-you", "session-asks", "session-asks-short",
            "session-asks-question", "session-question-commit", "session-question-merge", "session-question-push", "session-question-other", "session-question-released",
            "session-question-times-out", "session-fails",
            "session-tasks", "session-task-advance", "subagent-start", "subagent-stop", "session-tool", "session-glance-unreadable", "session-ends", "session-last-known",
        ];
        Assert.Equal(expected, sessions.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(sessions.GetProperty("events").EnumerateArray(), entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString())));
        Assert.Empty(areas[1].GetProperty("groups").EnumerateArray());
    }

    /// <summary>Dismissing a pop-up in test mode acts on the simulated board, never the real one's.</summary>
    [Fact]
    public async Task A_dismiss_in_test_mode_leaves_the_real_boards_pop_up()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("StopFailure", "real-1", fields: new { error = "rate_limit" }));
        await setModeAsync(server, true);

        using var dismiss = await sendAsync(server, HttpMethod.Post, "/api/ops/failures/dismiss", new { sessionId = "real-1" });
        Assert.Equal(HttpStatusCode.NoContent, dismiss.StatusCode);

        await setModeAsync(server, false);
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Single((await stream.NextBoardAsync()).GetProperty("failures").EnumerateArray());
    }

    private async Task<RunningServer> startAsync()
    {
        var server = new RunningServer { DataFolder = _dataFolder, KeepDataFolder = true };
        await server.InitializeAsync();
        _servers.Add(server);
        return server;
    }

    // Sends a request as one of Wren's own pages would.
    private static async Task<HttpResponseMessage> sendAsync(RunningServer server, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{server.Port}{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await server.SendAsync(request);
    }

    private static async Task<JsonElement> stateAsync(RunningServer server)
    {
        using var response = await sendAsync(server, HttpMethod.Get, TestPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task setModeAsync(RunningServer server, bool on)
    {
        using var response = await sendAsync(server, HttpMethod.Put, $"{TestPath}/mode", new { on });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(on, state.GetProperty("testMode").GetBoolean());
    }

    private static async Task<HttpStatusCode> fireAsync(RunningServer server, string id)
    {
        using var response = await sendAsync(server, HttpMethod.Post, $"{TestPath}/events", new { id });
        return response.StatusCode;
    }

    private static async Task postEventAsync(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // The next mode event the stream sends: true when test mode is on.
    private static async Task<bool> nextModeAsync(BoardStream stream) =>
        (await stream.NextEventAsync("mode", Wait)).GetProperty("testMode").GetBoolean();

    // Reads mode events until the stream says test mode is on (or off): the first one a page gets is the mode as it connected.
    private static async Task modeAsync(BoardStream stream, bool on)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (await nextModeAsync(stream) != on)
            Assert.True(DateTime.UtcNow < deadline, $"The stream never said test mode was {(on ? "on" : "off")}.");
    }

    private static JsonElement eventOf(JsonElement state, string id) =>
        state.GetProperty("areas").EnumerateArray()
            .SelectMany(area => area.GetProperty("groups").EnumerateArray())
            .SelectMany(group => group.GetProperty("events").EnumerateArray())
            .Single(entry => entry.GetProperty("id").GetString() == id);

    // The simulated repos, as a fresh page would get them on the stream.
    private static async Task<IReadOnlyList<string>> simulatedReposAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        var sources = await stream.SourcesWhereAsync(view => view.GetProperty("localGit").ValueKind == JsonValueKind.Object);
        return sources.GetProperty("localGit").GetProperty("data").EnumerateObject().Select(repo => repo.Name).ToList();
    }

    private static async Task<string> simulatedSessionIdAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        var board = await stream.BoardWhereAsync(view => BoardStream.Sessions(view).Count == 1);
        return BoardStream.Sessions(board)[0].GetProperty("id").GetString()!;
    }
}
