using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// AskUserQuestion on Ops (#52): Claude's question is shown as a question (its header, its question and its options'
/// labels), never as the tool's input in JSON, and can't be answered from the board. Prompts lose the wrapper tags the
/// desktop app puts around pasted text and reminders, so a card's title is what Mike typed. Driven from outside, as the
/// hook and a page do.
/// </summary>
public sealed class AskUserQuestionTests : IAsyncLifetime
{
    private const string AsksPath = "/api/ops/asks";
    private const string AnswerPath = "/api/ops/asks/answer";

    private const string OneQuestion = """
        {"questions":[{"question":"Which way should the board sort?","header":"Sort order","multiSelect":false,
          "options":[{"label":"Newest first","description":"What changed last on top"},{"label":"By repo","description":"Alphabetical"}]}]}
        """;

    private const string TwoQuestions = """
        {"questions":[
          {"question":"Which way should the board sort?","header":"Sort order","multiSelect":false,"options":[{"label":"Newest first"},{"label":"By repo"}]},
          {"question":"Keep the old view?","header":"Old view","multiSelect":false,"options":[{"label":"Yes"},{"label":"No"}]}]}
        """;

    private readonly List<RunningServer> _servers = [];

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
    }

    /// <summary>Test 1: the ask's text is the first question's header and question, its options the labels in order, and it has no buttons.</summary>
    [Fact]
    public async Task An_ask_user_question_shows_its_header_question_and_option_labels_with_no_buttons()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", OneQuestion));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("permission", ask.GetProperty("kind").GetString());
        Assert.Equal("AskUserQuestion", ask.GetProperty("tool").GetString());
        Assert.Equal("Sort order\nWhich way should the board sort?", ask.GetProperty("text").GetString());
        Assert.Equal(["Newest first", "By repo"], ask.GetProperty("options").EnumerateArray().Select(option => option.GetString()));
        Assert.Empty(ask.GetProperty("buttons").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, ask.GetProperty("more").ValueKind);
    }

    /// <summary>Test 2: with two questions, the ask names the first and says how many more.</summary>
    [Fact]
    public async Task Two_questions_name_the_first_and_say_one_more()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", TwoQuestions));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("Sort order\nWhich way should the board sort?", ask.GetProperty("text").GetString());
        Assert.DoesNotContain("Keep the old view", ask.GetProperty("text").GetString());
        Assert.Equal("+1 more question", ask.GetProperty("more").GetString());
    }

    /// <summary>Test 3: any key sent to it is refused, and the hook gets no decision: it stays held.</summary>
    [Theory]
    [InlineData("allow")]
    [InlineData("deny")]
    [InlineData("yes")]
    public async Task Answering_an_ask_user_question_from_the_board_is_refused(string key)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);
        var held = postAskAsync(server, question("s-1", OneQuestion));
        var id = idOf(await openAskAsync(stream, "s-1"));

        using var answered = await answerAsync(server, new { id, key });
        using var replied = await answerAsync(server, new { id, reply = "Newest first" });

        Assert.Equal(HttpStatusCode.BadRequest, answered.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, replied.StatusCode);
        await Task.Delay(300);
        Assert.False(held.IsCompleted);
        // Mike answers in the session: the ask goes, with no decision from Wren.
        using (var posted = await SessionEvents.PostAsync(server, SessionEvents.Event("PostToolUse", "s-1", fields: new { tool_name = "AskUserQuestion", tool_input = JsonDocument.Parse(OneQuestion).RootElement })))
            Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);
        Assert.Null(await held.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Test 4: the session card's request detail is the header and question, not JSON.</summary>
    [Fact]
    public async Task The_session_cards_request_is_the_header_and_question()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", OneQuestion));
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 1);

        var request = BoardStream.Session(board, "s-1")!.Value.GetProperty("request");
        Assert.Equal("AskUserQuestion", request.GetProperty("tool").GetString());
        Assert.Equal("Sort order\nWhich way should the board sort?", request.GetProperty("detail").GetString());
    }

    /// <summary>Test 5: input with no usable questions shows a short line, never JSON, and still no buttons.</summary>
    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"questions":[]}""")]
    [InlineData("""{"questions":"Which way?"}""")]
    [InlineData("""{"questions":[{"header":"Sort","options":[{"label":"A"}]}]}""")]
    [InlineData("""{"questions":[{"question":"   "}]}""")]
    public async Task Input_with_no_usable_questions_shows_a_short_fallback(string input)
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", input));
        var board = await stream.BoardWhereAsync(view => asks(view).Count == 1);
        var ask = Assert.Single(asks(board));

        Assert.Equal("Claude has a question", ask.GetProperty("text").GetString());
        Assert.Empty(ask.GetProperty("buttons").EnumerateArray());
        Assert.Equal("Claude has a question", BoardStream.Session(board, "s-1")!.Value.GetProperty("request").GetProperty("detail").GetString());
    }

    /// <summary>A question with no header shows the question alone, and options without a label are left out.</summary>
    [Fact]
    public async Task A_question_with_no_header_shows_the_question_alone()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", """{"questions":[{"question":"Ship it?","options":[{"label":"Yes"},{"description":"no label"},{"label":"No"}]}]}"""));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("Ship it?", ask.GetProperty("text").GetString());
        Assert.Equal(["Yes", "No"], ask.GetProperty("options").EnumerateArray().Select(option => option.GetString()));
    }

    /// <summary>Test 6: invisible format characters in the question or its labels are shown as code points.</summary>
    [Fact]
    public async Task Invisible_characters_in_a_question_are_shown_as_code_points()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, question("s-1", """{"questions":[{"header":"Pi​ck","question":"Run ‮gnp.exe?","options":[{"label":"Ye​s"}]}]}"""));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal("Pi[U+200B]ck\nRun [U+202E]gnp.exe?", ask.GetProperty("text").GetString());
        Assert.Equal("Ye[U+200B]s", Assert.Single(ask.GetProperty("options").EnumerateArray()).GetString());
    }

    /// <summary>Another tool's ask has no options and no "more", and keeps its buttons.</summary>
    [Fact]
    public async Task Another_tools_ask_has_no_options()
    {
        var server = await startAsync();
        await using var stream = await BoardStream.OpenAsync(server);

        _ = postAskAsync(server, SessionEvents.Event("PermissionRequest", "s-1", fields: new { tool_name = "Bash", tool_input = new { command = "git status" } }));
        var ask = await openAskAsync(stream, "s-1");

        Assert.Equal(JsonValueKind.Null, ask.GetProperty("options").ValueKind);
        Assert.Equal(["allow", "deny"], ask.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()));
    }

    /// <summary>Tests 7-9: known wrapper tags are taken off a prompt as it is stored; anything else in angle brackets stays.</summary>
    [Theory]
    [InlineData("<pasted_content id=\"x\">Let's talk about it</pasted_content>", "Let's talk about it")]
    [InlineData("Look at this:\n<pasted_content id=\"c2aa\">\nThe log\n</pasted_content>\nWhy?", "Look at this:\n\nThe log\n\nWhy?")]
    [InlineData("<pasted_content>Plain</pasted_content>", "Plain")]
    // The desktop app can repeat the id on the close (seen on the T0 session, 12/9).
    [InlineData("\n\n<pasted_content id=\"8716\">\nA, with one addition.\n</pasted_content id=\"8716\">\n", "A, with one addition.")]
    [InlineData("Fix it <system-reminder>\nContext.\n</system-reminder> today", "Fix it  today")]
    [InlineData("<system-reminder>\nContext.\n</system-reminder>\nImplement issue 52", "Implement issue 52")]
    [InlineData("Use List<string> here", "Use List<string> here")]
    [InlineData("Wrap it in <T> please", "Wrap it in <T> please")]
    [InlineData("Unclosed <pasted_content id=\"x\" and more", "Unclosed <pasted_content id=\"x\" and more")]
    [InlineData("A <pasted_contents> tag", "A <pasted_contents> tag")]
    [InlineData("Half <system-reminder> with no end", "Half <system-reminder> with no end")]
    [InlineData("<artifact-view-context artifact=\"a1\">\n{\"context\":{\"mode\":\"canvas\"}}\n</artifact-view-context>\nLook at the new settings file", "Look at the new settings file")]
    [InlineData("Fix it\n<task-notification>\n<task-id>b1</task-id>\n</task-notification>", "Fix it")]
    [InlineData("Read this\n<cross-session-message from=\"local_1\">\nDone.\n</cross-session-message>", "Read this")]
    public async Task Known_wrapper_tags_are_stripped_from_a_stored_prompt(string typed, string stored)
    {
        var server = await startAsync();

        using (var posted = await SessionEvents.PostAsync(server, SessionEvents.Event("UserPromptSubmit", "s-1", fields: new { prompt = typed })))
            Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);

        await using var stream = await BoardStream.OpenAsync(server);
        Assert.Equal(stored, BoardStream.Session(await stream.NextBoardAsync(), "s-1")!.Value.GetProperty("lastPrompt").GetString());
    }

    private async Task<RunningServer> startAsync()
    {
        var server = new RunningServer();
        _servers.Add(server);
        await server.InitializeAsync();
        return server;
    }

    private static Dictionary<string, object?> question(string sessionId, string input)
    {
        var payload = SessionEvents.Event("PermissionRequest", sessionId, fields: new { tool_name = "AskUserQuestion" });
        payload["tool_input"] = JsonDocument.Parse(input).RootElement.Clone();
        return payload;
    }

    // Posts an Ask as the hook does, and waits for Wren's decision: null when it gives none.
    private static async Task<string?> postAskAsync(RunningServer server, object payload)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AsksPath}") { Content = JsonContent.Create(payload) };
        request.Headers.Host = $"localhost:{server.Port}";
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(body).RootElement.TryGetProperty("decision", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static async Task<HttpResponseMessage> answerAsync(RunningServer server, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{AnswerPath}") { Content = JsonContent.Create(body) };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await server.SendAsync(request);
    }

    private static async Task<JsonElement> openAskAsync(BoardStream stream, string sessionId)
    {
        var board = await stream.BoardWhereAsync(view => asks(view).Any(ask => ask.GetProperty("sessionId").GetString() == sessionId));
        return asks(board).Single(ask => ask.GetProperty("sessionId").GetString() == sessionId);
    }

    private static string idOf(JsonElement ask) => ask.GetProperty("id").GetString()!;

    private static IReadOnlyList<JsonElement> asks(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(repo => repo.GetProperty("asks").EnumerateArray()).ToList();
}
