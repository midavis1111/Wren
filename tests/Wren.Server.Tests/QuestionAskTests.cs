using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wren.Server.Tests;

/// <summary>
/// Your turn asks (#45): a Stop that ends on a question, or a turn that asked one in the desktop app's next-step box,
/// is held on the asks endpoint as a question Ask with buttons read from the question, until Mike answers it from a
/// page, the session moves on, or 2 minutes pass. Driven from outside, as the hook and a page do.
/// </summary>
public sealed class QuestionAskTests : IAsyncLifetime
{
    private const string AsksPath = "/api/ops/asks";
    private const string AnswerPath = "/api/ops/asks/answer";
    private const string WrapUp = "mcp__ccd_turn__wrap_up";

    private readonly List<RunningServer> _servers = [];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wren-question-tests", Guid.NewGuid().ToString("N"));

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

    /// <summary>A Stop ending in "?" is held as a question Ask: its one-line last paragraph and the one before it, Yes / Not yet, on its repo's row, the session at Your turn.</summary>
    [Fact]
    public async Task A_stop_ending_in_a_question_is_held_with_its_question()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        var held = postStopAsync(server, stop("s-1", "The report is on the dashboard.\n\n  Should I add a CSV export too?  \n", repo: "acme/widgets", branch: "issue-7"));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("question", ask.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, ask.GetProperty("tool").ValueKind);
        Assert.Equal("The report is on the dashboard.\n\nShould I add a CSV export too?", ask.GetProperty("text").GetString());
        Assert.Equal("issue-7", ask.GetProperty("branch").GetString());
        Assert.Equal("open", ask.GetProperty("state").GetString());
        Assert.Equal(["yes", "notYet"], buttons(ask));
        // No prompt seen from this session yet.
        Assert.Equal(JsonValueKind.Null, ask.GetProperty("prompt").ValueKind);
        var board = await currentBoardAsync(server);
        Assert.Equal("yourTurn", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        Assert.False(held.IsCompleted);

        using var answered = await answerAsync(server, new { id = idOf(ask), key = "yes" });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("Yes.", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
        var after = await stream.BoardWhereAsync(view => asks(view).Count == 0);
        // Claude carries on once it has the answer.
        Assert.Equal("working", BoardStream.Session(after, "s-1")!.Value.GetProperty("state").GetString());
    }

    /// <summary>
    /// The card shows the message's whole last paragraph (after its last blank line), newlines kept, so a plan said
    /// just before "Go ahead?" is on it. When that paragraph is one line, the paragraph before it shows too, a blank
    /// line between, so a plan set apart from its "Go ahead?" is on it as well. The buttons are read from the last
    /// paragraph's final sentence alone, never from the plan above it.
    /// </summary>
    [Theory]
    [InlineData("Plan: rebase and force-push, then delete the old branch.\nGo ahead?", "Plan: rebase and force-push, then delete the old branch.\nGo ahead?", "yes,notYet")]
    [InlineData("Done.\n\nPlan: commit the fix.\n  Then push it?\n", "Plan: commit the fix.\n  Then push it?", "push,notYet")]
    [InlineData("Built it.\r\n \r\nMerge it into main?", "Built it.\n\nMerge it into main?", "merge,notYet")]
    [InlineData("First.\n\n\nSecond.\n\nShall I commit​ it?", "Second.\n\nShall I commit[U+200B] it?", "commit")]
    [InlineData("Tests pass.\n\nPlan:\n- commit the fix\n- push the branch\n\nGo ahead?", "Plan:\n- commit the fix\n- push the branch\n\nGo ahead?", "yes,notYet")]
    [InlineData("Shall I push it?", "Shall I push it?", "push,notYet")]
    public async Task The_card_shows_the_last_paragraph(string message, string text, string expected)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        var held = postStopAsync(server, stop("s-1", message));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal(text, ask.GetProperty("text").GetString());
        Assert.Equal(expected.Split(','), buttons(ask));
        await answerAsync(server, new { id = idOf(ask), key = buttons(ask)[0] });
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// A last paragraph longer than the text limit keeps its end, where the question its buttons were read from is, after
    /// "…": the card never shows buttons for a question it has cut off.
    /// </summary>
    [Fact]
    public async Task A_long_last_paragraph_keeps_its_question_and_its_buttons_come_from_its_end()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var question = new string('a', 3000) + ". Commit it?";

        var held = postStopAsync(server, stop("s-1", question));
        var ask = await openAskAsync(stream, "s-1");

        var text = ask.GetProperty("text").GetString()!;
        Assert.StartsWith("…", text);
        Assert.EndsWith("Commit it?", text);
        Assert.Equal("…" + question[^SessionBoard.TextLimit..], text);
        Assert.Equal(["commit"], buttons(ask));
        await answerAsync(server, new { id = idOf(ask), key = "commit" });
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// E7 (#46): a question Ask carries Claude's whole last message for the open card: trimmed, newlines kept (Windows
    /// line ends as "\n"), invisible format characters shown as code points, as on its card.
    /// </summary>
    [Fact]
    public async Task A_question_carries_the_whole_last_message()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        var held = postStopAsync(server, stop("s-1", "  Built the report.\r\n\r\nThe tests pass:\n- unit\n- e2e\n\nShall I commit​ it?  \n"));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("Built the report.\n\nThe tests pass:\n- unit\n- e2e\n\nShall I commit[U+200B] it?", ask.GetProperty("message").GetString());
        await answerAsync(server, new { id = idOf(ask), key = "commit" });
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>E7: a last message longer than 2,000 characters keeps its last 2,000, where the question is, after "…".</summary>
    [Fact]
    public async Task A_long_last_message_keeps_its_last_two_thousand()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        var message = new string('a', 2500) + "\n\nPush it?";
        var held = postStopAsync(server, stop("s-1", message));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("…" + message[^SessionBoard.TextLimit..], ask.GetProperty("message").GetString());
        await answerAsync(server, new { id = idOf(ask), key = "notYet" });
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>E7: a permission Ask, and a question caught from the next-step box with no "?" message, carry no message.</summary>
    [Fact]
    public async Task A_permission_ask_and_a_wrap_up_question_carry_no_message()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var permission = postRawAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" } }));
        await postEventAsync(server, wrapUp("s-2", "Push the branch?"));
        var question = postStopAsync(server, stop("s-2", "It's built and the tests pass."));

        var permissionAsk = await openAskAsync(stream, "s-1");
        var questionAsk = await openAskAsync(stream, "s-2");

        Assert.Equal(JsonValueKind.Null, permissionAsk.GetProperty("message").ValueKind);
        Assert.Equal(JsonValueKind.Null, questionAsk.GetProperty("message").ValueKind);
        await answerAsync(server, new { id = idOf(permissionAsk), key = "deny" });
        await answerAsync(server, new { id = idOf(questionAsk), key = "notYet" });
        await permission.WaitAsync(TimeSpan.FromSeconds(5));
        await question.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>The Ask carries the start of the session's last prompt, on one line and clipped to 120 characters, so two cards on one branch can be told apart.</summary>
    [Fact]
    public async Task A_question_carries_the_start_of_the_last_prompt()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var prompt = "Fix the low-stock\nreport  " + new string('b', 200);
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1", fields: new { prompt }));

        var held = postStopAsync(server, stop("s-1", "Commit it?"));
        var ask = await openAskAsync(stream, "s-1");

        var expected = ("Fix the low-stock report " + new string('b', 200))[..120] + "…";
        Assert.Equal(expected, ask.GetProperty("prompt").GetString());
        await answerAsync(server, new { id = idOf(ask), key = "commit" });
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// E8: a Stop is held only when its message, trimmed, ends in "?", or that turn's wrap_up had an ask. Every other
    /// Stop gets no reply at once and puts nothing on the board.
    /// </summary>
    [Theory]
    [InlineData("Is this right? I think so.")]
    [InlineData("Shall I commit it?\nI'll wait here.")]
    [InlineData("Done.")]
    [InlineData("")]
    public async Task A_stop_that_does_not_end_on_a_question_is_not_held(string message)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        var clock = Stopwatch.StartNew();
        var answer = await postStopAsync(server, stop("s-1", message));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}.");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Reply);
        var board = await stream.BoardWhereAsync(view => BoardStream.Session(view, "s-1") is not null);
        Assert.Equal("yourTurn", BoardStream.Session(board, "s-1")!.Value.GetProperty("state").GetString());
        Assert.Empty(asks(board));
    }

    /// <summary>E8: a Stop with stop_hook_active (Claude carrying on after a block) is never held, even on a question.</summary>
    [Fact]
    public async Task A_stop_after_a_block_is_never_held()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var payload = stop("s-1", "Shall I commit it?");
        payload["stop_hook_active"] = true;

        var answer = await postStopAsync(server, payload).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Null(answer.Reply);
        Assert.Empty(asks(await currentBoardAsync(server)));
    }

    /// <summary>E8: a question asked only in the next-step box (wrap_up's ask) during the turn is held, with the ask as its question.</summary>
    [Fact]
    public async Task A_wrap_up_ask_in_this_turn_is_held_as_the_question()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1", fields: new { prompt = "Build it" }));
        await postEventAsync(server, wrapUp("s-1", "Push the branch?"));

        var held = postStopAsync(server, stop("s-1", "It's built and the tests pass."));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("Push the branch?", ask.GetProperty("text").GetString());
        Assert.Equal(["push", "notYet"], buttons(ask));
        Assert.Equal("Build it", ask.GetProperty("prompt").GetString());
        await answerAsync(server, new { id = idOf(ask), key = "notYet" });
        Assert.Equal("Not yet.", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>E8: an earlier turn's wrap_up ask is forgotten on the next prompt, and on every Stop; a later wrap_up with none replaces it.</summary>
    [Theory]
    [InlineData("prompt")]
    [InlineData("stop")]
    [InlineData("later-wrap-up")]
    [InlineData("subagent")]
    public async Task An_earlier_wrap_up_ask_is_not_held(string between)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        if (between == "subagent")
        {
            // A subagent's wrap_up isn't the session's next-step box.
            var subagent = wrapUp("s-1", "Commit it?");
            subagent["agent_id"] = "agent-1";
            await postEventAsync(server, subagent);
        }
        else
        {
            await postEventAsync(server, wrapUp("s-1", "Commit it?"));
        }
        switch (between)
        {
            case "prompt":
                await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1", fields: new { prompt = "Not yet, fix the tests" }));
                break;
            case "stop":
                await postEventAsync(server, stop("s-1", "Done."));
                break;
            case "later-wrap-up":
                await postEventAsync(server, wrapUp("s-1", ""));
                break;
        }

        var answer = await postStopAsync(server, stop("s-1", "Fixed.")).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Null(answer.Reply);
        Assert.Empty(asks(await currentBoardAsync(server)));
    }

    /// <summary>With no board page open, a question Stop gets no reply at once.</summary>
    [Fact]
    public async Task With_no_board_page_open_a_question_gets_no_reply_at_once()
    {
        var server = await startAsync();

        var answer = await postStopAsync(server, stop("s-1", "Commit it?")).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Null(answer.Reply);
    }

    /// <summary>
    /// E9b: the buttons come from the question's final sentence alone: only the plain verbs commit, merge and push count,
    /// as whole words in any case, and a sentence naming more than one of them gets Yes / Not yet.
    /// </summary>
    [Theory]
    [InlineData("Shall I COMMIT it?", "commit")]
    [InlineData("Merge it into main?", "merge,notYet")]
    [InlineData("Push the branch?", "push,notYet")]
    [InlineData("Committed as abc123. Want me to push?", "push,notYet")]
    [InlineData("Should I push the commits?", "push,notYet")]
    [InlineData("Merged into staging. Push it to main?", "push,notYet")]
    [InlineData("Commit and push?", "yes,notYet")]
    [InlineData("Commit it, then merge it and push?", "yes,notYet")]
    [InlineData("Want this committed?", "yes,notYet")]
    [InlineData("Should it be PUSHED now?", "yes,notYet")]
    [InlineData("Ready for merging, then push?", "push,notYet")]
    [InlineData("Plan: commit the fix, then\nmerge it?", "yes,notYet")]
    [InlineData("The commit is in. Merge it?", "merge,notYet")]
    [InlineData("I'll push when you say! Commit it?", "commit")]
    [InlineData("Shall I add a CSV export?", "yes,notYet")]
    [InlineData("Is the reviewer a pushover?", "yes,notYet")]
    [InlineData("Should I recommit the fixture?", "yes,notYet")]
    [InlineData("Is the emerged plan right?", "yes,notYet")]
    [InlineData("Is that commitment ok?", "yes,notYet")]
    [InlineData("Shall I commit the change to OpsEdge.tsx?", "commit")]
    [InlineData("Want me to push v1.2?", "push,notYet")]
    [InlineData("Updated README.md. Merge it?", "merge,notYet")]
    public void The_buttons_are_read_from_the_question(string question, string expected) =>
        Assert.Equal(expected.Split(','), AskKeys.ButtonsFor(question));

    /// <summary>E9: each key reaches the held Stop as its own fixed sentence.</summary>
    [Theory]
    [InlineData("Shall I commit it?", "commit", "Yes, commit it.")]
    [InlineData("Merge it?", "merge", "Yes, merge it.")]
    [InlineData("Merge it?", "notYet", "Not yet.")]
    [InlineData("Push it?", "push", "Yes, push it.")]
    [InlineData("Add a CSV export?", "yes", "Yes.")]
    public async Task Each_key_reaches_the_stop_as_its_sentence(string question, string key, string sentence)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", question));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var answered = await answerAsync(server, new { id, key });

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(sentence, (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>E9: a reply passes through as typed, trimmed.</summary>
    [Fact]
    public async Task A_reply_passes_through_as_typed()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", "Commit it?"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var answered = await answerAsync(server, new { id, reply = "  Not until the e2e tests pass, then commit & push.  " });

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("Not until the e2e tests pass, then commit & push.", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>E9: an unknown key, a key not on the Ask, an empty, long or multi-line reply, or both at once get 400, and the Ask stays open.</summary>
    [Theory]
    [InlineData("""{"id":"ID","key":"always"}""")]
    [InlineData("""{"id":"ID","key":"merge"}""")]
    [InlineData("""{"id":"ID","key":"allow"}""")]
    [InlineData("""{"id":"ID","key":"Commit"}""")]
    [InlineData("""{"id":"ID","reply":""}""")]
    [InlineData("""{"id":"ID","reply":"   "}""")]
    [InlineData("""{"id":"ID","reply":"Yes.\nAnd push it."}""")]
    [InlineData("""{"id":"ID","reply":"Yes.\rAnd push it."}""")]
    [InlineData("""{"id":"ID","reply":"Yes.\u2028And push it."}""")]
    [InlineData("""{"id":"ID","key":"commit","reply":"Yes"}""")]
    [InlineData("""{"id":"ID"}""")]
    [InlineData("""{"id":"ID","reply":"LONG"}""")]
    public async Task A_bad_answer_to_a_question_gets_400_and_it_stays_open(string body)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", "Shall I commit it?"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var response = await answerRawAsync(server, body.Replace("ID", id).Replace("LONG", new string('a', 501)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(held.IsCompleted);
        using var answered = await answerAsync(server, new { id, reply = new string('a', 500) });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(new string('a', 500), (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>E9: a reply on a permission Ask gets 400; Allow / Deny are its only answers.</summary>
    [Fact]
    public async Task A_reply_on_a_permission_ask_gets_400()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postRawAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" } }));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var replied = await answerAsync(server, new { id, reply = "Yes" });

        Assert.Equal(HttpStatusCode.BadRequest, replied.StatusCode);
        Assert.False(held.IsCompleted);
        await answerAsync(server, new { id, key = "deny" });
        Assert.Contains("\"deny\"", await held.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>
    /// E6: no answer for 2 minutes (time injected): the held Stop gets no reply. The card stays as timed out with no
    /// buttons until the session's next event, and an answer to it gets 409 timedOut.
    /// </summary>
    [Fact]
    public async Task A_question_with_no_answer_for_two_minutes_times_out_and_its_card_stays()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startAsync(builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
        });
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", "Shall I commit it?"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(59));
        await Task.Delay(300);
        Assert.False(held.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(answer.Reply);
        var board = await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("state").GetString() == "timedOut"));
        var stale = Assert.Single(asks(board));
        Assert.Equal(id, idOf(stale));
        Assert.Empty(buttons(stale));
        using var late = await answerAsync(server, new { id, key = "commit" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("timedOut", await stateOfAsync(late));

        // The session's next event clears it.
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1", fields: new { prompt = "Commit it" }));
        await stream.BoardWhereAsync(view => asks(view).Count == 0);
    }

    /// <summary>A permission Ask still leaves the board when it times out after its 10 minutes.</summary>
    [Fact]
    public async Task A_permission_ask_still_waits_ten_minutes()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startAsync(builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
        });
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postRawAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git push" } }));
        await openAskAsync(stream, "s-1");

        clock.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(300);
        Assert.False(held.IsCompleted);

        clock.Advance(TimeSpan.FromMinutes(5));
        await held.WaitAsync(TimeSpan.FromSeconds(5));
        await stream.BoardWhereAsync(view => asks(view).Count == 0);
    }

    /// <summary>
    /// E7: with a question held, the same session's next prompt, a main-thread tool running or failing, a permission
    /// request, a Stop, a StopFailure or the session ending releases it with no reply in under a second, and it leaves
    /// the board.
    /// </summary>
    [Theory]
    [InlineData("UserPromptSubmit")]
    [InlineData("PostToolUse")]
    [InlineData("PostToolUseFailure")]
    [InlineData("PermissionRequest")]
    [InlineData("StopFailure")]
    [InlineData("SessionEnd")]
    public async Task The_session_moving_on_releases_the_question(string hookEventName)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", "Shall I commit it?"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        var clock = Stopwatch.StartNew();
        await postEventAsync(server, SessionEvents.Event(hookEventName, "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git status" }, prompt = "Yes" }));
        var answer = await held.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}.");
        Assert.Null(answer.Reply);
        await stream.BoardWhereAsync(view => !asks(view).Any(ask => idOf(ask) == id));
        using var late = await answerAsync(server, new { id, key = "commit" });
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>E7: a newer Stop releases the older question; the newer one is held in its place.</summary>
    [Fact]
    public async Task A_newer_stop_replaces_the_older_question()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var first = postStopAsync(server, stop("s-1", "Shall I commit it?"));
        await openAskAsync(stream, "s-1");

        var second = postStopAsync(server, stop("s-1", "Push it?"));

        Assert.Null((await first.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 1 && asks(view)[0].GetProperty("text").GetString() == "Push it?");
        await answerAsync(server, new { id = idOf(asks(board)[0]), key = "push" });
        Assert.Equal("Yes, push it.", (await second.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>
    /// E7: a subagent's tool running or asking permission, another session's events and a subagent stopping leave the
    /// question held: a background subagent carries on while the main thread waits on Mike.
    /// </summary>
    [Fact]
    public async Task A_subagents_tool_and_other_sessions_leave_the_question_held()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postStopAsync(server, stop("s-1", "Shall I commit it?"));
        var id = idOf(await openAskAsync(stream, "s-1"));

        await postEventAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "Read", tool_input = new { file_path = "a.cs" }, agent_id = "agent-1" }));
        await postEventAsync(server, SessionEvents.Event("PostToolUseFailure", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "x" }, agent_id = "agent-1" }));
        await postEventAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "dotnet test" }, agent_id = "agent-1" }));
        await postEventAsync(server, SessionEvents.Event("SubagentStop", "s-1", fields: new { agent_id = "agent-1" }));
        await postEventAsync(server, SessionEvents.Event("UserPromptSubmit", "s-2"));
        await postEventAsync(server, SessionEvents.Event("Stop", "s-2", fields: new { last_assistant_message = "Done." }));
        await Task.Delay(300);

        Assert.False(held.IsCompleted);
        using var answered = await answerAsync(server, new { id, key = "commit" });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal("Yes, commit it.", (await held.WaitAsync(TimeSpan.FromSeconds(5))).Reply);
    }

    /// <summary>E7: when the hook goes (Esc in the session), the question is released and leaves the board.</summary>
    [Fact]
    public async Task A_hook_that_goes_away_releases_its_question()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        using var cancel = new CancellationTokenSource();
        var held = postStopAsync(server, stop("s-1", "Commit it?"), cancel.Token);
        var id = idOf(await openAskAsync(stream, "s-1"));

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);

        await stream.BoardWhereAsync(view => asks(view).Count == 0);
        using var late = await answerAsync(server, new { id, key = "commit" });
        Assert.Equal("released", await stateOfAsync(late));
    }

    /// <summary>E11: the asks endpoint refuses a Stop carrying Origin or Sec-Fetch-Site, as it does a PermissionRequest.</summary>
    [Theory]
    [InlineData("site:same-origin")]
    [InlineData("own-origin")]
    [InlineData("origin:https://evil.example")]
    public async Task The_asks_endpoint_refuses_a_stop_a_browser_would_send(string headers)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(stop("s-1", "Commit it?")) };
        Headers.Apply(request, headers == "own-origin" ? $"origin:{server.Origin}" : headers);
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    // ---- Through the real hook script ----

    /// <summary>E9, through the hook: each key prints exactly the block decision with Mike's prefix and its sentence.</summary>
    [Theory]
    [InlineData("Shall I commit it?", "commit", "Yes, commit it.")]
    [InlineData("Merge it into main?", "merge", "Yes, merge it.")]
    [InlineData("Push the branch?", "push", "Yes, push it.")]
    [InlineData("Add a CSV export?", "yes", "Yes.")]
    [InlineData("Push the branch?", "notYet", "Not yet.")]
    public async Task The_hook_prints_exactly_the_block_with_the_sentence(string question, string key, string sentence)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "issue-7");

        var hook = HookRunner.RunAsync(hookStop("hook-1", repo, question), server.Port, TimeSpan.FromSeconds(30));
        var id = idOf(await openAskAsync(stream, "hook-1"));
        using var answered = await answerAsync(server, new { id, key });
        var run = await hook;

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal($$"""{"decision":"block","reason":"Wren (Mike): {{sentence}}"}""", run.Output.Trim());
        Assert.Equal("", run.Error);
    }

    /// <summary>E9, through the hook: a reply prints after the prefix as typed.</summary>
    [Fact]
    public async Task The_hook_prints_a_reply_after_the_prefix()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "issue-7");

        var hook = HookRunner.RunAsync(hookStop("hook-1", repo, "Commit it?"), server.Port, TimeSpan.FromSeconds(30));
        var id = idOf(await openAskAsync(stream, "hook-1"));
        await answerAsync(server, new { id, reply = "Run the e2e tests \"first\", then commit." });
        var run = await hook;

        Assert.Equal(0, run.ExitCode);
        var output = JsonDocument.Parse(run.Output).RootElement;
        Assert.Equal("block", output.GetProperty("decision").GetString());
        Assert.Equal("Wren (Mike): Run the e2e tests \"first\", then commit.", output.GetProperty("reason").GetString());
        Assert.Equal(2, output.EnumerateObject().Count());
    }

    /// <summary>E4 (Stop): with Wren off, a "?" Stop exits 0 with no output in under 2 seconds.</summary>
    [Fact]
    public async Task With_wren_off_a_question_stop_exits_quietly_and_quickly()
    {
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var run = await HookRunner.RunAsync(hookStop("hook-off", repo, "Shall I commit it?"), RunningServer.FreePort());

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
    }

    /// <summary>
    /// Deploy order: an older Wren that doesn't take a Stop on the asks endpoint answers it with an error status; the hook
    /// then reports the Stop to the events endpoint as before, prints nothing and exits 0.
    /// </summary>
    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    public async Task An_older_wren_refusing_a_stop_on_the_asks_endpoint_gets_it_as_an_event(int status)
    {
        var port = RunningServer.FreePort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        await using var app = builder.Build();
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        app.MapPost("/api/ops/asks", () => Results.StatusCode(status));
        app.MapPost("/api/ops/events", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            events.Enqueue(await reader.ReadToEndAsync());
            return Results.NoContent();
        });
        await app.StartAsync();
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "issue-7");

        var run = await HookRunner.RunAsync(hookStop("hook-old", repo, "Shall I commit it?"), port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        var posted = JsonDocument.Parse(Assert.Single(events)).RootElement;
        Assert.Equal("Stop", posted.GetProperty("hook_event_name").GetString());
        Assert.Equal("hook-old", posted.GetProperty("session_id").GetString());
        Assert.Equal("acme/widgets", posted.GetProperty("repo").GetString());
        Assert.Equal("issue-7", posted.GetProperty("branch").GetString());
    }

    /// <summary>E8, through the hook: a Stop that isn't a question, or one after a block, prints nothing at once and still reaches the board.</summary>
    [Theory]
    [InlineData("Is this right? I think so.", false)]
    [InlineData("Shall I commit it?\nI'll wait.", false)]
    [InlineData("Shall I commit it?", true)]
    public async Task The_hook_prints_nothing_for_a_stop_that_is_not_held(string message, bool stopHookActive)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var run = await HookRunner.RunAsync(hookStop("hook-1", repo, message, stopHookActive), server.Port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
        var board = await stream.BoardWhereAsync(view => BoardStream.Session(view, "hook-1") is not null);
        Assert.Equal("yourTurn", BoardStream.Session(board, "hook-1")!.Value.GetProperty("state").GetString());
        Assert.Empty(asks(board));
    }

    /// <summary>E6, through the hook: no answer for 2 minutes (time injected), and the hook exits 0 with no output.</summary>
    [Fact]
    public async Task The_hook_prints_nothing_when_the_question_times_out()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startAsync(builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Configuration["Wren:Ops:SweepInterval"] = "00:00:00.050";
        });
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var hook = HookRunner.RunAsync(hookStop("hook-1", repo, "Commit it?"), server.Port, TimeSpan.FromSeconds(30));
        await openAskAsync(stream, "hook-1");
        clock.Advance(TimeSpan.FromMinutes(2));
        var run = await hook;

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
    }

    /// <summary>Through the hook: Wren stopping while a question is held lets the hook exit 0 at once, printing nothing.</summary>
    [Fact]
    public async Task Wren_stopping_lets_the_hook_go_with_no_answer()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");

        var hook = HookRunner.RunAsync(hookStop("hook-1", repo, "Commit it?"), server.Port, TimeSpan.FromSeconds(30));
        await openAskAsync(stream, "hook-1");
        // Stopped here, so the test's own clean-up doesn't stop it twice.
        _servers.Remove(server);
        var clock = Stopwatch.StartNew();
        var stopping = server.DisposeAsync();
        var run = await hook;

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Took {clock.Elapsed}.");
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private async Task<RunningServer> startAsync(Action<WebApplicationBuilder>? configure = null)
    {
        var server = new RunningServer { Configure = configure };
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    private static Dictionary<string, object?> stop(string sessionId, string message, string repo = "midavis1111/Wren", string branch = "ops-edge")
    {
        var payload = SessionEvents.Event("Stop", sessionId, repo, branch, new { last_assistant_message = message });
        payload["stop_hook_active"] = false;
        return payload;
    }

    private static Dictionary<string, object?> wrapUp(string sessionId, string ask) =>
        SessionEvents.Event("PostToolUse", sessionId, fields: new { tool_name = WrapUp, tool_input = new { recap = "Built it.", ask } });

    private static string hookStop(string sessionId, string cwd, string message, bool stopHookActive = false) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["session_id"] = sessionId,
        ["transcript_path"] = Path.Combine(cwd, $"{sessionId}.jsonl"),
        ["cwd"] = cwd,
        ["permission_mode"] = "default",
        ["hook_event_name"] = "Stop",
        ["stop_hook_active"] = stopHookActive,
        ["last_assistant_message"] = message,
    });

    // Posts a Stop as the hook does, with no browser headers, and waits for Wren's reply.
    private static async Task<StopAnswer> postStopAsync(RunningServer server, object payload, CancellationToken cancel = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request, cancel);
        var body = await response.Content.ReadAsStringAsync(cancel);
        string? reply = null;
        if (response.StatusCode == HttpStatusCode.OK && JsonDocument.Parse(body).RootElement.TryGetProperty("reply", out var value))
            reply = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new StopAnswer(response.StatusCode, reply);
    }

    // Posts to the asks endpoint as the hook does and answers the raw body.
    private static async Task<string> postRawAsync(RunningServer server, object payload)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    // Answers as one of Wren's own pages would.
    private static async Task<HttpResponseMessage> answerAsync(RunningServer server, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}") { Content = JsonContent.Create(body) };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await server.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> answerRawAsync(RunningServer server, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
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

    private static async Task<JsonElement> openAskAsync(BoardStream stream, string sessionId)
    {
        var board = await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("sessionId").GetString() == sessionId && ask.GetProperty("state").GetString() == "open"));
        return asks(board).Single(ask => ask.GetProperty("sessionId").GetString() == sessionId);
    }

    // The board as it stands now: a page opening the stream gets it whole, at once.
    private static async Task<JsonElement> currentBoardAsync(RunningServer server)
    {
        await using var check = await BoardStream.OpenAsync(server);
        return await check.NextBoardAsync();
    }

    private static string idOf(JsonElement ask) => ask.GetProperty("id").GetString()!;

    private static IReadOnlyList<string?> buttons(JsonElement ask) => ask.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()).ToList();

    private static IReadOnlyList<JsonElement> asks(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("asks").EnumerateArray()).ToList();

    private sealed record StopAnswer(HttpStatusCode Status, string? Reply);
}
