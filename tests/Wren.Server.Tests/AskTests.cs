using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Asks (#44): the hook's PermissionRequest held open on the asks endpoint until Mike answers it from a page, he
/// answers in the session, or it times out. Driven from outside, as the hook and a page do: the asks endpoint and the
/// answer API over HTTP, the board stream, and the real hook script.
/// </summary>
public sealed class AskTests : IAsyncLifetime
{
    private const string AsksPath = "/api/ops/asks";
    private const string AnswerPath = "/api/ops/asks/answer";
    private const string AllowOutput = """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}""";
    private const string DenyOutput = """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Mike denied this from Wren."}}}""";

    private readonly List<RunningServer> _servers = [];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wren-ask-tests", Guid.NewGuid().ToString("N"));

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
        HookRunner.DeleteFolder(_root);
    }

    /// <summary>Eval 5: with no board page open, an Ask gets no decision in under a second, and the session still Needs you.</summary>
    [Fact]
    public async Task With_no_board_page_open_an_ask_gets_no_decision_at_once()
    {
        var server = await startAsync();

        var clock = Stopwatch.StartNew();
        var answer = await postAskAsync(server, permission("s-1"));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}.");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Decision);
        await using var stream = await BoardStream.OpenAsync(server);
        var board = await stream.NextBoardAsync();
        Assert.Equal("needsYou", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        Assert.Empty(asks(board));
    }

    /// <summary>A held Ask is on its repo's row with its whole command, never shortened, and Allow / Deny.</summary>
    [Fact]
    public async Task A_held_ask_is_on_its_repo_row_with_its_whole_command()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var command = "dotnet test " + string.Join(' ', Enumerable.Range(0, 400).Select(index => $"--arg{index}"));
        Assert.True(command.Length > SessionBoard.TextLimit);

        var held = postAskAsync(server, permission("s-1", command: command, repo: "acme/widgets", branch: "issue-7"));
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 1);

        var row = Assert.Single(board.GetProperty("repos").EnumerateArray());
        Assert.Equal("acme/widgets", row.GetProperty("repo").GetString());
        var ask = Assert.Single(row.GetProperty("asks").EnumerateArray());
        Assert.Equal("permission", ask.GetProperty("kind").GetString());
        Assert.Equal("Bash", ask.GetProperty("tool").GetString());
        Assert.Equal(command, ask.GetProperty("text").GetString());
        Assert.Equal("issue-7", ask.GetProperty("branch").GetString());
        Assert.Equal("open", ask.GetProperty("state").GetString());
        Assert.Equal(["allow", "deny"], ask.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()));
        Assert.False(held.IsCompleted);

        await answerAsync(server, ask.GetProperty("id").GetString()!, "deny");
        await held;
    }

    /// <summary>Allow and Deny each reach the held request, and the Ask leaves the board.</summary>
    [Theory]
    [InlineData("allow")]
    [InlineData("deny")]
    public async Task An_answer_reaches_the_held_request_and_the_ask_leaves_the_board(string key)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var answered = await answerAsync(server, id, key);

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(key, answer.Decision);
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 0);
        // Claude carries on once it has its answer.
        Assert.Equal("working", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
    }

    /// <summary>Answering one of a session's two held asks leaves it Needs you: the other still waits on Mike.</summary>
    [Fact]
    public async Task Answering_one_of_two_asks_leaves_the_session_needing_you()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var main = postAskAsync(server, permission("s-1", command: "dotnet test"));
        var agent = postAskAsync(server, withAgent(permission("s-1", command: "git push"), "agent-1"));
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 2);
        var mainId = idOf(asks(board).Single(ask => ask.GetProperty("text").GetString() == "dotnet test"));

        await answerAsync(server, mainId, "allow");

        Assert.Equal("allow", (await main.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        board = await stream.BoardWhereAsync(view => asks(view).Count == 1);
        Assert.Equal("needsYou", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        await answerAsync(server, idOf(asks(board)[0]), "deny");
        await agent.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A denied tool never runs, so the session stops showing it; an allowed one starts when Mike allows it, so its time
    /// counts from then.
    /// </summary>
    [Theory]
    [InlineData("deny")]
    [InlineData("allow")]
    public async Task Answering_sets_what_the_session_is_doing(string key)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startAsync(builder => builder.Services.AddSingleton<TimeProvider>(clock));
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1"));
        await postEventAsync(server, SessionEvents.Event("PreToolUse", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } }));
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        clock.Advance(TimeSpan.FromMinutes(2));
        await answerAsync(server, id, key);

        await held.WaitAsync(TimeSpan.FromSeconds(5));
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 0);
        var doing = BoardStream.Session(board, "s-1")!.Value.GetProperty("doing");
        if (key == "deny")
        {
            Assert.Equal(JsonValueKind.Null, doing.ValueKind);
        }
        else
        {
            Assert.Equal("dotnet test", doing.GetProperty("target").GetString());
            Assert.Equal(clock.GetUtcNow(), doing.GetProperty("since").GetDateTimeOffset());
        }
    }

    /// <summary>Eval 1: an unknown or closed Ask id gets 409 with its state, and every other held hook is unchanged.</summary>
    [Fact]
    public async Task An_unknown_or_closed_ask_gets_409_and_other_held_asks_are_unchanged()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var first = postAskAsync(server, permission("s-1"));
        var second = postAskAsync(server, permission("s-2", repo: "acme/other"));
        var both = asks(await stream.BoardWhereAsync(view => asks(view).Count == 2));
        var firstId = idOf(both.Single(ask => ask.GetProperty("sessionId").GetString() == "s-1"));
        var secondId = idOf(both.Single(ask => ask.GetProperty("sessionId").GetString() == "s-2"));

        using var unknown = await answerAsync(server, "no-such-ask", "allow");
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        Assert.Equal("unknown", await stateOfAsync(unknown));

        using var answered = await answerAsync(server, firstId, "allow");
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("allow", (await first.WaitAsync(TimeSpan.FromSeconds(5))).Decision);

        using var again = await answerAsync(server, firstId, "deny");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("answered", await stateOfAsync(again));

        // The other session's Ask is still held and still open, and still answers as itself.
        Assert.False(second.IsCompleted);
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 1);
        Assert.Equal(secondId, idOf(Assert.Single(asks(board))));
        using var secondAnswer = await answerAsync(server, secondId, "deny");
        Assert.Equal(HttpStatusCode.NoContent, secondAnswer.StatusCode);
        Assert.Equal("deny", (await second.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
    }

    /// <summary>Eval 2: two answers to one Ask at the same moment: exactly one reaches the hook, the other gets 409.</summary>
    [Fact]
    public async Task Two_answers_at_once_only_one_reaches_the_hook()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        for (var round = 0; round < 10; round++)
        {
            var sessionId = $"s-{round}";
            var held = postAskAsync(server, permission(sessionId));
            var id = idOf(await openAskAsync(stream, sessionId));

            using var start = new ManualResetEventSlim();
            var allow = Task.Run(async () => { start.Wait(); return await answerAsync(server, id, "allow"); });
            var deny = Task.Run(async () => { start.Wait(); return await answerAsync(server, id, "deny"); });
            start.Set();
            using var allowed = await allow;
            using var denied = await deny;

            var statuses = new[] { allowed.StatusCode, denied.StatusCode };
            Assert.Single(statuses, status => status == HttpStatusCode.NoContent);
            Assert.Single(statuses, status => status == HttpStatusCode.Conflict);
            var winner = allowed.StatusCode == HttpStatusCode.NoContent ? "allow" : "deny";
            Assert.Equal(winner, (await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        }
    }

    /// <summary>
    /// Eval 3: through the real hook, Allow prints exactly the allow decision (no updatedInput, no updatedPermissions),
    /// and Deny exactly the deny decision with its message.
    /// </summary>
    [Theory]
    [InlineData("allow", AllowOutput)]
    [InlineData("deny", DenyOutput)]
    public async Task The_hook_prints_exactly_the_decision(string key, string expected)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "issue-7");

        var hook = HookRunner.RunAsync(hookPayload("hook-1", repo), server.Port, TimeSpan.FromSeconds(30));
        var id = idOf(await openAskAsync(stream, "hook-1"));
        using var answered = await answerAsync(server, id, key);
        var run = await hook;

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(expected, run.Output.Trim());
        Assert.Equal("", run.Error);
        var decision = JsonDocument.Parse(run.Output).RootElement.GetProperty("hookSpecificOutput").GetProperty("decision");
        Assert.False(decision.TryGetProperty("updatedInput", out _));
        Assert.False(decision.TryGetProperty("updatedPermissions", out _));
    }

    /// <summary>Eval 4 (PermissionRequest): with Wren off, the hook exits 0 with no output in under 2 seconds.</summary>
    [Fact]
    public async Task With_wren_off_the_hook_exits_quietly_and_quickly()
    {
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var run = await HookRunner.RunAsync(hookPayload("hook-off", repo), RunningServer.FreePort());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
    }

    /// <summary>With no board page open, the hook prints nothing and exits at once, so Claude's own prompt carries on.</summary>
    [Fact]
    public async Task With_no_board_page_open_the_hook_prints_nothing()
    {
        var server = await startAsync();
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var run = await HookRunner.RunAsync(hookPayload("hook-1", repo), server.Port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
    }

    /// <summary>The hook's other events are posted as before, and never wait.</summary>
    [Fact]
    public async Task The_hooks_other_events_are_unchanged()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");
        var stop = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            // Not a question: a question Stop is held (#45, QuestionAskTests).
            ["session_id"] = "hook-1", ["cwd"] = repo, ["hook_event_name"] = "Stop", ["last_assistant_message"] = "Committed.",
        });

        var run = await HookRunner.RunAsync(stop, server.Port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        var board = await stream.BoardWhereAsync(view => BoardStream.Session(view, "hook-1") is not null);
        Assert.Equal("yourTurn", BoardStream.Session(board, "hook-1")!.Value.GetProperty("state").GetString());
        Assert.Empty(asks(board));
    }

    /// <summary>Eval 11: the answer API refuses any request that doesn't prove it came from Wren's own pages.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("origin:https://evil.example")]
    [InlineData("site:cross-site")]
    [InlineData("site:same-site")]
    public async Task The_answer_api_refuses_cross_origin_requests(string headers)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}") { Content = JsonContent.Create(new { id, key = "allow" }) };
        Headers.Apply(request, headers);
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(held.IsCompleted);
        await answerAsync(server, id, "deny");
        Assert.Equal("deny", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
    }

    /// <summary>Eval 11: the asks endpoint refuses any request carrying Origin or Sec-Fetch-Site, Wren's own page included.</summary>
    [Theory]
    [InlineData("site:same-origin")]
    [InlineData("own-origin")]
    [InlineData("origin:https://evil.example")]
    [InlineData("site:cross-site")]
    [InlineData("site:none")]
    public async Task The_asks_endpoint_refuses_any_request_a_browser_would_send(string headers)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(permission("s-1")) };
        Headers.Apply(request, headers == "own-origin" ? $"origin:{server.Origin}" : headers);
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>A key Wren doesn't know, one that doesn't fit a permission ask, and a missing id or key get 400.</summary>
    [Theory]
    [InlineData("""{"id":"ID","key":"always-allow"}""")]
    [InlineData("""{"id":"ID","key":"commit"}""")]
    [InlineData("""{"id":"ID","key":"ALLOW"}""")]
    [InlineData("""{"id":"ID"}""")]
    [InlineData("""{"key":"allow"}""")]
    [InlineData("not json")]
    public async Task A_bad_answer_gets_400_and_the_ask_stays_open(string body)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}")
        {
            Content = new StringContent(body.Replace("ID", id), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(held.IsCompleted);
        using var answered = await answerAsync(server, id, "allow");
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        await held;
    }

    /// <summary>A post to the asks endpoint Wren can't read gets 400 and marks the Sessions source broken.</summary>
    [Theory]
    [InlineData("""{"hook_event_name":"PermissionRequest","repo":"acme/widgets"}""")]
    [InlineData("""{"session_id":"s-1","hook_event_name":"UserPromptSubmit","repo":"acme/widgets","branch":"main"}""")]
    [InlineData("not json")]
    public async Task An_ask_wren_cannot_read_gets_400_and_marks_the_source_broken(string body)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.NextBoardAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await stream.BoardWhereAsync(view => view.GetProperty("source").GetProperty("status").GetString() == "broken");
    }

    /// <summary>
    /// No answer for 10 minutes (time injected): the held request ends with no decision, the Ask leaves the board, and
    /// a late answer gets 409 timed out.
    /// </summary>
    [Fact]
    public async Task An_ask_with_no_answer_for_ten_minutes_times_out_with_no_decision()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startAsync(builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
        });
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        await Task.Delay(300);
        Assert.False(held.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(answer.Decision);
        await stream.BoardWhereAsync(view => asks(view).Count == 0);
        using var late = await answerAsync(server, id, "allow");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("timedOut", await stateOfAsync(late));
    }

    /// <summary>
    /// Mike answers in the session: the same session's next prompt, the tool running, or the session ending releases the
    /// held request with no decision in under a second, and the Ask leaves the board.
    /// </summary>
    [Theory]
    [InlineData("UserPromptSubmit")]
    [InlineData("PostToolUse")]
    [InlineData("PostToolUseFailure")]
    [InlineData("SessionEnd")]
    public async Task Answering_in_the_session_releases_the_ask(string hookEventName)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        var clock = Stopwatch.StartNew();
        await postEventAsync(server, SessionEvents.Event(hookEventName, "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test", description = "Run the tests" }, prompt = "Yes" }));
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}.");
        Assert.Null(answer.Decision);
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 0);
        // The row agrees with the card: it no longer Needs you.
        Assert.NotEqual("needsYou", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        using var late = await answerAsync(server, id, "allow");
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>Another session's events, and a different tool running in the same session, leave the Ask held.</summary>
    [Fact]
    public async Task Other_events_leave_the_ask_held()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-2"));
        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-2", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } }));
        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "Read", tool_input = new { file_path = "a.cs" }, agent_id = "agent-1" }));
        // A parallel Bash call that needed no asking finishes: it isn't the one held.
        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git status" } }));
        // The same tool and input on a subagent's thread isn't this one either.
        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test", description = "Run the tests" }, agent_id = "agent-1" }));
        await postEventAsync(server, SessionEvents.Event("Notification", "s-1", fields: new { notification_type = "permission_prompt", message = "Claude needs your permission" }));
        // A parallel call that needed no asking fails: also not the one held.
        await postEventAsync(server, SessionEvents.Event("PostToolUseFailure", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git fetch" } }));
        await Task.Delay(300);

        Assert.False(held.IsCompleted);
        // The row agrees with the card still held above it.
        await using (var check = await BoardStream.OpenAsync(server))
            Assert.Equal("needsYou", BoardStream.Session(await check.NextBoardAsync(), "s-1")!.Value.GetProperty("state").GetString());
        using var answered = await answerAsync(server, id, "allow");
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("allow", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
    }

    /// <summary>
    /// Two subagents in one session ask at once: both are held and each answers as itself. A newer ask from the same
    /// thread does release the older one: that thread has moved on.
    /// </summary>
    [Fact]
    public async Task Asks_from_two_subagents_are_both_held_and_a_newer_ask_on_one_thread_replaces_the_older()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var first = postAskAsync(server, withAgent(permission("s-1", command: "dotnet test"), "agent-1"));
        await openAskAsync(stream, "s-1");
        var second = postAskAsync(server, withAgent(permission("s-1", command: "git push"), "agent-2"));
        await stream.BoardWhereAsync(view => asks(view).Count == 2);
        Assert.False(first.IsCompleted);

        var third = postAskAsync(server, withAgent(permission("s-1", command: "git push --force"), "agent-2"));
        Assert.Null((await second.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 2 && asks(view).Any(ask => ask.GetProperty("text").GetString() == "git push --force"));
        Assert.DoesNotContain(asks(board), ask => ask.GetProperty("text").GetString() == "git push");
        Assert.False(first.IsCompleted);

        foreach (var ask in asks(board))
            await answerAsync(server, idOf(ask), "deny");
        Assert.Equal("deny", (await first.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        Assert.Equal("deny", (await third.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
    }

    /// <summary>
    /// The card's text keeps whatever decides the risk: a shell's command (Bash or PowerShell) with every flag but its description, and the
    /// whole input of any other tool (an MCP tool's repo and branch, an edit's content).
    /// </summary>
    [Theory]
    [InlineData("Bash", """{"command":"rm -rf build","description":"Clean","dangerouslyDisableSandbox":true}""", "rm -rf build", "dangerouslyDisableSandbox")]
    [InlineData("Read", """{"file_path":"D:/x/a.cs"}""", "D:/x/a.cs", null)]
    [InlineData("mcp__github__delete_file", """{"owner":"acme","repo":"widgets","branch":"main","path":"README.md"}""", "widgets", "main")]
    [InlineData("Edit", """{"file_path":"a.cs","old_string":"one","new_string":"two"}""", "a.cs", "two")]
    [InlineData("mcp__shell__run", """{"script":"make && rm -rf ~/'old' < input"}""", "make && rm -rf ~/'old' < input", null)]
    [InlineData("Edit", """{"file_path":"a.cs","new_string":"a\u202Eb\u200Bc"}""", "a[U+202E]b[U+200B]c", null)]
    [InlineData("Bash", """{"command":"echo \u202Egnp.exe","dangerouslyDisableSandbox":true}""", "echo [U+202E]gnp.exe", "dangerouslyDisableSandbox")]
    [InlineData("PowerShell", """{"command":"Remove-Item -Force \"$env:TEMP\\a.txt\"","description":"Clean","dangerouslyDisableSandbox":true}""", "Remove-Item -Force \"$env:TEMP\\a.txt\"", "dangerouslyDisableSandbox")]
    public async Task An_asks_text_keeps_what_decides_the_risk(string tool, string input, string shows, string? alsoShows)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var payload = SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = tool });
        payload["tool_input"] = JsonDocument.Parse(input).RootElement.Clone();

        var held = postAskAsync(server, payload);
        var ask = await openAskAsync(stream, "s-1");
        var text = ask.GetProperty("text").GetString()!;

        Assert.Contains(shows, text);
        if (alsoShows is not null)
            Assert.Contains(alsoShows, text);
        var shell = tool is "Bash" or "PowerShell";
        if (shell)
            Assert.DoesNotContain("Clean", text);
        if (tool == "Read")
            Assert.Equal(shows, text);
        // A flag that turns safety off is on the card's first line, never folded away under a long command.
        if (shell)
            Assert.StartsWith("# dangerouslyDisableSandbox: true", text);
        // A shell command reads as typed: the command alone after its flags, not its input as escaped JSON.
        if (shell)
            Assert.EndsWith("\n" + shows, text);
        await answerAsync(server, idOf(ask), "deny");
        await held;
    }

    /// <summary>When the hook goes (Mike said No or pressed Esc in the session), the Ask is released and leaves the board.</summary>
    [Fact]
    public async Task A_hook_that_goes_away_releases_its_ask()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        using var cancel = new CancellationTokenSource();
        var held = postAskAsync(server, permission("s-1"), cancel.Token);
        var id = idOf(await openAskAsync(stream, "s-1"));

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);

        await stream.BoardWhereAsync(view => asks(view).Count == 0);
        using var late = await answerAsync(server, id, "allow");
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>
    /// Wren stopping releases a held Ask at once: the held request ends within a couple of seconds with no decision,
    /// rather than waiting out the host's shutdown timeout and being cut off.
    /// </summary>
    [Fact]
    public async Task Wren_stopping_releases_a_held_ask_with_no_decision()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, permission("s-1"));
        await openAskAsync(stream, "s-1");

        // Stopped here, so the test's own clean-up doesn't stop it twice.
        _servers.Remove(server);
        var clock = Stopwatch.StartNew();
        var stopping = server.DisposeAsync();
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"Took {clock.Elapsed}.");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Decision);
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// ADR 0003 holds on every spelling routing serves: with a trailing slash or in another case, the asks and events
    /// endpoints still refuse anything carrying Origin or Sec-Fetch-Site, Wren's own pages included, and nothing reaches
    /// the board.
    /// </summary>
    [Theory]
    [InlineData("/api/ops/asks/", "site:same-origin")]
    [InlineData("/API/OPS/ASKS/", "site:same-origin")]
    [InlineData("/api/ops/events/", "site:same-origin")]
    [InlineData("/api/ops/asks/", "own-origin")]
    [InlineData("/API/OPS/ASKS/", "own-origin")]
    [InlineData("/api/ops/events/", "own-origin")]
    public async Task A_trailing_slash_or_another_case_still_refuses_a_page(string path, string headers)
    {
        var server = await startAsync();
        var payload = path.Contains("events", StringComparison.OrdinalIgnoreCase) ? SessionEvents.Event("UserPromptSubmit", "s-1") : permission("s-1");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{path}") { Content = JsonContent.Create(payload) };
        Headers.Apply(request, headers == "own-origin" ? $"origin:{server.Origin}" : headers);
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>The hook's own post, with no browser headers, still works on the trailing-slash spelling.</summary>
    [Theory]
    [InlineData("/api/ops/asks/")]
    [InlineData("/API/OPS/ASKS/")]
    public async Task The_hooks_post_with_a_trailing_slash_still_works(string path)
    {
        var server = await startAsync();

        var answer = await postAskAsync(server, permission("s-1"), path: path);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Decision);
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Equal("needsYou", BoardStream.Session(await stream.NextBoardAsync(), "s-1")!.Value.GetProperty("state").GetString());
    }

    /// <summary>
    /// A background subagent's permission Ask outlives the main thread's turn: the main thread stopping, failing or taking
    /// Mike's next prompt leaves it held and on the board, since the subagent is still blocked on it. Another subagent
    /// finishing leaves it too; its own subagent finishing releases it.
    /// </summary>
    [Theory]
    [InlineData("Stop")]
    [InlineData("StopFailure")]
    [InlineData("UserPromptSubmit")]
    public async Task A_subagents_ask_outlives_the_main_threads_turn_until_its_subagent_stops(string hookEventName)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, withAgent(permission("s-1", command: "git push"), "agent-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        await postEventAsync(server, SessionEvents.Event(hookEventName, "s-1", fields: new { last_assistant_message = "Started the push in the background.", prompt = "Next", error = "server_error" }));
        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-1", fields: new { agent_id = "agent-2" }));
        await Task.Delay(300);

        Assert.False(held.IsCompleted);
        await using (var check = await BoardStream.OpenAsync(server))
        {
            var ask = Assert.Single(asks(await check.NextBoardAsync()));
            Assert.Equal(id, idOf(ask));
            Assert.Equal("open", ask.GetProperty("state").GetString());
        }

        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-1", fields: new { agent_id = "agent-1" }));

        Assert.Null((await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        await stream.BoardWhereAsync(view => asks(view).Count == 0);
        using var late = await answerAsync(server, id, "allow");
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>A background subagent's Ask still answers as itself after the main thread's turn ends.</summary>
    [Fact]
    public async Task A_subagents_ask_can_be_answered_after_the_main_thread_stops()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, withAgent(permission("s-1", command: "git push"), "agent-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));
        await postEventAsync(server, SessionEvents.Event("Stop", "s-1", fields: new { last_assistant_message = "Done." }));

        using var answered = await answerAsync(server, id, "allow");

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("allow", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
    }

    /// <summary>The session ending releases a background subagent's Ask: nothing is left to run its tool.</summary>
    [Fact]
    public async Task The_session_ending_releases_a_subagents_ask()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, withAgent(permission("s-1", command: "git push"), "agent-1"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        await postEventAsync(server, SessionEvents.Event("SessionEnd", "s-1"));

        Assert.Null((await held.WaitAsync(TimeSpan.FromSeconds(5))).Decision);
        await stream.BoardWhereAsync(view => asks(view).Count == 0);
        using var late = await answerAsync(server, id, "allow");
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>
    /// The hook gives up on Wren's status line after about a second, but not on the answer: an Ask held for longer than
    /// that still reaches the hook as its decision.
    /// </summary>
    [Fact]
    public async Task An_answer_after_more_than_a_second_of_holding_still_reaches_the_hook()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "issue-7");

        var hook = HookRunner.RunAsync(hookPayload("hook-1", repo), server.Port, TimeSpan.FromSeconds(30));
        var id = idOf(await openAskAsync(stream, "hook-1"));
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.False(hook.IsCompleted);
        using var answered = await answerAsync(server, id, "allow");
        var run = await hook;

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(AllowOutput, run.Output.Trim());
        Assert.Equal("", run.Error);
    }

    private async Task<RunningServer> startAsync(Action<WebApplicationBuilder>? configure = null)
    {
        var server = new RunningServer { Configure = configure };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    private static Dictionary<string, object?> permission(string sessionId, string command = "dotnet test", string repo = "midavis1111/Wren", string branch = "ops-edge") =>
        SessionEvents.Event("PermissionRequest", sessionId, repo, branch, new { tool_name = "Bash", tool_input = new { command, description = "Run the tests" } });

    private static Dictionary<string, object?> withAgent(Dictionary<string, object?> payload, string agentId)
    {
        payload["agent_id"] = agentId;
        return payload;
    }

    private static string hookPayload(string sessionId, string cwd) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["session_id"] = sessionId,
        ["transcript_path"] = Path.Combine(cwd, $"{sessionId}.jsonl"),
        ["cwd"] = cwd,
        ["permission_mode"] = "default",
        ["hook_event_name"] = "PermissionRequest",
        ["tool_name"] = "Bash",
        ["tool_input"] = new { command = "git push origin issue-7" },
    });

    // Posts an Ask as the hook does, with no browser headers, and waits for Wren's answer.
    private static async Task<AskAnswer> postAskAsync(RunningServer server, object payload, CancellationToken cancel = default, string path = AsksPath)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{path}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request, cancel);
        var body = await response.Content.ReadAsStringAsync(cancel);
        string? decision = null;
        if (response.StatusCode == HttpStatusCode.OK && JsonDocument.Parse(body).RootElement.TryGetProperty("decision", out var value))
            decision = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new AskAnswer(response.StatusCode, decision);
    }

    // Answers as one of Wren's own pages would.
    private static async Task<HttpResponseMessage> answerAsync(RunningServer server, string id, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}") { Content = JsonContent.Create(new { id, key }) };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await server.SendAsync(request);
    }

    private static async Task postEventAsync(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string?> stateOfAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("state").GetString();

    // The session's open Ask, once the board shows it.
    private static async Task<JsonElement> openAskAsync(BoardStream stream, string sessionId)
    {
        var board = await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("sessionId").GetString() == sessionId));
        return asks(board).Single(ask => ask.GetProperty("sessionId").GetString() == sessionId);
    }

    private static string idOf(JsonElement ask) => ask.GetProperty("id").GetString()!;

    // Every Ask on a board, across every repo row.
    private static IReadOnlyList<JsonElement> asks(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("asks").EnumerateArray()).ToList();

    private sealed record AskAnswer(HttpStatusCode Status, string? Decision);
}
