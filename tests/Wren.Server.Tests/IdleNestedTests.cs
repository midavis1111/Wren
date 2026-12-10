using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Idle status, recent events and nested sessions (#51): a Working card whose session file has said idle for a minute
/// gives way, each session's last few hook events are kept, and a session another session started names its parent.
/// The clock and the process check are swapped in, the desktop app's session records sit in a test folder, and the
/// sweep runs every 50 ms.
/// </summary>
public sealed class IdleNestedTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 18, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly FakeLiveness _liveness = new();
    private readonly string _records = Path.Combine(Path.GetTempPath(), "wren-app-sessions", Guid.NewGuid().ToString("N"));
    private readonly List<RunningServer> _servers = [];

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
        if (Directory.Exists(_records))
            Directory.Delete(_records, recursive: true);
    }

    /// <summary>Test 1: a Working card whose file has said idle for 60 s becomes Your turn, keeping its last prompt.</summary>
    [Fact]
    public async Task A_working_card_idle_for_a_minute_becomes_your_turn()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Idle, Start, null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Build #51" }));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        _clock.Advance(SessionBoard.IdleGrace);
        var board = await stream.BoardWhereAsync(b => stateOf(b, "s1") == "yourTurn");

        var session = BoardStream.Session(board, "s1")!.Value;
        Assert.Equal("Build #51", session.GetProperty("lastPrompt").GetString());
        Assert.Equal(Start + SessionBoard.IdleGrace, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>Test 2: the same card, while the file has said idle for less than 60 s, stays Working.</summary>
    [Fact]
    public async Task A_working_card_idle_for_less_than_a_minute_stays_working()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Idle, Start + TimeSpan.FromSeconds(30), null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));

        _clock.Advance(SessionBoard.IdleGrace);
        await Task.Delay(300);

        Assert.Equal("working", stateOf(await boardAsync(server), "s1"));
    }

    /// <summary>Test 3: a Working card with no last prompt and no last message whose file says idle leaves the board.</summary>
    [Fact]
    public async Task A_working_card_that_never_had_a_prompt_leaves_when_idle()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("stray", IdleStatus.Idle, Start, null), new LiveSession("kept", IdleStatus.Idle, Start, null)]);
        var server = await startAsync();
        // A permission prompt answered in the session: Working, with no prompt or message (#60: a tool alone adds nothing).
        await post(server, SessionEvents.Event("Notification", "stray", fields: new { notification_type = "permission_prompt", message = "Claude needs your permission to use Bash" }));
        await post(server, SessionEvents.Event("PostToolUse", "stray", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "kept", fields: new { prompt = "Build it" }));
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Equal("working", stateOf(await stream.NextBoardAsync(), "stray"));

        _clock.Advance(SessionBoard.IdleGrace);
        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "stray") is null);

        Assert.Equal("yourTurn", stateOf(board, "kept"));
    }

    /// <summary>Test 4: a card holding an open permission Ask whose file says idle stays Needs you.</summary>
    [Fact]
    public async Task A_card_with_an_open_permission_ask_stays_needs_you_when_idle()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("asking", IdleStatus.Idle, Start, null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "asking"));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();
        using var cancel = new CancellationTokenSource();
        var held = holdAskAsync(server, SessionEvents.Event("PermissionRequest", "asking", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }), cancel.Token);
        await stream.BoardWhereAsync(b => b.GetProperty("repos").EnumerateArray().Any(row => row.GetProperty("asks").GetArrayLength() == 1));

        _clock.Advance(SessionBoard.IdleGrace);
        await Task.Delay(300);

        var board = await boardAsync(server);
        Assert.Equal("needsYou", stateOf(board, "asking"));
        Assert.Single(board.GetProperty("repos")[0].GetProperty("asks").EnumerateArray());
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);
    }

    /// <summary>Test 5: a Working card whose file says busy stays Working, however long.</summary>
    [Fact]
    public async Task A_working_card_whose_file_says_busy_stays_working()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));

        _clock.Advance(TimeSpan.FromHours(3));
        await Task.Delay(300);

        Assert.Equal("working", stateOf(await boardAsync(server), "s1"));
    }

    /// <summary>Test 6: a session file without a status leaves the card as it is.</summary>
    [Fact]
    public async Task A_session_file_without_a_status_leaves_the_card_as_it_is()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Unknown, null, null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));

        _clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(300);

        Assert.Equal("working", stateOf(await boardAsync(server), "s1"));
    }

    /// <summary>Test 7: with the check Off or Unreadable, a Working card stays Working.</summary>
    [Theory]
    [InlineData(LivenessStatus.Off)]
    [InlineData(LivenessStatus.Unreadable)]
    public async Task With_the_check_off_or_unreadable_a_working_card_stays_working(LivenessStatus status)
    {
        _liveness.Report = status == LivenessStatus.Off ? LivenessReport.Off : LivenessReport.Unreadable;
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));

        _clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(300);

        Assert.Equal("working", stateOf(await boardAsync(server), "s1"));
    }

    /// <summary>Test 8: a session's last events are listed newest first, at most the ring's size, with no prompt text.</summary>
    [Fact]
    public async Task A_sessions_last_events_are_listed_newest_first_without_prompt_text()
    {
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, null)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "secret words" }));
        for (var index = 0; index < SessionBoard.RecentEventsLimit; index++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await post(server, SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "secret command" } }));
        }
        _clock.Advance(TimeSpan.FromSeconds(1));
        await post(server, SessionEvents.Event("SubagentStart", "s1", fields: new { agent_id = "a1", agent_type = "Explore" }));

        using var response = await server.GetAsync("/api/ops/recent?session=s1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", body, StringComparison.Ordinal);
        var events = JsonDocument.Parse(body).RootElement.EnumerateArray().ToList();
        Assert.Equal(SessionBoard.RecentEventsLimit, events.Count);
        Assert.Equal("SubagentStart", events[0].GetProperty("event").GetString());
        Assert.Equal("a1", events[0].GetProperty("agentId").GetString());
        Assert.Equal("Explore", events[0].GetProperty("agentType").GetString());
        Assert.Equal(_clock.Now, events[0].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("PreToolUse", events[1].GetProperty("event").GetString());
        Assert.Equal("Bash", events[1].GetProperty("tool").GetString());
        Assert.True(events.Zip(events.Skip(1)).All(pair => pair.First.GetProperty("at").GetDateTimeOffset() >= pair.Second.GetProperty("at").GetDateTimeOffset()));

        using var unknown = await server.GetAsync("/api/ops/recent?session=nobody", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>A resume that put nothing on the board is still in the session's recent events: the stray event's neighbors.</summary>
    [Fact]
    public async Task Events_that_leave_the_board_alone_are_still_recorded()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));

        using var response = await server.GetAsync("/api/ops/recent?session=s1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));

        var only = Assert.Single(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray());
        Assert.Equal("SessionStart", only.GetProperty("event").GetString());
        Assert.Equal("resume", only.GetProperty("source").GetString());
    }

    /// <summary>Test 9: a session whose app record has spawnedFrom shows its parent's id and title on the board.</summary>
    [Fact]
    public async Task A_session_started_by_another_shows_its_parent()
    {
        record("local_aaaa1111-0000-0000-0000-000000000001", cli: "parent", title: "🟡 IP 2/5 - Wren Coordinator");
        record("local_bbbb2222-0000-0000-0000-000000000002", cli: "child", title: "Review #50", spawnedFrom: "local_aaaa1111-0000-0000-0000-000000000001");
        _liveness.Report = LivenessReport.From([
            new LiveSession("parent", IdleStatus.Busy, Start, "local_aaaa1111-0000-0000-0000-000000000001"),
            new LiveSession("child", IdleStatus.Busy, Start, "local_bbbb2222-0000-0000-0000-000000000002"),
        ]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "parent"));
        await post(server, SessionEvents.Event("UserPromptSubmit", "child"));
        await using var stream = await BoardStream.OpenAsync(server);

        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "child")?.GetProperty("parent").ValueKind == JsonValueKind.Object);

        var parent = BoardStream.Session(board, "child")!.Value.GetProperty("parent");
        Assert.Equal("parent", parent.GetProperty("id").GetString());
        Assert.Equal("🟡 IP 2/5 - Wren Coordinator", parent.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, BoardStream.Session(board, "parent")!.Value.GetProperty("parent").ValueKind);
    }

    /// <summary>A parent whose process isn't in the session files is named by its app record's CLI session id.</summary>
    [Fact]
    public async Task A_parent_not_running_is_named_from_its_record()
    {
        record("local_aaaa1111-0000-0000-0000-000000000001", cli: "parent-cli", title: "Coordinator");
        record("local_bbbb2222-0000-0000-0000-000000000002", cli: "child", title: "Side", spawnedFrom: "local_aaaa1111-0000-0000-0000-000000000001");
        _liveness.Report = LivenessReport.From([new LiveSession("child", IdleStatus.Busy, Start, "local_bbbb2222-0000-0000-0000-000000000002")]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "child"));
        await using var stream = await BoardStream.OpenAsync(server);

        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "child")?.GetProperty("parent").ValueKind == JsonValueKind.Object);

        Assert.Equal("parent-cli", BoardStream.Session(board, "child")!.Value.GetProperty("parent").GetProperty("id").GetString());
    }

    /// <summary>Test 10: a session whose app record is missing or won't read shows no parent and is otherwise unchanged.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{ cut off")]
    [InlineData("""{"spawnedFrom":"not an object"}""")]
    public async Task A_session_whose_record_is_missing_or_wont_read_has_no_parent(string? content)
    {
        if (content is not null)
            write("local_bbbb2222-0000-0000-0000-000000000002", content);
        _liveness.Report = LivenessReport.From([new LiveSession("child", IdleStatus.Busy, Start, "local_bbbb2222-0000-0000-0000-000000000002")]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "child", fields: new { prompt = "Do it" }));
        await Task.Delay(300);

        var board = await boardAsync(server);

        var child = BoardStream.Session(board, "child")!.Value;
        Assert.Equal(JsonValueKind.Null, child.GetProperty("parent").ValueKind);
        Assert.Equal("working", child.GetProperty("state").GetString());
        Assert.Equal("Do it", child.GetProperty("lastPrompt").GetString());
        Assert.Equal("ok", board.GetProperty("source").GetProperty("status").GetString());
    }

    // One desktop app record, under a profile, account and org folder as the app keeps them.
    private void record(string hostSessionId, string cli, string title, string? spawnedFrom = null)
    {
        var body = new Dictionary<string, object?> { ["sessionId"] = hostSessionId, ["cliSessionId"] = cli, ["title"] = title };
        if (spawnedFrom is not null)
            body["spawnedFrom"] = new { sessionId = spawnedFrom, taskId = "task_1", title };
        write(hostSessionId, JsonSerializer.Serialize(body));
    }

    private void write(string hostSessionId, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_records, "claude_profile", "claude-code-sessions", "account", "org")).FullName;
        File.WriteAllText(Path.Combine(folder, $"{hostSessionId}.json"), content);
    }

    private async Task<RunningServer> startAsync()
    {
        var server = new RunningServer
        {
            Configure = builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(_clock);
                builder.Services.AddSingleton<ISessionLiveness>(_liveness);
                builder.Services.AddSingleton<ISessionParents>(new ClaudeAppSessions(_records));
                builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
            },
        };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    // The board as a page opening now gets it.
    private static async Task<JsonElement> boardAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        return await stream.NextBoardAsync();
    }

    private static string? stateOf(JsonElement board, string id) => BoardStream.Session(board, id)?.GetProperty("state").GetString();

    // Posts a PermissionRequest to the asks endpoint as the hook does, held until the test cancels it.
    private static async Task holdAskAsync(RunningServer server, object payload, CancellationToken cancel)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}/api/ops/asks") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request, cancel);
        await response.Content.ReadAsStringAsync(cancel);
    }

    private static async Task post(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
