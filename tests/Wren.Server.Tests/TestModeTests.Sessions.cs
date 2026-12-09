using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, every session state (#36): each session event in the catalog, fired through the test API and read back
/// as a page would read it, on the board stream.
/// </summary>
public sealed partial class TestModeTests
{
    /// <summary>A Working session goes Your turn, with what Claude last said.</summary>
    [Fact]
    public async Task A_simulated_session_goes_your_turn_with_a_last_message()
    {
        var server = await workingSessionAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-your-turn"));

        var session = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));
        Assert.Equal("yourTurn", session.GetProperty("state").GetString());
        Assert.False(string.IsNullOrEmpty(session.GetProperty("lastMessage").GetString()));
    }

    /// <summary>A Working session Needs you, asking for a command long enough to wrap.</summary>
    [Fact]
    public async Task A_simulated_session_needs_you_with_a_long_command()
    {
        var server = await workingSessionAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-needs-you"));

        var session = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));
        Assert.Equal("needsYou", session.GetProperty("state").GetString());
        var request = session.GetProperty("request");
        Assert.Equal("Bash", request.GetProperty("tool").GetString());
        Assert.True(request.GetProperty("detail").GetString()!.Length > 150);
    }

    /// <summary>
    /// A Working session asks to run a long command: held as an Ask on the simulated board, answered from Ops through
    /// the same answer API as a real one, and then Working again.
    /// </summary>
    [Fact]
    public async Task A_simulated_permission_ask_is_held_and_answered_from_ops()
    {
        var server = await workingSessionAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-asks"));

        var held = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 1);
        var ask = Assert.Single(simulatedAsks(held));
        Assert.Equal("permission", ask.GetProperty("kind").GetString());
        Assert.Equal("Bash", ask.GetProperty("tool").GetString());
        Assert.True(ask.GetProperty("text").GetString()!.Length > 150);
        Assert.Equal("needsYou", Assert.Single(BoardStream.Sessions(held)).GetProperty("state").GetString());

        var id = ask.GetProperty("id").GetString();
        using var answered = await sendAsync(server, HttpMethod.Post, "/api/ops/asks/answer", new { id, key = "allow" });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);

        var after = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 0);
        Assert.Equal("working", Assert.Single(BoardStream.Sessions(after)).GetProperty("state").GetString());
        using var again = await sendAsync(server, HttpMethod.Post, "/api/ops/asks/answer", new { id, key = "deny" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    /// <summary>A Working session asks to run a one-line command (git status): held as an Ask, so Ops can show a short one.</summary>
    [Fact]
    public async Task A_simulated_short_permission_ask_is_held_with_its_one_line_command()
    {
        var server = await workingSessionAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-asks-short"));

        var held = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 1);
        var ask = Assert.Single(simulatedAsks(held));
        Assert.Equal("permission", ask.GetProperty("kind").GetString());
        Assert.Equal("Bash", ask.GetProperty("tool").GetString());
        Assert.Equal("git status", ask.GetProperty("text").GetString());
    }

    /// <summary>A Working session asks Mike a question with AskUserQuestion (#52): held with its question and options, and no buttons.</summary>
    [Fact]
    public async Task A_simulated_ask_user_question_is_held_as_a_question_with_no_buttons()
    {
        var server = await workingSessionAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-asks-question"));

        var held = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 1);
        var ask = Assert.Single(simulatedAsks(held));
        Assert.Equal("AskUserQuestion", ask.GetProperty("tool").GetString());
        Assert.DoesNotContain("{", ask.GetProperty("text").GetString());
        Assert.True(ask.GetProperty("options").GetArrayLength() >= 2);
        Assert.Equal("+1 more question", ask.GetProperty("more").GetString());
        Assert.Empty(ask.GetProperty("buttons").EnumerateArray());
        Assert.Equal("needsYou", Assert.Single(BoardStream.Sessions(held)).GetProperty("state").GetString());
    }

    /// <summary>
    /// "Needs you in the terminal" says what it does: the row goes Needs you, and no Ask is held, so nothing pops up on Ops.
    /// </summary>
    [Fact]
    public async Task Needs_you_in_the_terminal_holds_no_ask_and_says_so()
    {
        var server = await workingSessionAsync();

        var label = (await stateAsync(server)).GetProperty("areas").EnumerateArray()
            .SelectMany(area => area.GetProperty("groups").EnumerateArray())
            .SelectMany(group => group.GetProperty("events").EnumerateArray())
            .Single(entry => entry.GetProperty("id").GetString() == "session-needs-you")
            .GetProperty("label").GetString();
        Assert.Equal("A session Needs you in the terminal (long command, no Ask on Ops)", label);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-needs-you"));
        var board = await simulatedBoardAsync(server);
        Assert.Equal("needsYou", Assert.Single(BoardStream.Sessions(board)).GetProperty("state").GetString());
        Assert.Empty(simulatedAsks(board));
    }

    /// <summary>
    /// A Working session's turn ends on a question, one for each set of buttons: held as a question Ask on the simulated
    /// board with the buttons its words give, and answered from Ops through the same answer API as a real one.
    /// </summary>
    [Theory]
    [InlineData("session-question-commit", "commit")]
    [InlineData("session-question-merge", "merge,notYet")]
    [InlineData("session-question-push", "push,notYet")]
    [InlineData("session-question-other", "yes,notYet")]
    public async Task A_simulated_question_is_held_with_its_buttons_and_answered_from_ops(string simulation, string buttons)
    {
        var server = await workingSessionAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, simulation));

        var held = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 1);
        var ask = Assert.Single(simulatedAsks(held));
        Assert.Equal("question", ask.GetProperty("kind").GetString());
        Assert.EndsWith("?", ask.GetProperty("text").GetString());
        Assert.Equal(buttons.Split(','), ask.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()));
        Assert.Equal("yourTurn", Assert.Single(BoardStream.Sessions(held)).GetProperty("state").GetString());

        using var answered = await sendAsync(server, HttpMethod.Post, "/api/ops/asks/answer", new { id = ask.GetProperty("id").GetString(), reply = "Yes, and push." });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        var after = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 0);
        Assert.Equal("working", Assert.Single(BoardStream.Sessions(after)).GetProperty("state").GetString());
    }

    /// <summary>A simulated question answered in the session leaves the board; one that times out stays with no buttons, and can't be answered.</summary>
    [Theory]
    [InlineData("session-question-released")]
    [InlineData("session-question-times-out")]
    public async Task A_simulated_question_is_released_or_times_out(string simulation)
    {
        var server = await workingSessionAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        await fireAsync(server, "session-question-commit");
        var id = Assert.Single(simulatedAsks(await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 1))).GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, simulation));

        if (simulation == "session-question-released")
        {
            var after = await stream.BoardWhereAsync(board => simulatedAsks(board).Count == 0);
            Assert.Equal("working", Assert.Single(BoardStream.Sessions(after)).GetProperty("state").GetString());
        }
        else
        {
            var after = await stream.BoardWhereAsync(board => simulatedAsks(board).Any(ask => ask.GetProperty("state").GetString() == "timedOut"));
            Assert.Empty(Assert.Single(simulatedAsks(after)).GetProperty("buttons").EnumerateArray());
        }
        using var late = await sendAsync(server, HttpMethod.Post, "/api/ops/asks/answer", new { id, key = "commit" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, simulation));
    }

    /// <summary>The sessions a page counts as Waiting follow simulated sessions going Working, Your turn and Needs you.</summary>
    [Fact]
    public async Task The_waiting_sessions_follow_simulated_states()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        await fireAsync(server, "session-start");
        await fireAsync(server, "session-start");
        Assert.Equal(2, waiting(await simulatedBoardAsync(server)));

        await fireAsync(server, "session-working");
        Assert.Equal(1, waiting(await simulatedBoardAsync(server)));

        await fireAsync(server, "session-needs-you");
        Assert.Equal(2, waiting(await simulatedBoardAsync(server)));

        await fireAsync(server, "session-working");
        await fireAsync(server, "session-working");
        Assert.Equal(0, waiting(await simulatedBoardAsync(server)));

        await fireAsync(server, "session-your-turn");
        Assert.Equal(1, waiting(await simulatedBoardAsync(server)));
    }

    /// <summary>A failed turn pops up in every window, and dismissing it in one dismisses it in all.</summary>
    [Fact]
    public async Task A_simulated_failed_turn_pops_up_in_every_stream_and_is_dismissed_in_all()
    {
        var server = await workingSessionAsync();
        await using var first = await BoardStream.OpenAsync(server);
        await using var second = await BoardStream.OpenAsync(server);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-fails"));

        string? sessionId = null;
        foreach (var stream in new[] { first, second })
        {
            var failed = await stream.BoardWhereAsync(board => board.GetProperty("failures").GetArrayLength() == 1);
            var failure = failed.GetProperty("failures")[0];
            Assert.Equal("rate_limit", failure.GetProperty("error").GetString());
            Assert.False(string.IsNullOrEmpty(failure.GetProperty("message").GetString()));
            sessionId = failure.GetProperty("sessionId").GetString();
            Assert.Equal("yourTurn", BoardStream.Session(failed, sessionId!)!.Value.GetProperty("state").GetString());
        }

        using var dismiss = await sendAsync(server, HttpMethod.Post, "/api/ops/failures/dismiss", new { sessionId });
        Assert.Equal(HttpStatusCode.NoContent, dismiss.StatusCode);

        foreach (var stream in new[] { first, second })
            await stream.BoardWhereAsync(board => board.GetProperty("failures").GetArrayLength() == 0);
    }

    /// <summary>A simulated failure is gone when test mode goes off, and a real one never appears in test mode.</summary>
    [Fact]
    public async Task A_simulated_failure_stays_in_test_mode_and_a_real_one_stays_out()
    {
        var server = await startAsync();
        await postEventAsync(server, SessionEvents.Event("StopFailure", "real-1", fields: new { error = "server_error" }));
        await setModeAsync(server, true);
        Assert.Empty((await simulatedBoardAsync(server)).GetProperty("failures").EnumerateArray());

        await fireAsync(server, "session-start");
        await fireAsync(server, "session-working");
        await fireAsync(server, "session-fails");
        var simulated = Assert.Single((await simulatedBoardAsync(server)).GetProperty("failures").EnumerateArray());
        Assert.NotEqual("real-1", simulated.GetProperty("sessionId").GetString());

        await setModeAsync(server, false);
        await using var stream = await BoardStream.OpenAsync(server);
        var real = Assert.Single((await stream.NextBoardAsync()).GetProperty("failures").EnumerateArray());
        Assert.Equal("real-1", real.GetProperty("sessionId").GetString());
    }

    /// <summary>A session ends, and stays on the board looking ended.</summary>
    [Fact]
    public async Task A_simulated_session_ends()
    {
        var server = await workingSessionAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-ends"));

        Assert.Equal("ended", Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("state").GetString());
        Assert.False(eventOf(await stateAsync(server), "session-ends").GetProperty("available").GetBoolean());
    }

    /// <summary>A session is restored as a restart would leave it: last known, some minutes ago, until it reports again.</summary>
    [Fact]
    public async Task A_simulated_session_is_restored_last_known_until_it_reports()
    {
        var server = await workingSessionAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-last-known"));

        var restored = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));
        Assert.True(restored.GetProperty("lastKnown").GetBoolean());
        Assert.Equal("working", restored.GetProperty("state").GetString());
        var lastEventAt = restored.GetProperty("lastEventAt").GetDateTimeOffset();
        Assert.True(DateTimeOffset.UtcNow - lastEventAt > TimeSpan.FromMinutes(5));
        Assert.True(restored.GetProperty("stateSince").GetDateTimeOffset() <= lastEventAt);

        await fireAsync(server, "session-your-turn");
        Assert.False(Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("lastKnown").GetBoolean());
    }

    /// <summary>A session's task list appears, then advances a step at a time until none is left.</summary>
    [Fact]
    public async Task A_simulated_task_list_appears_and_advances()
    {
        var server = await workingSessionAsync();
        Assert.False(eventOf(await stateAsync(server), "session-task-advance").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-tasks"));

        var appeared = statuses(await simulatedBoardAsync(server));
        Assert.True(appeared.Count >= 3);
        Assert.Equal("in_progress", appeared[0]);
        Assert.All(appeared.Skip(1), status => Assert.Equal("pending", status));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-task-advance"));

        var advanced = statuses(await simulatedBoardAsync(server));
        Assert.Equal(["completed", "in_progress"], advanced.Take(2));
        Assert.Equal("working", Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("state").GetString());

        // Every step done: nothing left to advance.
        for (var step = 1; step < appeared.Count; step++)
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-task-advance"));
        Assert.All(statuses(await simulatedBoardAsync(server)), status => Assert.Equal("completed", status));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "session-task-advance"));
    }

    /// <summary>A subagent starts and stops, and the session's count follows.</summary>
    [Fact]
    public async Task A_simulated_subagent_starts_and_stops()
    {
        var server = await workingSessionAsync();
        Assert.False(eventOf(await stateAsync(server), "subagent-stop").GetProperty("available").GetBoolean());

        await fireAsync(server, "subagent-start");
        await fireAsync(server, "subagent-start");
        Assert.Equal(2, Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("subagents").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "subagent-stop"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "subagent-stop"));
        Assert.Equal(0, Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("subagents").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "subagent-stop"));
    }

    /// <summary>A second and a third session start on the first one's repo and branch: the coordinator and side sessions case.</summary>
    [Fact]
    public async Task More_simulated_sessions_start_on_the_same_repo_and_branch()
    {
        var server = await workingSessionAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start-same-branch"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start-same-branch"));

        var board = await simulatedBoardAsync(server);
        var row = Assert.Single(board.GetProperty("repos").EnumerateArray());
        var sessions = row.GetProperty("sessions").EnumerateArray().ToList();
        Assert.Equal(3, sessions.Count);
        Assert.Single(sessions.Select(session => session.GetProperty("branch").GetString()).Distinct());
        Assert.Equal(3, sessions.Select(session => session.GetProperty("id").GetString()).Distinct().Count());
    }

    /// <summary>Every event that needs a target is unavailable, with its reason, and refused on an empty board.</summary>
    [Theory]
    [InlineData("session-start-same-branch")]
    [InlineData("session-working")]
    [InlineData("session-your-turn")]
    [InlineData("session-needs-you")]
    [InlineData("session-asks")]
    [InlineData("session-question-commit")]
    [InlineData("session-question-released")]
    [InlineData("session-question-times-out")]
    [InlineData("session-fails")]
    [InlineData("session-tasks")]
    [InlineData("session-task-advance")]
    [InlineData("subagent-start")]
    [InlineData("subagent-stop")]
    [InlineData("session-ends")]
    [InlineData("session-last-known")]
    public async Task A_session_event_with_no_target_is_unavailable_and_refused(string id)
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var entry = eventOf(await stateAsync(server), id);
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));
        Assert.Empty(BoardStream.Sessions(await simulatedBoardAsync(server)));
    }

    /// <summary>The events that act on a Working session have no target while the only session waits.</summary>
    [Theory]
    [InlineData("session-your-turn")]
    [InlineData("session-needs-you")]
    [InlineData("session-asks")]
    [InlineData("session-fails")]
    [InlineData("session-tasks")]
    [InlineData("subagent-start")]
    public async Task An_event_for_a_working_session_is_refused_while_none_is_working(string id)
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");

        Assert.False(eventOf(await stateAsync(server), id).GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));
    }

    // A host in test mode with one simulated session, Working.
    private async Task<RunningServer> workingSessionAsync()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-working"));
        return server;
    }

    // The simulated board as a page connecting now would get it. Test mode must be on.
    private static async Task<JsonElement> simulatedBoardAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        return await stream.NextBoardAsync();
    }

    // How many sessions a page would count as Waiting: Your turn or Needs you.
    private static int waiting(JsonElement board) =>
        BoardStream.Sessions(board).Count(session => session.GetProperty("state").GetString() is "yourTurn" or "needsYou");

    // Every Ask on a board, across every repo row.
    private static IReadOnlyList<JsonElement> simulatedAsks(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("asks").EnumerateArray()).ToList();

    // The step statuses of the one simulated session's task list, in order.
    private static IReadOnlyList<string?> statuses(JsonElement board) =>
        Assert.Single(BoardStream.Sessions(board)).GetProperty("tasks").EnumerateArray().Select(step => step.GetProperty("status").GetString()).ToList();
}
