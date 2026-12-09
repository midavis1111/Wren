using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Session events reach the board: posted the way the hook posts them, read the way a page reads them.
/// Each test starts its own real host, so boards never share sessions.
/// </summary>
public sealed class SessionBoardTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly RunningServer _server;

    public SessionBoardTests()
    {
        _server = new RunningServer { Configure = builder => builder.Services.AddSingleton<TimeProvider>(_clock) };
    }

    /// <inheritdoc />
    public Task InitializeAsync() => _server.InitializeAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => _server.DisposeAsync();

    /// <summary>With no sessions, the board a page gets on connect is empty, and the stream isn't cached.</summary>
    [Fact]
    public async Task A_page_connecting_to_an_empty_board_gets_no_repos()
    {
        await using var stream = await BoardStream.OpenAsync(_server);

        var board = await stream.NextBoardAsync();

        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", stream.Response.Headers.CacheControl?.ToString());
        Assert.Equal(0, board.GetProperty("repos").GetArrayLength());
    }

    /// <summary>A prompt from a new session puts it on the board under its repo and branch, as Working since now.</summary>
    [Fact]
    public async Task A_prompt_from_a_new_session_shows_it_working_under_its_repo_and_branch()
    {
        using var posted = await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);

        await using var stream = await BoardStream.OpenAsync(_server);
        var board = await stream.NextBoardAsync();

        var repo = Assert.Single(board.GetProperty("repos").EnumerateArray());
        Assert.Equal("midavis1111/Wren", repo.GetProperty("repo").GetString());
        var session = Assert.Single(repo.GetProperty("sessions").EnumerateArray());
        Assert.Equal("s1", session.GetProperty("id").GetString());
        Assert.Equal("ops-sessions", session.GetProperty("branch").GetString());
        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>A finished turn moves the session to Your turn, and its time in state starts again.</summary>
    [Fact]
    public async Task A_finished_turn_moves_the_session_to_your_turn_and_resets_its_time_in_state()
    {
        await using var stream = await BoardStream.OpenAsync(_server);
        await stream.NextBoardAsync();
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        await stream.NextBoardAsync();

        _clock.Advance(TimeSpan.FromMinutes(6));
        using var posted = await SessionEvents.PostAsync(_server, SessionEvents.Stop("s1", "midavis1111/Wren", "ops-sessions"));
        var board = await stream.NextBoardAsync();

        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);
        var session = onlySession(board);
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal(Start.AddMinutes(6), session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>A second prompt while already Working leaves the time in state where it was.</summary>
    [Fact]
    public async Task Another_prompt_while_working_keeps_the_time_in_state()
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        _clock.Advance(TimeSpan.FromMinutes(2));
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));

        await using var stream = await BoardStream.OpenAsync(_server);
        var session = onlySession(await stream.NextBoardAsync());

        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>Two sessions in one repo share its row; a session in another repo gets a row of its own.</summary>
    [Fact]
    public async Task Sessions_are_grouped_one_row_per_repo()
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        await SessionEvents.PostAsync(_server, SessionEvents.Stop("s2", "midavis1111/Wren", "shell"));
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s3", "laurenshope/inventory", "main"));

        await using var stream = await BoardStream.OpenAsync(_server);
        var repos = (await stream.NextBoardAsync()).GetProperty("repos").EnumerateArray().ToList();

        Assert.Equal(["laurenshope/inventory", "midavis1111/Wren"], repos.Select(r => r.GetProperty("repo").GetString()));
        Assert.Equal(["s3"], sessionIds(repos[0]));
        Assert.Equal(["s1", "s2"], sessionIds(repos[1]));
    }

    /// <summary>Every open page gets each change as it happens, with no reload.</summary>
    [Fact]
    public async Task Every_open_page_gets_each_change()
    {
        await using var first = await BoardStream.OpenAsync(_server);
        await using var second = await BoardStream.OpenAsync(_server);
        await first.NextBoardAsync();
        await second.NextBoardAsync();

        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));

        Assert.Equal("s1", onlySession(await first.NextBoardAsync()).GetProperty("id").GetString());
        Assert.Equal("s1", onlySession(await second.NextBoardAsync()).GetProperty("id").GetString());
    }

    /// <summary>
    /// The events endpoint takes only requests with no Origin and no Sec-Fetch-Site (ADR 0002): a browser
    /// always adds one, even on Wren's own pages, so no web page can post an event.
    /// </summary>
    [Theory]
    [InlineData("site:cross-site")]
    [InlineData("site:same-site")]
    [InlineData("site:same-origin")]
    [InlineData("site:none")]
    [InlineData("origin:https://evil.example")]
    [InlineData("origin:null")]
    [InlineData("own-origin")]
    [InlineData("site:same-origin|own-origin")]
    public async Task An_event_carrying_browser_headers_is_refused(string headers)
    {
        using var response = await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"), request =>
        {
            Headers.Apply(request, headers.Replace("own-origin", $"origin:{_server.Origin}"));
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Equal(0, (await stream.NextBoardAsync()).GetProperty("repos").GetArrayLength());
    }

    /// <summary>The events endpoint is still behind the Host guard.</summary>
    [Fact]
    public async Task An_event_with_a_foreign_host_is_refused()
    {
        using var response = await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"), request =>
        {
            request.Headers.Host = $"evil.example:{_server.Port}";
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>An event without a session id or repo, or that isn't JSON, is refused and changes nothing.</summary>
    [Theory]
    [InlineData("""{"hook_event_name":"UserPromptSubmit","repo":"a/b","branch":"main"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":"UserPromptSubmit","branch":"main"}""")]
    [InlineData("""{"session_id":"s1","repo":"a/b","branch":"main"}""")]
    [InlineData("not json")]
    public async Task A_malformed_event_is_refused(string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}{SessionEvents.EventsPath}")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        using var response = await _server.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Equal(0, (await stream.NextBoardAsync()).GetProperty("repos").GetArrayLength());
    }

    /// <summary>An event Ops doesn't use yet is accepted and changes nothing, so the hook never sees an error.</summary>
    [Fact]
    public async Task An_event_ops_does_not_use_yet_is_accepted_and_ignored()
    {
        var payload = new Dictionary<string, object>
        {
            ["session_id"] = "s1",
            ["hook_event_name"] = "PreCompact",
            ["repo"] = "midavis1111/Wren",
            ["branch"] = "ops-sessions",
        };

        using var response = await SessionEvents.PostAsync(_server, payload);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Equal(0, (await stream.NextBoardAsync()).GetProperty("repos").GetArrayLength());
    }

    /// <summary>The board stream is a data API: refused, with no body, to anything that can't prove it's same-origin.</summary>
    [Theory]
    [MemberData(nameof(SameOriginGuardTests.ForeignHeaders), MemberType = typeof(SameOriginGuardTests))]
    public async Task The_board_stream_is_refused_to_other_websites(string headers)
    {
        using var response = await _server.GetAsync(BoardStream.BoardPath, configure: r => Headers.Apply(r, headers));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The board replaces the Ops placeholder API.</summary>
    [Fact]
    public async Task The_ops_placeholder_api_is_gone()
    {
        using var response = await _server.GetAsync("/api/ops", configure: r => r.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>The desktop app relaunching an unloaded session fires a resume; that alone doesn't put it on the board.</summary>
    [Fact]
    public async Task A_resume_for_an_unknown_session_leaves_it_off_the_board()
    {
        using var posted = await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));

        await using var stream = await BoardStream.OpenAsync(_server);
        var board = await stream.NextBoardAsync();

        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);
        Assert.Empty(BoardStream.Sessions(board));
    }

    /// <summary>The session's next real event brings it back after a resume that left it off.</summary>
    [Fact]
    public async Task A_prompt_after_a_resume_puts_the_session_on_the_board()
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));

        await using var stream = await BoardStream.OpenAsync(_server);
        var session = onlySession(await stream.NextBoardAsync());

        Assert.Equal("working", session.GetProperty("state").GetString());
    }

    /// <summary>A resume of a session that has ended doesn't revive it; it stays Ended until it drops off.</summary>
    [Fact]
    public async Task A_resume_of_an_ended_session_leaves_it_ended()
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionEnd", "s1", fields: new { reason = "other" }));
        _clock.Advance(TimeSpan.FromMinutes(3));
        await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));

        await using var stream = await BoardStream.OpenAsync(_server);
        var session = onlySession(await stream.NextBoardAsync());

        Assert.Equal("ended", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>A resume of a session already live on the board changes nothing about it.</summary>
    [Fact]
    public async Task A_resume_of_a_live_session_changes_nothing()
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Prompt("s1", "midavis1111/Wren", "ops-sessions"));
        _clock.Advance(TimeSpan.FromMinutes(3));
        await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "resume" }));

        await using var stream = await BoardStream.OpenAsync(_server);
        var session = onlySession(await stream.NextBoardAsync());

        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>A fresh start still puts a new session on the board at Your turn.</summary>
    [Theory]
    [InlineData("startup")]
    [InlineData("clear")]
    [InlineData("fork")]
    public async Task A_start_for_an_unknown_session_puts_it_on_the_board_at_your_turn(string source)
    {
        await SessionEvents.PostAsync(_server, SessionEvents.Event("SessionStart", "s1", fields: new { source }));

        await using var stream = await BoardStream.OpenAsync(_server);
        var session = onlySession(await stream.NextBoardAsync());

        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
    }

    private static JsonElement onlySession(JsonElement board)
    {
        var repo = Assert.Single(board.GetProperty("repos").EnumerateArray());
        return Assert.Single(repo.GetProperty("sessions").EnumerateArray());
    }

    private static IEnumerable<string?> sessionIds(JsonElement repo) =>
        repo.GetProperty("sessions").EnumerateArray().Select(s => s.GetProperty("id").GetString());
}
