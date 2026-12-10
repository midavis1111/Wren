using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// What each session shows: Needs you and its request, last message, last prompt, issue, task list, subagent
/// count, and the failure pop-up. Events posted the way the hook posts them, the board read the way a page reads it.
/// </summary>
public sealed class SessionDetailTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly RunningServer _server;

    public SessionDetailTests()
    {
        _server = new RunningServer { Configure = builder => builder.Services.AddSingleton<TimeProvider>(_clock) };
    }

    /// <inheritdoc />
    public Task InitializeAsync() => _server.InitializeAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => _server.DisposeAsync();

    /// <summary>A permission request moves the session to Needs you, showing the tool and the command.</summary>
    [Fact]
    public async Task A_permission_request_shows_needs_you_with_the_tool_and_command()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Ship it" }));
        _clock.Advance(TimeSpan.FromMinutes(3));
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "git push origin ops-sessions", description = "Push" } }));

        var session = await onlySessionAsync();

        Assert.Equal("needsYou", session.GetProperty("state").GetString());
        Assert.Equal(Start.AddMinutes(3), session.GetProperty("stateSince").GetDateTimeOffset());
        Assert.Equal("Bash", session.GetProperty("request").GetProperty("tool").GetString());
        Assert.Equal("git push origin ops-sessions", session.GetProperty("request").GetProperty("detail").GetString());
    }

    /// <summary>A file tool's request shows the file it wants to change.</summary>
    [Fact]
    public async Task A_file_tool_request_shows_the_file()
    {
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Write", tool_input = new { file_path = @"D:\x\a.cs", content = "..." } }));

        var request = (await onlySessionAsync()).GetProperty("request");

        Assert.Equal("Write", request.GetProperty("tool").GetString());
        Assert.Equal(@"D:\x\a.cs", request.GetProperty("detail").GetString());
    }

    /// <summary>The permission-prompt notification alone also means Needs you, with its text as the request.</summary>
    [Fact]
    public async Task A_permission_prompt_notification_shows_needs_you()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("Notification", "s1", fields: new { notification_type = "permission_prompt", message = "Claude needs your permission to use Bash" }));

        var session = await onlySessionAsync();

        Assert.Equal("needsYou", session.GetProperty("state").GetString());
        Assert.Equal("Claude needs your permission to use Bash", session.GetProperty("request").GetProperty("detail").GetString());
    }

    /// <summary>The notification after a request doesn't lose the request's tool and command.</summary>
    [Fact]
    public async Task The_notification_after_a_request_keeps_its_tool_and_command()
    {
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "rm -rf build" } }));
        await post(SessionEvents.Event("Notification", "s1", fields: new { notification_type = "permission_prompt", message = "Claude needs your permission to use Bash" }));

        var request = (await onlySessionAsync()).GetProperty("request");

        Assert.Equal("Bash", request.GetProperty("tool").GetString());
        Assert.Equal("rm -rf build", request.GetProperty("detail").GetString());
    }

    /// <summary>Other notifications (idle, say) change nothing and put no session on the board.</summary>
    [Fact]
    public async Task Other_notifications_change_nothing()
    {
        await post(SessionEvents.Event("Notification", "s1", fields: new { notification_type = "idle_prompt", message = "Claude is waiting" }));

        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>A new prompt after Needs you moves it back to Working and clears the request.</summary>
    [Fact]
    public async Task A_new_prompt_after_needs_you_moves_back_to_working()
    {
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }));
        await post(SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "No, do this instead" }));

        var session = await onlySessionAsync();

        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("request").ValueKind);
    }

    /// <summary>A tool running after Needs you means the prompt was answered: back to Working.</summary>
    [Fact]
    public async Task A_tool_running_after_needs_you_moves_back_to_working()
    {
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }));
        await post(SessionEvents.Event("PostToolUse", "s1", fields: new { tool_name = "mcp__ccd_turn__update_plan", tool_input = new { advance = true } }));

        Assert.Equal("working", (await onlySessionAsync()).GetProperty("state").GetString());
    }

    /// <summary>A finished turn shows what Claude last said; a prompt shows what Mike asked.</summary>
    [Fact]
    public async Task The_last_message_and_last_prompt_show_on_the_session()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "  Implement issue 13  " }));
        await post(SessionEvents.Event("Stop", "s1", fields: new { last_assistant_message = "Done: #13 is built and committed." }));

        var session = await onlySessionAsync();

        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("Implement issue 13", session.GetProperty("lastPrompt").GetString());
        Assert.Equal("Done: #13 is built and committed.", session.GetProperty("lastMessage").GetString());
    }

    /// <summary>Long text is kept to a limit, marked as cut; pages cut it shorter and keep the rest on hover.</summary>
    [Fact]
    public async Task Long_text_is_cut_to_a_limit()
    {
        var prompt = new string('a', SessionBoard.TextLimit + 500);
        await post(SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt }));

        var kept = (await onlySessionAsync()).GetProperty("lastPrompt").GetString()!;

        Assert.Equal(SessionBoard.TextLimit + 1, kept.Length);
        Assert.EndsWith("…", kept);
    }

    /// <summary>A branch carrying an issue number shows it; one without shows none.</summary>
    [Theory]
    [InlineData("issue-13", 13)]
    [InlineData("13-session-detail", 13)]
    [InlineData("feat/13", 13)]
    [InlineData("spec-10/ops", 10)]
    [InlineData("ops-sessions", null)]
    [InlineData("v2fix", null)]
    [InlineData("", null)]
    public async Task The_issue_comes_from_the_branch_name(string branch, int? issue)
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1", branch: branch));

        var shown = (await onlySessionAsync()).GetProperty("issue");

        if (issue is null)
            Assert.Equal(JsonValueKind.Null, shown.ValueKind);
        else
            Assert.Equal(issue, shown.GetInt32());
    }

    /// <summary>A task-list call with a whole list shows it.</summary>
    [Fact]
    public async Task A_whole_task_list_shows_on_the_session()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(planCall(new { items = new[] { step("Read the code", "completed"), step("Write tests", "in_progress"), step("Build it", "pending") } }));

        Assert.Equal(["completed:Read the code", "in_progress:Write tests", "pending:Build it"], await tasksAsync());
    }

    /// <summary>Advance completes the current step and starts the next.</summary>
    [Fact]
    public async Task Advance_completes_the_current_step_and_starts_the_next()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(planCall(new { items = new[] { step("One", "in_progress"), step("Two", "pending"), step("Three", "pending") } }));
        await post(planCall(new { advance = true }));

        Assert.Equal(["completed:One", "in_progress:Two", "pending:Three"], await tasksAsync());
    }

    /// <summary>Done and start move the steps they name (1-based), and only one step is in progress.</summary>
    [Fact]
    public async Task Done_and_start_move_the_steps_they_name()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(planCall(new { items = new[] { step("One", "completed"), step("Two", "in_progress"), step("Three", "pending"), step("Four", "pending") } }));
        await post(planCall(new { done = new[] { 2 }, start = 4 }));

        Assert.Equal(["completed:One", "completed:Two", "pending:Three", "in_progress:Four"], await tasksAsync());
    }

    /// <summary>A new whole list replaces the old one.</summary>
    [Fact]
    public async Task A_new_whole_list_replaces_the_old_one()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(planCall(new { items = new[] { step("Old", "in_progress") } }));
        await post(planCall(new { items = new[] { step("New one", "in_progress"), step("New two", "pending") }, scope = "continuation" }));

        Assert.Equal(["in_progress:New one", "pending:New two"], await tasksAsync());
    }

    /// <summary>A subagent's own task-list calls don't touch the session's list.</summary>
    [Fact]
    public async Task A_subagents_task_list_is_ignored()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(planCall(new { items = new[] { step("Mine", "in_progress") } }));
        var fromSubagent = planCall(new { items = new[] { step("Theirs", "in_progress") } });
        fromSubagent["agent_id"] = "agent-1";
        await post(fromSubagent);

        Assert.Equal(["in_progress:Mine"], await tasksAsync());
    }

    /// <summary>The CLI's TodoWrite carries the whole list each time.</summary>
    [Fact]
    public async Task Todo_write_shows_its_list()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("PostToolUse", "s1", fields: new
        {
            tool_name = "TodoWrite",
            tool_input = new { todos = new[] { new { content = "A", status = "completed", activeForm = "Doing A" }, new { content = "B", status = "in_progress", activeForm = "Doing B" } } },
        }));

        Assert.Equal(["completed:A", "in_progress:B"], await tasksAsync());
    }

    /// <summary>A session with no task list has none, not an empty one.</summary>
    [Fact]
    public async Task A_session_without_a_task_list_has_none()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));

        Assert.Equal(JsonValueKind.Null, (await onlySessionAsync()).GetProperty("tasks").ValueKind);
    }

    /// <summary>Subagents starting and stopping raise and lower the count, never below zero.</summary>
    [Fact]
    public async Task Subagents_raise_and_lower_the_count_never_below_zero()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("SubagentStart", "s1", fields: new { agent_id = "a1", agent_type = "Explore" }));
        await post(SessionEvents.Event("SubagentStart", "s1", fields: new { agent_id = "a2", agent_type = "Explore" }));
        Assert.Equal(2, (await onlySessionAsync()).GetProperty("subagents").GetInt32());

        await post(SessionEvents.Event("SubagentStop", "s1", fields: new { agent_id = "a1", agent_type = "Explore" }));
        Assert.Equal(1, (await onlySessionAsync()).GetProperty("subagents").GetInt32());

        await post(SessionEvents.Event("SubagentStop", "s1", fields: new { agent_id = "a2", agent_type = "Explore" }));
        await post(SessionEvents.Event("SubagentStop", "s1", fields: new { agent_id = "a3", agent_type = "Explore" }));
        Assert.Equal(0, (await onlySessionAsync()).GetProperty("subagents").GetInt32());
    }

    /// <summary>
    /// What a session is doing now (#48): PreToolUse sets the tool and its target (a command's first line, a file
    /// relative to the session's folder), and the tool finishing clears it, so the session reads Thinking between tools.
    /// </summary>
    [Fact]
    public async Task A_tool_starting_shows_what_the_session_is_doing_until_it_finishes()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        Assert.Equal(JsonValueKind.Null, (await onlySessionAsync()).GetProperty("doing").ValueKind);
        Assert.False((await onlySessionAsync()).GetProperty("doingKnown").GetBoolean());

        _clock.Advance(TimeSpan.FromMinutes(1));
        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test\necho done", description = "Test" } }));
        var doing = (await onlySessionAsync()).GetProperty("doing");
        Assert.Equal("Bash", doing.GetProperty("tool").GetString());
        Assert.Equal("dotnet test", doing.GetProperty("target").GetString());
        Assert.Equal(Start.AddMinutes(1), doing.GetProperty("since").GetDateTimeOffset());
        Assert.True((await onlySessionAsync()).GetProperty("doingKnown").GetBoolean());

        await post(SessionEvents.Event("PostToolUse", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } }));
        Assert.Equal(JsonValueKind.Null, (await onlySessionAsync()).GetProperty("doing").ValueKind);
        Assert.True((await onlySessionAsync()).GetProperty("doingKnown").GetBoolean());
    }

    /// <summary>A file tool's target is its file, relative to the session's folder; a long command is cut to 60 characters.</summary>
    [Fact]
    public async Task A_file_tools_target_is_relative_to_the_folder_and_a_long_command_is_cut()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Edit", tool_input = new { file_path = @"D:\Development\Repos\x\Reports\LowStockReport.cs", old_string = "a", new_string = "b" } }));
        Assert.Equal("Reports/LowStockReport.cs", (await onlySessionAsync()).GetProperty("doing").GetProperty("target").GetString());

        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Read", tool_input = new { file_path = @"C:\elsewhere\GiftCard.cs" } }));
        Assert.Equal("GiftCard.cs", (await onlySessionAsync()).GetProperty("doing").GetProperty("target").GetString());

        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Bash", tool_input = new { command = new string('x', 80) } }));
        Assert.Equal(new string('x', 59) + "…", (await onlySessionAsync()).GetProperty("doing").GetProperty("target").GetString());

        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Grep", tool_input = new { pattern = "secret" } }));
        Assert.Equal(JsonValueKind.Null, (await onlySessionAsync()).GetProperty("doing").GetProperty("target").ValueKind);
    }

    /// <summary>A subagent's tools don't change what the session itself is doing; its turn ending clears it.</summary>
    [Fact]
    public async Task A_subagents_tool_leaves_the_sessions_doing_alone_and_the_turn_ending_clears_it()
    {
        // A tool never puts a session on the board (#60): its prompt does.
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Task", tool_input = new { prompt = "Look around" } }));
        var fromSubagent = SessionEvents.Event("PreToolUse", "s1", fields: new { tool_name = "Read", tool_input = new { file_path = @"D:\Development\Repos\x\a.cs" } });
        fromSubagent["agent_id"] = "agent-1";
        await post(fromSubagent);
        Assert.Equal("Task", (await onlySessionAsync()).GetProperty("doing").GetProperty("tool").GetString());

        await post(SessionEvents.Stop("s1", "midavis1111/Wren", "ops-sessions"));
        Assert.Equal(JsonValueKind.Null, (await onlySessionAsync()).GetProperty("doing").ValueKind);
    }

    /// <summary>A turn dying on an API error raises a pop-up naming the repo and session, in every open page.</summary>
    [Fact]
    public async Task A_failed_turn_raises_a_failure_in_every_page()
    {
        await using var first = await BoardStream.OpenAsync(_server);
        await using var second = await BoardStream.OpenAsync(_server);
        await first.NextBoardAsync();
        await second.NextBoardAsync();

        await post(failure("s1", "rate_limit", "API Error: Rate limit reached"));

        foreach (var board in new[] { await first.NextBoardAsync(), await second.NextBoardAsync() })
        {
            var raised = Assert.Single(board.GetProperty("failures").EnumerateArray());
            Assert.Equal("s1", raised.GetProperty("sessionId").GetString());
            Assert.Equal("midavis1111/Wren", raised.GetProperty("repo").GetString());
            Assert.Equal("ops-sessions", raised.GetProperty("branch").GetString());
            Assert.Equal("rate_limit", raised.GetProperty("error").GetString());
            Assert.Equal("API Error: Rate limit reached", raised.GetProperty("message").GetString());
        }
    }

    /// <summary>A second failure from the same session replaces the first; another session's stacks beside it.</summary>
    [Fact]
    public async Task A_newer_failure_from_the_same_session_replaces_the_older()
    {
        await post(failure("s1", "rate_limit", "first"));
        await post(failure("s1", "server_error", "second"));
        await post(failure("s2", "unknown", "other session"));

        await using var stream = await BoardStream.OpenAsync(_server);
        var failures = (await stream.NextBoardAsync()).GetProperty("failures").EnumerateArray().ToList();

        Assert.Equal(["s1:second", "s2:other session"], failures.Select(f => $"{f.GetProperty("sessionId").GetString()}:{f.GetProperty("message").GetString()}"));
    }

    /// <summary>Dismissing a failure in one page removes it from every page.</summary>
    [Fact]
    public async Task Dismissing_a_failure_removes_it_everywhere()
    {
        await post(failure("s1", "rate_limit", "boom"));
        await using var first = await BoardStream.OpenAsync(_server);
        await using var second = await BoardStream.OpenAsync(_server);
        await first.NextBoardAsync();
        await second.NextBoardAsync();

        using var dismissed = await dismissAsync("s1");

        Assert.Equal(HttpStatusCode.NoContent, dismissed.StatusCode);
        Assert.Equal(0, (await first.NextBoardAsync()).GetProperty("failures").GetArrayLength());
        Assert.Equal(0, (await second.NextBoardAsync()).GetProperty("failures").GetArrayLength());
    }

    /// <summary>Dismissing is a data API: other websites can't dismiss Mike's pop-ups.</summary>
    [Theory]
    [MemberData(nameof(SameOriginGuardTests.ForeignHeaders), MemberType = typeof(SameOriginGuardTests))]
    public async Task Dismissing_is_refused_to_other_websites(string headers)
    {
        await post(failure("s1", "rate_limit", "boom"));

        using var response = await dismissAsync("s1", request => Headers.Apply(request, headers));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Equal(1, (await stream.NextBoardAsync()).GetProperty("failures").GetArrayLength());
    }

    /// <summary>Prompt, finished-turn and permission events never raise a pop-up.</summary>
    [Fact]
    public async Task Only_a_failed_turn_raises_a_failure()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(SessionEvents.Event("Stop", "s1", fields: new { last_assistant_message = "Done" }));
        await post(SessionEvents.Event("PermissionRequest", "s1", fields: new { tool_name = "Bash", tool_input = new { command = "ls" } }));
        await post(SessionEvents.Event("SessionEnd", "s1", fields: new { reason = "other" }));

        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Equal(0, (await stream.NextBoardAsync()).GetProperty("failures").GetArrayLength());
    }

    /// <summary>The failed session itself shows Your turn with the error as its last message.</summary>
    [Fact]
    public async Task A_failed_session_shows_your_turn_with_the_error()
    {
        await post(SessionEvents.Event("UserPromptSubmit", "s1"));
        await post(failure("s1", "server_error", "API Error: 500"));

        var session = await onlySessionAsync();

        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("API Error: 500", session.GetProperty("lastMessage").GetString());
    }

    private async Task post(object payload)
    {
        using var response = await SessionEvents.PostAsync(_server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<JsonElement> onlySessionAsync()
    {
        await using var stream = await BoardStream.OpenAsync(_server);
        return Assert.Single(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    private async Task<IEnumerable<string>> tasksAsync() =>
        (await onlySessionAsync()).GetProperty("tasks").EnumerateArray()
            .Select(task => $"{task.GetProperty("status").GetString()}:{task.GetProperty("content").GetString()}")
            .ToList();

    private static Dictionary<string, object?> planCall(object input) =>
        SessionEvents.Event("PostToolUse", "s1", fields: new { tool_name = "mcp__ccd_turn__update_plan", mcp_server = "ccd_turn", tool_input = input, tool_response = "ok" });

    private static object step(string content, string status) => new { content, status };

    private static Dictionary<string, object?> failure(string sessionId, string error, string message) =>
        SessionEvents.Event("StopFailure", sessionId, fields: new { error, last_assistant_message = message });

    private async Task<HttpResponseMessage> dismissAsync(string sessionId, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}/api/ops/failures/dismiss")
        {
            Content = JsonContent.Create(new { sessionId }),
        };
        // Wren's own page by default; a test can send another website's headers instead.
        if (configure is null)
        {
            request.Headers.Add("Origin", _server.Origin);
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
        }
        else
            configure(request);
        return await _server.SendAsync(request);
    }
}
