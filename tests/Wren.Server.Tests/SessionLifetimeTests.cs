using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// How sessions leave the board (by time, by a dead process), how far Ops trusts its sources, and how the board
/// survives a restart. The clock and the process check are swapped in, and the sweep runs every 50 ms, so the
/// rules are tested without waiting.
/// </summary>
public sealed class SessionLifetimeTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly FakeLiveness _liveness = new() { Report = LivenessReport.Off };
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

    /// <summary>A session at Your turn with no event for 2 hours drops off, and open pages update.</summary>
    [Fact]
    public async Task A_session_at_your_turn_for_two_hours_drops_off()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("Stop", "idle"));
        _clock.Advance(TimeSpan.FromMinutes(90));
        await post(server, SessionEvents.Event("Stop", "busy"));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        _clock.Advance(TimeSpan.FromMinutes(30));
        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "idle") is null);

        Assert.NotNull(BoardStream.Session(board, "busy"));
    }

    /// <summary>A session that Needs you is still there after 2 hours with no event.</summary>
    [Fact]
    public async Task A_session_that_needs_you_never_drops_by_time()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("PermissionRequest", "asking", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }));
        await post(server, SessionEvents.Event("Stop", "idle"));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        _clock.Advance(TimeSpan.FromHours(5));
        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "idle") is null);

        Assert.Equal("needsYou", BoardStream.Session(board, "asking")!.Value.GetProperty("state").GetString());
    }

    /// <summary>A session that ends shows as ended, then drops off 30 minutes later.</summary>
    [Fact]
    public async Task An_ended_session_shows_ended_then_drops_after_thirty_minutes()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));
        _clock.Advance(TimeSpan.FromMinutes(5));
        await post(server, SessionEvents.Event("SessionEnd", "s1", fields: new { reason = "prompt_input_exit" }));
        await using var stream = await BoardStream.OpenAsync(server);
        var ended = BoardStream.Session(await stream.NextBoardAsync(), "s1")!.Value;
        Assert.Equal("ended", ended.GetProperty("state").GetString());
        Assert.Equal(Start.AddMinutes(5), ended.GetProperty("stateSince").GetDateTimeOffset());

        _clock.Advance(TimeSpan.FromMinutes(29));
        await Task.Delay(200);
        await using (var check = await BoardStream.OpenAsync(server))
            Assert.NotNull(BoardStream.Session(await check.NextBoardAsync(), "s1"));

        _clock.Advance(TimeSpan.FromMinutes(1));
        await stream.BoardWhereAsync(b => BoardStream.Session(b, "s1") is null);
    }

    /// <summary>A dropped session that reports again comes back as new.</summary>
    [Fact]
    public async Task A_dropped_session_comes_back_on_a_new_event()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("Stop", "s1", fields: new { last_assistant_message = "old" }));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        await stream.BoardWhereAsync(b => BoardStream.Session(b, "s1") is null);

        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));

        var back = BoardStream.Session(await stream.NextBoardAsync(), "s1")!.Value;
        Assert.Equal("working", back.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, back.GetProperty("lastMessage").ValueKind);
    }

    /// <summary>A session whose process is gone drops off within one check, whatever its state.</summary>
    [Fact]
    public async Task A_session_whose_process_is_gone_drops_off()
    {
        _liveness.Report = LivenessReport.Of(["alive", "asking"]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "alive"));
        await post(server, SessionEvents.Event("PermissionRequest", "asking", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "crashed"));
        await using var stream = await BoardStream.OpenAsync(server);

        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "crashed") is null);
        Assert.NotNull(BoardStream.Session(board, "alive"));
        Assert.NotNull(BoardStream.Session(board, "asking"));

        _liveness.Report = LivenessReport.Of(["alive"]);
        board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "asking") is null);
        Assert.NotNull(BoardStream.Session(board, "alive"));
        Assert.Equal("ok", board.GetProperty("source").GetProperty("status").GetString());
    }

    /// <summary>An ended session stays its 30 minutes even though its process is gone.</summary>
    [Fact]
    public async Task An_ended_session_stays_after_its_process_is_gone()
    {
        _liveness.Report = LivenessReport.Of([]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("SessionEnd", "s1", fields: new { reason = "other" }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "crashed"));
        await using var stream = await BoardStream.OpenAsync(server);

        var board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "crashed") is null);

        Assert.NotNull(BoardStream.Session(board, "s1"));
    }

    /// <summary>
    /// When Claude Code's session files can't be read, Ops shows the source degraded, keeps every session, and
    /// still ages them out by time.
    /// </summary>
    [Fact]
    public async Task Unreadable_session_files_degrade_the_source_and_sessions_age_by_time_only()
    {
        _liveness.Report = LivenessReport.Of(["s1", "s2"]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(server, SessionEvents.Event("Stop", "s2"));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        _liveness.Report = LivenessReport.Unreadable;
        var board = await stream.BoardWhereAsync(b => b.GetProperty("source").GetProperty("status").GetString() == "degraded");
        Assert.Equal(Start, board.GetProperty("source").GetProperty("since").GetDateTimeOffset());
        Assert.Equal(2, BoardStream.Sessions(board).Count);

        _clock.Advance(TimeSpan.FromHours(2));
        board = await stream.BoardWhereAsync(b => BoardStream.Session(b, "s2") is null);
        Assert.NotNull(BoardStream.Session(board, "s1"));
        Assert.Equal("degraded", board.GetProperty("source").GetProperty("status").GetString());

        _liveness.Report = LivenessReport.Of(["s1"]);
        await stream.BoardWhereAsync(b => b.GetProperty("source").GetProperty("status").GetString() == "ok");
    }

    /// <summary>An event Wren can't understand marks the source broken, without dropping or blanking the board.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("""{"hook_event_name":"UserPromptSubmit","repo":"a/b"}""")]
    [InlineData("""{"sessionId":"s9","event":"prompt","repo":"a/b"}""")]
    public async Task An_event_wren_cannot_understand_marks_the_source_broken(string body)
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));

        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{SessionEvents.EventsPath}")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var board = await stream.NextBoardAsync();
        Assert.Equal("broken", board.GetProperty("source").GetProperty("status").GetString());
        Assert.Equal(Start.AddMinutes(1), board.GetProperty("source").GetProperty("since").GetDateTimeOffset());
        Assert.NotNull(BoardStream.Session(board, "s1"));

        await post(server, SessionEvents.Event("Stop", "s1"));
        Assert.Equal("ok", (await stream.NextBoardAsync()).GetProperty("source").GetProperty("status").GetString());
    }

    /// <summary>After a restart, sessions from before it are back, marked last known, with everything they showed.</summary>
    [Fact]
    public async Task After_a_restart_the_board_is_back_marked_last_known()
    {
        var before = await startAsync();
        await post(before, SessionEvents.Event("UserPromptSubmit", "s1", branch: "issue-19", fields: new { prompt = "Build #19" }));
        await post(before, SessionEvents.Event("PostToolUse", "s1", branch: "issue-19", fields: new
        {
            tool_name = "mcp__ccd_turn__update_plan",
            tool_input = new { items = new[] { new { content = "One", status = "in_progress" } } },
        }));
        await post(before, SessionEvents.Event("SubagentStart", "s1", branch: "issue-19", fields: new { agent_id = "a1" }));
        await post(before, SessionEvents.Event("PermissionRequest", "s2", repo: "laurenshope/inventory", branch: "main", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } }));
        await stopAsync(before);

        _clock.Advance(TimeSpan.FromMinutes(10));
        var after = await startAsync();
        await using var first = await BoardStream.OpenAsync(after);
        await using var second = await BoardStream.OpenAsync(after);
        var board = await first.NextBoardAsync();

        Assert.Equal(board.GetRawText(), (await second.NextBoardAsync()).GetRawText());
        var s1 = BoardStream.Session(board, "s1")!.Value;
        Assert.True(s1.GetProperty("lastKnown").GetBoolean());
        Assert.Equal(Start, s1.GetProperty("lastEventAt").GetDateTimeOffset());
        Assert.Equal("working", s1.GetProperty("state").GetString());
        Assert.Equal("issue-19", s1.GetProperty("branch").GetString());
        Assert.Equal(19, s1.GetProperty("issue").GetInt32());
        Assert.Equal("Build #19", s1.GetProperty("lastPrompt").GetString());
        Assert.Equal("One", s1.GetProperty("tasks")[0].GetProperty("content").GetString());
        Assert.Equal(1, s1.GetProperty("subagents").GetInt32());
        var s2 = BoardStream.Session(board, "s2")!.Value;
        Assert.Equal("dotnet test", s2.GetProperty("request").GetProperty("detail").GetString());
        Assert.Equal(["laurenshope/inventory", "midavis1111/Wren"], board.GetProperty("repos").EnumerateArray().Select(r => r.GetProperty("repo").GetString()));
    }

    /// <summary>A restored session's last-known mark clears when it reports again.</summary>
    [Fact]
    public async Task A_restored_session_clears_last_known_on_a_new_event()
    {
        var before = await startAsync();
        await post(before, SessionEvents.Event("UserPromptSubmit", "s1"));
        await stopAsync(before);

        var after = await startAsync();
        await post(after, SessionEvents.Event("Stop", "s1"));

        await using var stream = await BoardStream.OpenAsync(after);
        Assert.False(BoardStream.Session(await stream.NextBoardAsync(), "s1")!.Value.GetProperty("lastKnown").GetBoolean());
    }

    /// <summary>Sessions past their time limit at restart are left off.</summary>
    [Fact]
    public async Task Sessions_past_their_limit_at_restart_are_left_off()
    {
        var before = await startAsync();
        await post(before, SessionEvents.Event("Stop", "idle"));
        await post(before, SessionEvents.Event("SessionEnd", "ended", fields: new { reason = "other" }));
        await post(before, SessionEvents.Event("UserPromptSubmit", "working"));
        await stopAsync(before);

        _clock.Advance(TimeSpan.FromHours(3));
        var after = await startAsync();

        await using var stream = await BoardStream.OpenAsync(after);
        Assert.Equal(["working"], BoardStream.Sessions(await stream.NextBoardAsync()).Select(s => s.GetProperty("id").GetString()));
    }

    /// <summary>Sessions whose process is gone at restart are left off.</summary>
    [Fact]
    public async Task Sessions_whose_process_is_gone_at_restart_are_left_off()
    {
        var before = await startAsync();
        await post(before, SessionEvents.Event("UserPromptSubmit", "alive"));
        await post(before, SessionEvents.Event("UserPromptSubmit", "gone"));
        await stopAsync(before);

        _liveness.Report = LivenessReport.Of(["alive"]);
        var after = await startAsync();

        await using var stream = await BoardStream.OpenAsync(after);
        Assert.Equal(["alive"], BoardStream.Sessions(await stream.NextBoardAsync()).Select(s => s.GetProperty("id").GetString()));
    }

    /// <summary>A missing or unreadable saved board starts an empty one, and Wren still starts.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("""{"sessions":[]}""")]
    [InlineData("""[{"repo":"a/b"}, null]""")]
    public async Task A_missing_or_unreadable_saved_board_starts_empty(string? saved)
    {
        if (saved is not null)
        {
            Directory.CreateDirectory(_dataFolder);
            await File.WriteAllTextAsync(Path.Combine(_dataFolder, "ops-board.json"), saved);
        }

        var server = await startAsync();

        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1"));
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
                builder.Services.AddSingleton<ISessionLiveness>(_liveness);
                builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
            },
        };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    private async Task stopAsync(RunningServer server)
    {
        _servers.Remove(server);
        await server.DisposeAsync();
    }

    private static async Task post(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
