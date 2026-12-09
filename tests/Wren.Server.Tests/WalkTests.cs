using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Walk events from Workbench (#49): posted to the events endpoint the way Workbench will post them, from a program,
/// and read the way a page reads the board. Eval 14, the browser-header refusal, and the walk saved with the board.
/// </summary>
public sealed class WalkTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 15, 0, 0, TimeSpan.Zero);
    private const string Repo = "midavis1111/Wren";

    private readonly ManualClock _clock = new(Start);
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

    /// <summary>A walk event puts the walk under its repo on the board, with everything the walk line needs.</summary>
    [Fact]
    public async Task A_walk_event_shows_under_its_repo()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        using var posted = await postAsync(server, Walk(stage: "review", at: Start, round: 2, pass: 9, fix: 2, fail: 1, decide: 1, done: 13, of: 13, decisions: ["Keep the blue edge?"]));
        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);

        var walk = Assert.Single(Walks(await stream.NextBoardAsync(), Repo));
        Assert.Equal(49, walk.GetProperty("issue").GetInt32());
        Assert.Equal("Edge layout", walk.GetProperty("phase").GetString());
        Assert.Equal(2, walk.GetProperty("round").GetInt32());
        Assert.Equal("review", walk.GetProperty("stage").GetString());
        Assert.Equal(9, walk.GetProperty("counts").GetProperty("pass").GetInt32());
        Assert.Equal(2, walk.GetProperty("counts").GetProperty("fix").GetInt32());
        Assert.Equal(1, walk.GetProperty("counts").GetProperty("fail").GetInt32());
        Assert.Equal(1, walk.GetProperty("counts").GetProperty("decide").GetInt32());
        Assert.Equal(["Keep the blue edge?"], walk.GetProperty("decisions").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Equal(13, walk.GetProperty("shots").GetProperty("done").GetInt32());
        Assert.Equal(13, walk.GetProperty("shots").GetProperty("of").GetInt32());
        Assert.Equal(Start, walk.GetProperty("at").GetDateTimeOffset());
        // A repo with only a walk has a row, with no sessions.
        Assert.Empty(Row(await currentBoardAsync(server), Repo).GetProperty("sessions").EnumerateArray());
    }

    /// <summary>
    /// Eval 14: the newest <c>at</c> wins per repo + issue + phase, and an older event that arrives late is ignored. Another
    /// phase, or another issue, is a walk of its own.
    /// </summary>
    [Fact]
    public async Task The_newest_at_wins_per_repo_issue_and_phase_and_a_late_older_event_is_ignored()
    {
        var server = await startAsync();

        await postOkAsync(server, Walk(stage: "review", at: Start.AddMinutes(5)));
        await postOkAsync(server, Walk(stage: "walking", at: Start.AddMinutes(1)));
        await postOkAsync(server, Walk(stage: "review", at: Start.AddMinutes(5), round: 9));

        var walk = Assert.Single(Walks(await currentBoardAsync(server), Repo));
        Assert.Equal("review", walk.GetProperty("stage").GetString());
        Assert.Equal(1, walk.GetProperty("round").GetInt32());
        Assert.Equal(Start.AddMinutes(5), walk.GetProperty("at").GetDateTimeOffset());

        await postOkAsync(server, Walk(stage: "decide", at: Start.AddMinutes(6)));
        await postOkAsync(server, Walk(stage: "walking", at: Start.AddMinutes(2), phase: "Walk line"));
        await postOkAsync(server, Walk(stage: "walking", at: Start.AddMinutes(2), issue: 50));

        var walks = Walks(await currentBoardAsync(server), Repo);
        Assert.Equal(3, walks.Count);
        Assert.Equal("decide", walks.Single(entry => entry.GetProperty("issue").GetInt32() == 49 && entry.GetProperty("phase").GetString() == "Edge layout").GetProperty("stage").GetString());
    }

    /// <summary>Eval 14: a signed-off walk is gone 10 minutes after its <c>at</c>, by the server's clock; one at any other stage stays.</summary>
    [Fact]
    public async Task A_signed_off_walk_is_gone_ten_minutes_after_its_at()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postOkAsync(server, Walk(stage: "signed-off", at: Start));
        await postOkAsync(server, Walk(stage: "decide", at: Start, phase: "Walk line"));

        _clock.Advance(TimeSpan.FromMinutes(9));
        await Task.Delay(200);
        Assert.Equal(2, Walks(await currentBoardAsync(server), Repo).Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        var board = await stream.BoardWhereAsync(view => Walks(view, Repo) is [{ } only] && only.GetProperty("stage").GetString() == "decide");
        Assert.Equal("Walk line", Walks(board, Repo)[0].GetProperty("phase").GetString());
    }

    /// <summary>A signed-off event that is already 10 minutes old when it arrives never shows.</summary>
    [Fact]
    public async Task A_signed_off_event_already_ten_minutes_old_never_shows()
    {
        var server = await startAsync();

        await postOkAsync(server, Walk(stage: "signed-off", at: Start.AddMinutes(-10)));

        Assert.Empty(Walks(await currentBoardAsync(server), Repo));
    }

    /// <summary>Eval 14: a malformed walk event gets 400 and marks the Sessions source broken, until an event is understood again.</summary>
    [Theory]
    [InlineData("kind")]
    [InlineData("repo")]
    [InlineData("issue")]
    [InlineData("phase")]
    [InlineData("round")]
    [InlineData("stage")]
    [InlineData("counts")]
    [InlineData("shots")]
    [InlineData("decisions")]
    [InlineData("at")]
    public async Task A_malformed_walk_event_gets_400_and_marks_the_source_broken(string spoiled)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        var walk = Walk(stage: "walking", at: Start);
        walk[spoiled] = spoiled switch
        {
            "kind" => "run",
            "issue" => "forty-nine",
            "round" => 0,
            "stage" => "done",
            "counts" => new { pass = -1, fix = 0, fail = 0, decide = 0 },
            "shots" => "12",
            "decisions" => new[] { 1, 2 },
            "at" => "yesterday",
            _ => "",
        };
        using var posted = await postAsync(server, walk);

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        var broken = await stream.NextBoardAsync();
        Assert.Equal("broken", broken.GetProperty("source").GetProperty("status").GetString());
        Assert.Empty(Walks(broken, Repo));

        await postOkAsync(server, Walk(stage: "walking", at: Start));
        Assert.Equal("ok", (await stream.NextBoardAsync()).GetProperty("source").GetProperty("status").GetString());
    }

    /// <summary>A body that isn't JSON at all, from Workbench or anyone, is malformed too.</summary>
    [Fact]
    public async Task A_walk_event_with_a_field_missing_or_a_body_that_isnt_json_is_malformed()
    {
        var server = await startAsync();
        var walk = Walk(stage: "walking", at: Start);
        walk.Remove("phase");

        using var missing = await postAsync(server, walk);
        using var notJson = await server.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{SessionEvents.EventsPath}")
        {
            Content = new StringContent("{\"source\":\"workbench\",", Encoding.UTF8, "application/json"),
        });

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        Assert.Equal("broken", (await currentBoardAsync(server)).GetProperty("source").GetProperty("status").GetString());
    }

    /// <summary>A walk event carrying a browser's Origin or Sec-Fetch-Site is refused (403), as every event is (ADR 0002).</summary>
    [Theory]
    [InlineData("site:cross-site")]
    [InlineData("site:same-origin")]
    [InlineData("origin:https://evil.example")]
    [InlineData("own-origin")]
    public async Task A_walk_event_carrying_browser_headers_is_refused(string headers)
    {
        var server = await startAsync();

        using var posted = await postAsync(server, Walk(stage: "walking", at: Start), request =>
        {
            if (headers == "own-origin")
                request.Headers.Add("Origin", server.Origin);
            else
                Headers.Apply(request, headers);
        });

        Assert.Equal(HttpStatusCode.Forbidden, posted.StatusCode);
        Assert.Empty(Walks(await currentBoardAsync(server), Repo));
    }

    /// <summary>A walk is saved with the board: a restart brings it back, and a signed-off one past its 10 minutes stays gone.</summary>
    [Fact]
    public async Task A_walk_is_saved_with_the_board_and_comes_back_after_a_restart()
    {
        var server = await startAsync();
        await SessionEvents.PostAsync(server, SessionEvents.Prompt("s1", Repo, "issue-49"));
        await postOkAsync(server, Walk(stage: "fixing", at: Start, fix: 3));
        await postOkAsync(server, Walk(stage: "signed-off", at: Start, phase: "Walk line"));
        await server.DisposeAsync();
        _servers.Remove(server);

        _clock.Advance(TimeSpan.FromMinutes(11));
        var restarted = await startAsync();

        var board = await currentBoardAsync(restarted);
        Assert.NotNull(BoardStream.Session(board, "s1"));
        var walk = Assert.Single(Walks(board, Repo));
        Assert.Equal("fixing", walk.GetProperty("stage").GetString());
        Assert.Equal(3, walk.GetProperty("counts").GetProperty("fix").GetInt32());
    }

    /// <summary>
    /// Once a signed-off walk has left the board, a late event from before its sign-off is still older, and is ignored: the
    /// walk doesn't come back.
    /// </summary>
    [Fact]
    public async Task A_late_older_event_after_sign_off_has_cleared_is_ignored()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postOkAsync(server, Walk(stage: "signed-off", at: Start));
        _clock.Advance(TimeSpan.FromMinutes(10));
        await stream.BoardWhereAsync(view => Walks(view, Repo).Count == 0);

        await postOkAsync(server, Walk(stage: "fixing", at: Start.AddMinutes(-1)));
        await postOkAsync(server, Walk(stage: "signed-off", at: Start.AddMinutes(-30), phase: "Walk line"));
        await postOkAsync(server, Walk(stage: "review", at: Start.AddMinutes(-31), phase: "Walk line"));

        Assert.Empty(Walks(await currentBoardAsync(server), Repo));
    }

    /// <summary>A saved file Wren can't use as a board (not a list or an object) starts an empty board, and Wren still starts.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("\"board\"")]
    public async Task A_saved_board_that_isnt_a_list_or_an_object_starts_empty(string saved)
    {
        Directory.CreateDirectory(_dataFolder);
        File.WriteAllText(Path.Combine(_dataFolder, "ops-board.json"), saved);

        var server = await startAsync();

        Assert.Empty((await currentBoardAsync(server)).GetProperty("repos").EnumerateArray());
    }

    /// <summary>A saved walk Wren can't read (a stage a later Wren added, say) loses only the walks, never the sessions.</summary>
    [Fact]
    public async Task An_unreadable_saved_walk_keeps_the_saved_sessions()
    {
        var server = await startAsync();
        await SessionEvents.PostAsync(server, SessionEvents.Prompt("s1", Repo, "issue-49"));
        await postOkAsync(server, Walk(stage: "fixing", at: Start));
        await server.DisposeAsync();
        _servers.Remove(server);
        var path = Path.Combine(_dataFolder, "ops-board.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"fixing\"", "\"retaking\"", StringComparison.Ordinal));

        var restarted = await startAsync();

        var board = await currentBoardAsync(restarted);
        Assert.NotNull(BoardStream.Session(board, "s1"));
        Assert.Empty(Walks(board, Repo));
    }

    /// <summary>A board saved before walks were (a plain list of sessions) still loads.</summary>
    [Fact]
    public async Task A_board_saved_before_walks_still_loads()
    {
        Directory.CreateDirectory(_dataFolder);
        var session = new
        {
            id = "old-1", branch = "main", issue = (int?)null, state = "working", stateSince = Start, lastEventAt = Start, lastKnown = false,
            lastPrompt = "Old prompt", lastMessage = (string?)null, request = (object?)null, tasks = (object?)null, subagents = 0,
        };
        File.WriteAllText(Path.Combine(_dataFolder, "ops-board.json"), JsonSerializer.Serialize(new[] { new { repo = Repo, session } }));

        var server = await startAsync();

        Assert.NotNull(BoardStream.Session(await currentBoardAsync(server), "old-1"));
    }

    /// <summary>One walk event as Workbench posts it; a test spoils a field to make it malformed.</summary>
    internal static Dictionary<string, object?> Walk(
        string stage, DateTimeOffset at, int round = 1, string phase = "Edge layout", int issue = 49, string repo = Repo,
        int pass = 0, int fix = 0, int fail = 0, int decide = 0, int done = 4, int of = 12, string[]? decisions = null) => new()
    {
        ["source"] = "workbench",
        ["kind"] = "walk",
        ["repo"] = repo,
        ["issue"] = issue,
        ["phase"] = phase,
        ["round"] = round,
        ["stage"] = stage,
        ["counts"] = new { pass, fix, fail, decide },
        ["decisions"] = decisions ?? [],
        ["shots"] = new { done, of },
        ["at"] = at,
    };

    /// <summary>A repo's walks on a board; none when the repo has no row.</summary>
    internal static IReadOnlyList<JsonElement> Walks(JsonElement board, string repo) =>
        board.GetProperty("repos").EnumerateArray()
            .Where(row => row.GetProperty("repo").GetString() == repo)
            .SelectMany(row => row.GetProperty("walks").EnumerateArray())
            .ToList();

    private static JsonElement Row(JsonElement board, string repo) =>
        board.GetProperty("repos").EnumerateArray().Single(row => row.GetProperty("repo").GetString() == repo);

    private static Task<HttpResponseMessage> postAsync(RunningServer server, object walk, Action<HttpRequestMessage>? configure = null) =>
        SessionEvents.PostAsync(server, walk, configure);

    private static async Task postOkAsync(RunningServer server, object walk)
    {
        using var posted = await postAsync(server, walk);
        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);
    }

    // The board a page connecting now gets.
    private static async Task<JsonElement> currentBoardAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        return await stream.NextBoardAsync();
    }

    private async Task<RunningServer> startAsync()
    {
        var server = new RunningServer
        {
            DataFolder = _dataFolder,
            KeepDataFolder = true,
            Configure = builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(_clock);
                builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
            },
        };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }
}
