using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Quiet turns (#50): a turn Mike didn't start (a child session's report, another session's message, a subagent handing
/// back, a scheduled run) leaves the board as it was, unless it asks for a permission. Told apart by the prompt's opening
/// once its leading system-reminder blocks are set aside. Driven from outside, as the hook and a page do.
/// </summary>
public sealed class QuietTurnTests : IAsyncLifetime
{
    private const string AsksPath = "/api/ops/asks";
    private const string AnswerPath = "/api/ops/asks/answer";

    // What the desktop app puts in front of most prompts, Mike's own included.
    private const string Reminders = "<system-reminder>\nThe session \"Blank session 4\" you started has an update.\n</system-reminder>\n"
        + "  <system-reminder>\nAs you answer, you can use this context.\n</system-reminder>\n\n";

    // A child session's report, as the desktop app starts the coordinator's turn with it.
    private const string ChildReport = Reminders + "<side-sessions-event>\nThe session \"Fix the walk\" ended a turn.\n</side-sessions-event>";

    private static readonly DateTimeOffset Start = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly List<RunningServer> _servers = [];

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
    }

    /// <summary>The prompts the desktop app starts a turn with, each behind its system reminders.</summary>
    public static TheoryData<string> QuietPrompts => new()
    {
        ChildReport,
        Reminders + "Another Claude session sent a message:\n<cross-session-message from=\"local_1\">\nDone.\n</cross-session-message>",
        Reminders + "<agent-message from=\"agent-7\">\nHere is what I found.\n</agent-message>",
        // #53: a peer message with no preamble, the shape most of them come in, and a background task finishing.
        "<cross-session-message from=\"local_15c3a741\" from-name=\"⏸ HOLD - T0 Foundations tokens spec\">\nDONE | no branch\n</cross-session-message>",
        Reminders + "<cross-session-message from=\"local_1\">\nDone.\n</cross-session-message>",
        "<task-notification>\n<task-id>b6tl366m3</task-id>\n<status>completed</status>\n</task-notification>",
    };

    /// <summary>
    /// Tests 1-3: a child's report, another session's message or a subagent handing back, then a tool and a Stop, leave a
    /// Your turn session's state, time in state, last prompt and last message as they were.
    /// </summary>
    [Theory]
    [MemberData(nameof(QuietPrompts))]
    public async Task A_quiet_turn_leaves_a_your_turn_session_as_it_was(string quietPrompt)
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        _clock.Advance(TimeSpan.FromMinutes(5));

        await postEventAsync(server, prompt("s-1", quietPrompt));
        await postEventAsync(server, tool("PreToolUse", "s-1"));
        await postEventAsync(server, tool("PostToolUse", "s-1"));
        await postEventAsync(server, stop("s-1", "The child finished."));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
        Assert.Equal("Implement issue 50", session.GetProperty("lastPrompt").GetString());
        Assert.Equal("Built it.", session.GetProperty("lastMessage").GetString());
    }

    /// <summary>Test 4: a scheduled run's prompt for a session the board doesn't know leaves it off, and so does its Stop.</summary>
    [Fact]
    public async Task A_scheduled_run_stays_off_the_board()
    {
        var server = await startAsync();

        await postEventAsync(server, prompt("s-9", Reminders + "<scheduled-task name=\"release-board-pool-check\" file=\"x.md\">\nCheck the pool.\n</scheduled-task>"));
        await postEventAsync(server, tool("PreToolUse", "s-9"));
        await postEventAsync(server, stop("s-9", "Pool is fine."));

        Assert.Empty(BoardStream.Sessions(await currentBoardAsync(server)));
    }

    /// <summary>A scheduled run that ends stays off the board: it isn't brought on as Ended.</summary>
    [Fact]
    public async Task A_scheduled_run_ending_stays_off_the_board()
    {
        var server = await startAsync();

        await postEventAsync(server, prompt("s-9", "<scheduled-task name=\"release-board-pool-check\" file=\"x.md\">\nCheck the pool.\n</scheduled-task>"));
        await postEventAsync(server, stop("s-9", "Pool is fine."));
        await postEventAsync(server, SessionEvents.Event("SessionEnd", "s-9", fields: new { reason = "other" }));

        Assert.Empty(BoardStream.Sessions(await currentBoardAsync(server)));
    }

    /// <summary>
    /// A scheduled run starts as a new session, so its SessionStart puts it on the board waiting for its first prompt.
    /// That prompt opening a quiet turn takes it off again, and an auto-compact, its Stop or its end don't bring it back.
    /// </summary>
    [Fact]
    public async Task A_scheduled_run_started_as_a_new_session_leaves_the_board()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("SessionStart", "s-9", fields: new { source = "startup" }));
        Assert.NotNull(BoardStream.Session(await currentBoardAsync(server), "s-9"));

        await postEventAsync(server, prompt("s-9", Reminders + "<scheduled-task name=\"release-board-pool-check\" file=\"x.md\">\nCheck the pool.\n</scheduled-task>"));
        Assert.Empty(BoardStream.Sessions(await currentBoardAsync(server)));

        await postEventAsync(server, SessionEvents.Event("SessionStart", "s-9", fields: new { source = "compact" }));
        await postEventAsync(server, tool("PreToolUse", "s-9"));
        await postEventAsync(server, stop("s-9", "Pool is fine."));
        await postEventAsync(server, SessionEvents.Event("SessionEnd", "s-9", fields: new { reason = "other" }));

        Assert.Empty(BoardStream.Sessions(await currentBoardAsync(server)));
    }

    /// <summary>A session Mike has already worked in stays on the board through a quiet turn: only a card a SessionStart alone put there goes.</summary>
    [Fact]
    public async Task A_session_with_mikes_turn_stays_when_a_quiet_turn_comes()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("SessionStart", "s-1", fields: new { source = "startup" }));
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));

        await postEventAsync(server, prompt("s-1", ChildReport));

        Assert.Equal("yourTurn", (await sessionAsync(server, "s-1")).GetProperty("state").GetString());
    }

    /// <summary>A subagent from Mike's own turn that finishes during a quiet turn still leaves the card's count, and nothing else changes.</summary>
    [Fact]
    public async Task Mikes_subagent_finishing_in_a_quiet_turn_leaves_the_count()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, SessionEvents.Event("SubagentStart", "s-1", fields: new { agent_id = "agent-1" }));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-1", fields: new { agent_id = "agent-1" }));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal(0, session.GetProperty("subagents").GetInt32());
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("Built it.", session.GetProperty("lastMessage").GetString());
    }

    /// <summary>
    /// Story 12: a subagent the quiet turn starts never shows in the count, even when it finishes after Mike's next prompt,
    /// so it doesn't take one off the count for a subagent of his.
    /// </summary>
    [Fact]
    public async Task A_quiet_turns_own_subagent_never_changes_the_count()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));
        await postEventAsync(server, SessionEvents.Event("SubagentStart", "s-1", fields: new { agent_id = "agent-2" }));
        await postEventAsync(server, stop("s-1", "Started a check."));
        Assert.Equal(0, (await sessionAsync(server, "s-1")).GetProperty("subagents").GetInt32());

        await postEventAsync(server, prompt("s-1", "Now commit it"));
        await postEventAsync(server, SessionEvents.Event("SubagentStart", "s-1", fields: new { agent_id = "agent-3" }));
        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-1", fields: new { agent_id = "agent-2" }));

        Assert.Equal(1, (await sessionAsync(server, "s-1")).GetProperty("subagents").GetInt32());
    }

    /// <summary>A permission Ask from a subagent of Mike's turn is still settled by that subagent's tool running during a quiet turn.</summary>
    [Fact]
    public async Task Mikes_subagents_permission_ask_is_settled_during_a_quiet_turn()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        var request = SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" }, agent_id = "agent-1" });
        var held = postRawAsync(server, request);
        await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("state").GetString() == "open"));
        await postEventAsync(server, stop("s-1", "Waiting on the subagent."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" }, agent_id = "agent-1" }));

        await held.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(asks(await currentBoardAsync(server)));
    }

    /// <summary>Story 17: a session on the board that ends during a quiet turn shows as ended.</summary>
    [Fact]
    public async Task A_known_session_ending_in_a_quiet_turn_shows_ended()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, prompt("s-1", ChildReport));

        await postEventAsync(server, SessionEvents.Event("SessionEnd", "s-1", fields: new { reason = "other" }));

        Assert.Equal("ended", (await sessionAsync(server, "s-1")).GetProperty("state").GetString());
    }

    /// <summary>A prompt that is nothing but reminders keeps the card's last prompt.</summary>
    [Fact]
    public async Task A_prompt_of_only_reminders_keeps_the_last_prompt()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));

        await postEventAsync(server, prompt("s-1", Reminders));

        Assert.Equal("Implement issue 50", (await sessionAsync(server, "s-1")).GetProperty("lastPrompt").GetString());
    }

    /// <summary>Story 18: a scheduled run that asks for a permission shows with Needs you.</summary>
    [Fact]
    public async Task A_scheduled_run_asking_for_a_permission_shows_needs_you()
    {
        var server = await startAsync();

        await postEventAsync(server, prompt("s-9", "<scheduled-task name=\"release-board-pool-check\" file=\"x.md\">\nCheck the pool.\n</scheduled-task>"));
        await postEventAsync(server, SessionEvents.Event("PermissionRequest", "s-9", fields: new { tool_name = "Bash", tool_input = new { command = "git push" } }));

        var session = await sessionAsync(server, "s-9");
        Assert.Equal("needsYou", session.GetProperty("state").GetString());
        Assert.Equal("git push", session.GetProperty("request").GetProperty("detail").GetString());
    }

    /// <summary>
    /// #60: a session Mike only clicked sends tools on its own thread with no turn running. Neither they, nor subagents,
    /// nor a compact put a session the board doesn't know on it.
    /// </summary>
    [Fact]
    public async Task Tools_subagents_and_a_compact_never_add_a_session()
    {
        var server = await startAsync();

        await postEventAsync(server, tool("PreToolUse", "s-7"));
        await postEventAsync(server, tool("PostToolUse", "s-7"));
        await postEventAsync(server, tool("PostToolUseFailure", "s-7"));
        await postEventAsync(server, SessionEvents.Event("SubagentStart", "s-7", fields: new { agent_id = "a-1", agent_type = "Explore" }));
        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-7", fields: new { agent_id = "a-1", agent_type = "Explore" }));
        await postEventAsync(server, SessionEvents.Event("SessionStart", "s-7", fields: new { source = "compact" }));

        Assert.Empty(BoardStream.Sessions(await currentBoardAsync(server)));
    }

    /// <summary>#60: a session the board doesn't know still comes on when it asks Mike something: a permission or a question.</summary>
    [Theory]
    [InlineData("Bash")]
    [InlineData("AskUserQuestion")]
    public async Task An_unknown_session_asking_shows_needs_you(string toolName)
    {
        var server = await startAsync();
        await postEventAsync(server, tool("PreToolUse", "s-7"));

        await postEventAsync(server, SessionEvents.Event("PermissionRequest", "s-7", fields: new { tool_name = toolName, tool_input = new { command = "git push" } }));

        Assert.Equal("needsYou", (await sessionAsync(server, "s-7")).GetProperty("state").GetString());
    }

    /// <summary>#60: a session the board knows still shows what it runs, and a tool with no prompt leaves its state as it was.</summary>
    [Fact]
    public async Task A_known_sessions_tool_with_no_prompt_keeps_its_state()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 60"));
        await postEventAsync(server, stop("s-1", "Built it."));
        _clock.Advance(TimeSpan.FromMinutes(5));

        await postEventAsync(server, tool("PreToolUse", "s-1"));
        await postEventAsync(server, tool("PostToolUse", "s-1"));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>Test 5: Mike's prompt behind the same reminders shows Working, then Your turn, and its last prompt has no reminder in it.</summary>
    [Fact]
    public async Task A_typed_prompt_behind_reminders_shows_as_usual_without_them()
    {
        var server = await startAsync();

        await postEventAsync(server, prompt("s-1", Reminders + "Implement issue 50\nthen run the tests"));
        var working = await sessionAsync(server, "s-1");
        await postEventAsync(server, stop("s-1", "Built it."));
        var done = await sessionAsync(server, "s-1");

        Assert.Equal("working", working.GetProperty("state").GetString());
        Assert.Equal("Implement issue 50\nthen run the tests", working.GetProperty("lastPrompt").GetString());
        Assert.Equal("yourTurn", done.GetProperty("state").GetString());
        Assert.Equal("Built it.", done.GetProperty("lastMessage").GetString());
    }

    /// <summary>Test 6: Mike quoting a marker partway through his prompt still shows his turn.</summary>
    [Theory]
    [InlineData("Why did <side-sessions-event> wake the coordinator?")]
    [InlineData("Look at this: <scheduled-task name=\"x\">")]
    [InlineData("Another Claude session sent a message: is that why it woke?")]
    [InlineData("Why does <cross-session-message from=\"x\"> show as a title?")]
    [InlineData("Is <task-notification> a quiet turn?")]
    public async Task A_typed_prompt_quoting_a_marker_partway_shows_working(string typed)
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));

        await postEventAsync(server, prompt("s-1", Reminders + typed));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal(typed, session.GetProperty("lastPrompt").GetString());
    }

    /// <summary>Test 7: a quiet turn's Stop ending on a question, on the asks endpoint, holds no Ask and answers at once with no reply.</summary>
    [Fact]
    public async Task A_quiet_turns_question_is_not_held()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        var answer = await postStopAsync(server, stop("s-1", "The child is done. Shall I commit it?")).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Reply);
        var board = await currentBoardAsync(server);
        Assert.Empty(asks(board));
        Assert.Equal("Built it.", BoardStream.Session(board, "s-1")!.Value.GetProperty("lastMessage").GetString());
    }

    /// <summary>Test 8: a quiet turn's PreToolUse doesn't set Doing now.</summary>
    [Fact]
    public async Task A_quiet_turns_tool_does_not_set_doing_now()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        await postEventAsync(server, tool("PreToolUse", "s-1"));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal(JsonValueKind.Null, session.GetProperty("doing").ValueKind);
        Assert.False(session.GetProperty("doingKnown").GetBoolean());
    }

    /// <summary>
    /// Test 9: a quiet turn's PermissionRequest shows Needs you with its Ask; once it is answered the rest of the turn counts
    /// like any other, so its Stop shows Your turn with its message.
    /// </summary>
    [Fact]
    public async Task A_quiet_turn_asking_for_a_permission_shows_needs_you_then_your_turn()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        var held = postRawAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" } }));
        var board = await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("state").GetString() == "open"));
        Assert.Equal("needsYou", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        var ask = Assert.Single(asks(board));
        Assert.Equal("permission", ask.GetProperty("kind").GetString());

        using var answered = await answerAsync(server, new { id = ask.GetProperty("id").GetString(), key = "allow" });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        await held.WaitAsync(TimeSpan.FromSeconds(5));
        await postEventAsync(server, tool("PostToolUse", "s-1"));
        await postEventAsync(server, stop("s-1", "Pushed the child's branch."));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("Pushed the child's branch.", session.GetProperty("lastMessage").GetString());
    }

    /// <summary>Test 10: a timed-out question card from Mike's own turn is still there after a quiet turn.</summary>
    [Fact]
    public async Task A_timed_out_question_from_mikes_turn_stays_through_a_quiet_turn()
    {
        var server = await startAsync(builder => builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050");
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        var held = postStopAsync(server, stop("s-1", "Built it. Shall I commit it?"));
        await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("state").GetString() == "open"));
        _clock.Advance(SessionBoard.QuestionLimit);
        await held.WaitAsync(TimeSpan.FromSeconds(5));
        await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("state").GetString() == "timedOut"));

        await postEventAsync(server, prompt("s-1", ChildReport));
        await postEventAsync(server, tool("PostToolUse", "s-1"));
        await postStopAsync(server, stop("s-1", "The child is done."));

        var stale = Assert.Single(asks(await currentBoardAsync(server)));
        Assert.Equal("timedOut", stale.GetProperty("state").GetString());
    }

    /// <summary>Test 11: Mike's next prompt after a quiet turn shows Working.</summary>
    [Fact]
    public async Task A_typed_prompt_after_a_quiet_turn_shows_working()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));
        await postEventAsync(server, stop("s-1", "The child is done."));

        await postEventAsync(server, prompt("s-1", Reminders + "Now commit it"));
        await postEventAsync(server, tool("PreToolUse", "s-1"));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("working", session.GetProperty("state").GetString());
        Assert.Equal("Now commit it", session.GetProperty("lastPrompt").GetString());
        Assert.Equal("Bash", session.GetProperty("doing").GetProperty("tool").GetString());
    }

    /// <summary>
    /// #60 (was test 12): a background task's notice or another session's message delivered while Mike's turn is still
    /// running is part of that turn. It changes nothing itself, and the rest of the turn (its task list, its Stop) shows
    /// as ever, instead of the card sticking at Working with the turn's first plan.
    /// </summary>
    [Theory]
    [MemberData(nameof(QuietPrompts))]
    public async Task A_quiet_prompt_inside_mikes_turn_hides_nothing_after_it(string quietPrompt)
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 60"));
        await postEventAsync(server, plan("s-1", new { items = new[] { new { content = "One", status = "in_progress" }, new { content = "Two", status = "pending" } } }));
        _clock.Advance(TimeSpan.FromMinutes(5));

        await postEventAsync(server, prompt("s-1", quietPrompt));
        var during = await sessionAsync(server, "s-1");
        Assert.Equal("Implement issue 60", during.GetProperty("lastPrompt").GetString());
        Assert.False(during.GetProperty("lastTurnPeer").GetBoolean());

        await postEventAsync(server, plan("s-1", new { advance = true }));
        await postEventAsync(server, stop("s-1", "Built it."));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("Built it.", session.GetProperty("lastMessage").GetString());
        Assert.Equal(["completed", "in_progress"], session.GetProperty("tasks").EnumerateArray().Select(step => step.GetProperty("status").GetString()));
    }

    /// <summary>#60: once Mike's turn has ended, the next quiet prompt opens a quiet turn as before.</summary>
    [Fact]
    public async Task A_quiet_prompt_after_mikes_turn_ended_is_still_quiet()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 60"));
        await postEventAsync(server, prompt("s-1", "<task-notification>\n<task-id>b1</task-id>\n</task-notification>"));
        await postEventAsync(server, stop("s-1", "Built it."));
        _clock.Advance(TimeSpan.FromMinutes(5));

        await postEventAsync(server, prompt("s-1", "<task-notification>\n<task-id>b2</task-id>\n</task-notification>"));
        await postEventAsync(server, stop("s-1", "Noted the task."));

        var session = await sessionAsync(server, "s-1");
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.Equal("Built it.", session.GetProperty("lastMessage").GetString());
        Assert.Equal(Start, session.GetProperty("stateSince").GetDateTimeOffset());
    }

    /// <summary>Story 16: a quiet turn that fails shows its failure.</summary>
    [Fact]
    public async Task A_quiet_turn_that_fails_shows_its_failure()
    {
        var server = await startAsync();
        await postEventAsync(server, prompt("s-1", "Implement issue 50"));
        await postEventAsync(server, stop("s-1", "Built it."));
        await postEventAsync(server, prompt("s-1", ChildReport));

        await postEventAsync(server, SessionEvents.Event("StopFailure", "s-1", fields: new { error = "rate_limit", last_assistant_message = "Rate limited." }));

        var board = await currentBoardAsync(server);
        Assert.Equal("Rate limited.", BoardStream.Session(board, "s-1")!.Value.GetProperty("lastMessage").GetString());
        Assert.Single(board.GetProperty("failures").EnumerateArray());
    }

    private async Task<RunningServer> startAsync(Action<WebApplicationBuilder>? configure = null)
    {
        var server = new RunningServer
        {
            Configure = builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(_clock);
                configure?.Invoke(builder);
            },
        };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    private static Dictionary<string, object?> prompt(string sessionId, string text) =>
        SessionEvents.Event("UserPromptSubmit", sessionId, fields: new { prompt = text });

    private static Dictionary<string, object?> stop(string sessionId, string message)
    {
        var payload = SessionEvents.Event("Stop", sessionId, fields: new { last_assistant_message = message });
        payload["stop_hook_active"] = false;
        return payload;
    }

    private static Dictionary<string, object?> plan(string sessionId, object input) =>
        SessionEvents.Event("PostToolUse", sessionId, fields: new { tool_name = "mcp__ccd_turn__update_plan", tool_input = input });

    private static Dictionary<string, object?> tool(string hookEventName, string sessionId) =>
        SessionEvents.Event(hookEventName, sessionId, fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" } });

    private static async Task postEventAsync(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // Posts a Stop to the asks endpoint as the hook does, and waits for Wren's reply.
    private static async Task<StopAnswer> postStopAsync(RunningServer server, object payload)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        string? reply = null;
        if (response.StatusCode == HttpStatusCode.OK && JsonDocument.Parse(body).RootElement.TryGetProperty("reply", out var value))
            reply = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new StopAnswer(response.StatusCode, reply);
    }

    private static async Task<string> postRawAsync(RunningServer server, object payload)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<HttpResponseMessage> answerAsync(RunningServer server, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}") { Content = JsonContent.Create(body) };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await server.SendAsync(request);
    }

    // The board as it stands now: a page opening the stream gets it whole, at once.
    private static async Task<JsonElement> currentBoardAsync(RunningServer server)
    {
        await using var check = await BoardStream.OpenAsync(server);
        return await check.NextBoardAsync();
    }

    private static async Task<JsonElement> sessionAsync(RunningServer server, string sessionId) =>
        BoardStream.Session(await currentBoardAsync(server), sessionId) ?? throw new InvalidOperationException($"{sessionId} isn't on the board.");

    private static IReadOnlyList<JsonElement> asks(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("asks").EnumerateArray()).ToList();

    private sealed record StopAnswer(HttpStatusCode Status, string? Reply);
}
