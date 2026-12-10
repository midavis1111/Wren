using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Session titles (#53): a card is headed by the session's own title, the one the desktop app's session list shows with
/// its stage prefix taken off, read again on every sweep. With no record or no title it is Mike's first prompt, cut to
/// one sentence, which a later prompt never changes. The clock and the process check are swapped in, the desktop app's
/// session records sit in a test folder, and the sweep runs every 50 ms.
/// </summary>
public sealed class SessionTitleTests : IAsyncLifetime
{
    private const string Host = "local_cccc3333-0000-0000-0000-000000000003";

    private static readonly DateTimeOffset Start = new(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(Start);
    private readonly FakeLiveness _liveness = new();
    private readonly string _records = Path.Combine(Path.GetTempPath(), "wren-app-sessions", Guid.NewGuid().ToString("N"));
    private readonly List<RunningServer> _servers = [];

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        // s1 is running, outside the desktop app, unless a test says otherwise: the sweep would drop a session it can't see.
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, null)]);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
            await server.DisposeAsync();
        if (Directory.Exists(_records))
            Directory.Delete(_records, recursive: true);
    }

    /// <summary>The desktop app's title, with its stage prefix taken off, heads the card; a title with none is kept whole.</summary>
    [Theory]
    [InlineData("🟡 IP 2/7 - Wren release and dev split", "Wren release and dev split")]
    [InlineData("🟢 DONE - Skill scripts into files", "Skill scripts into files")]
    [InlineData("👀 WATCH 12/10 - Claude setup plan", "Claude setup plan")]
    [InlineData("⏸ HOLD - T0 Foundations tokens spec", "T0 Foundations tokens spec")]
    [InlineData("🙋 WAIT - Ops: AskUserQuestion cards show raw JSON", "Ops: AskUserQuestion cards show raw JSON")]
    [InlineData("Wren Coordinator", "Wren Coordinator")]
    [InlineData("Ops: app titles - and a dash", "Ops: app titles - and a dash")]
    public async Task The_desktop_apps_title_heads_the_card(string recorded, string shown)
    {
        record(Host, recorded);
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "yes, start a new session for it" }));
        await using var stream = await BoardStream.OpenAsync(server);

        var board = await stream.BoardWhereAsync(b => titleOf(b, "s1") == shown);

        Assert.Equal("yes, start a new session for it", BoardStream.Session(board, "s1")!.Value.GetProperty("lastPrompt").GetString());
    }

    /// <summary>A session renamed in the desktop app shows its new title by the next sweep.</summary>
    [Fact]
    public async Task A_renamed_session_shows_its_new_title()
    {
        record(Host, "⚪ PLAN - Ops session titles");
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Go" }));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.BoardWhereAsync(b => titleOf(b, "s1") == "Ops session titles");

        record(Host, "🟡 IP 1/6 - Ops titles and quiet tags");

        await stream.BoardWhereAsync(b => titleOf(b, "s1") == "Ops titles and quiet tags");
    }

    /// <summary>
    /// A record that won't read for a moment (the app rewriting it) leaves the card's title as it was, never its first
    /// prompt: the title Wren last read stays until a new one reads.
    /// </summary>
    [Fact]
    public async Task A_record_that_wont_read_keeps_the_last_title()
    {
        record(Host, "🟡 IP 2/7 - Ops session titles");
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Go" }));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.BoardWhereAsync(b => titleOf(b, "s1") == "Ops session titles");

        write(Host, "{ \"title\": ");
        await Task.Delay(400);

        Assert.Equal("Ops session titles", titleOf(await boardAsync(server), "s1"));
    }

    /// <summary>
    /// #60: a card that leaves the board (its process restarting when Mike clicks it) and comes back is headed by the title
    /// Wren last read, at once, even while the record won't read: never "Untitled" or its first prompt in between.
    /// </summary>
    [Fact]
    public async Task A_card_added_back_keeps_its_title()
    {
        record(Host, "🟡 IP 2/7 - Wren Coordinator");
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Go" }));
        await using var stream = await BoardStream.OpenAsync(server);
        await stream.BoardWhereAsync(b => titleOf(b, "s1") == "Wren Coordinator");

        _liveness.Report = LivenessReport.From([]);
        await stream.BoardWhereAsync(b => BoardStream.Session(b, "s1") is null);
        write(Host, "{ \"title\": ");
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Next step" }));

        Assert.Equal("Wren Coordinator", titleOf(await boardAsync(server), "s1"));
    }

    /// <summary>With no record, the title is Mike's first prompt cut to one sentence, and a later prompt never changes it.</summary>
    [Theory]
    [InlineData("Fix the walk card. It shows the whole ref.", "Fix the walk card.")]
    [InlineData("Why is the Edge empty? It was fine yesterday", "Why is the Edge empty?")]
    [InlineData("Add a little note\nto the spec", "Add a little note")]
    [InlineData("Build #53", "Build #53")]
    [InlineData("Read v1.2 of the spec first", "Read v1.2 of the spec first")]
    public async Task With_no_record_the_first_prompt_is_the_title(string first, string shown)
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = first }));
        await post(server, SessionEvents.Event("Stop", "s1", fields: new { last_assistant_message = "Done." }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "yes, start a new session for it" }));

        var session = BoardStream.Session(await boardAsync(server), "s1")!.Value;

        Assert.Equal(shown, session.GetProperty("title").GetString());
        Assert.Equal("yes, start a new session for it", session.GetProperty("lastPrompt").GetString());
    }

    /// <summary>A record with no title falls back to the first prompt too.</summary>
    [Fact]
    public async Task A_record_with_no_title_falls_back_to_the_first_prompt()
    {
        write(Host, JsonSerializer.Serialize(new { sessionId = Host, cliSessionId = "s1" }));
        _liveness.Report = LivenessReport.From([new LiveSession("s1", IdleStatus.Busy, Start, Host)]);
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Classify worktrees" }));
        await Task.Delay(300);

        Assert.Equal("Classify worktrees", titleOf(await boardAsync(server), "s1"));
    }

    /// <summary>A quiet first turn sets no title; Mike's first own prompt after it does.</summary>
    [Fact]
    public async Task A_quiet_first_turn_sets_no_title()
    {
        var server = await startAsync();
        // On the board, by a turn ending, before any prompt Wren saw.
        await post(server, SessionEvents.Stop("s1", "midavis1111/Wren", "main"));
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "<cross-session-message from=\"local_1\" from-name=\"Coordinator\">\nDone.\n</cross-session-message>" }));
        Assert.Equal(JsonValueKind.Null, BoardStream.Session(await boardAsync(server), "s1")!.Value.GetProperty("title").ValueKind);

        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Look at the walk" }));

        Assert.Equal("Look at the walk", titleOf(await boardAsync(server), "s1"));
    }

    /// <summary>A session with nothing typed yet has no title: the page says so itself.</summary>
    [Fact]
    public async Task A_session_with_no_prompt_has_no_title()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("SessionStart", "s1", fields: new { source = "startup" }));

        Assert.Equal(JsonValueKind.Null, BoardStream.Session(await boardAsync(server), "s1")!.Value.GetProperty("title").ValueKind);
    }

    /// <summary>The first prompt is saved with the board, so a restart keeps the title.</summary>
    [Fact]
    public async Task The_first_prompt_title_survives_a_restart()
    {
        var folder = RunningServer.NewDataFolder();
        var first = await startAsync(folder, keep: true);
        await post(first, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Fix the walk card. Then the strip." }));
        await post(first, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "and the Edge" }));
        await first.DisposeAsync();
        _servers.Remove(first);

        var second = await startAsync(folder);

        Assert.Equal("Fix the walk card.", titleOf(await boardAsync(second), "s1"));
    }

    /// <summary>
    /// Walk item 7: a session whose newest turn is another session's message says so (lastTurnPeer), leaving its state
    /// and Mike's last prompt as they were; Mike's next prompt clears it.
    /// </summary>
    [Fact]
    public async Task A_peer_message_as_the_newest_turn_is_marked_until_mike_types()
    {
        var server = await startAsync();
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Build #53" }));
        await post(server, SessionEvents.Event("Stop", "s1", fields: new { last_assistant_message = "Built." }));
        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = PeerMessage }));

        var marked = BoardStream.Session(await boardAsync(server), "s1")!.Value;
        Assert.True(marked.GetProperty("lastTurnPeer").GetBoolean());
        Assert.Equal("yourTurn", marked.GetProperty("state").GetString());
        Assert.Equal("Build #53", marked.GetProperty("lastPrompt").GetString());

        await post(server, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Now the walk" }));

        var cleared = BoardStream.Session(await boardAsync(server), "s1")!.Value;
        Assert.False(cleared.GetProperty("lastTurnPeer").GetBoolean());
        Assert.Equal("Now the walk", cleared.GetProperty("lastPrompt").GetString());
    }

    /// <summary>Walk item 7: the mark, behind the message's preamble too, is saved with the board.</summary>
    [Fact]
    public async Task A_peer_message_mark_survives_a_restart()
    {
        var folder = RunningServer.NewDataFolder();
        var first = await startAsync(folder, keep: true);
        await post(first, SessionEvents.Stop("s1", "midavis1111/Wren", "main"));
        await post(first, SessionEvents.Event("UserPromptSubmit", "s1", fields: new { prompt = "Another Claude session sent a message:\n" + PeerMessage }));

        var side = BoardStream.Session(await boardAsync(first), "s1")!.Value;
        Assert.True(side.GetProperty("lastTurnPeer").GetBoolean());
        Assert.Equal(JsonValueKind.Null, side.GetProperty("lastPrompt").ValueKind);
        await first.DisposeAsync();
        _servers.Remove(first);

        var second = await startAsync(folder);

        Assert.True(BoardStream.Session(await boardAsync(second), "s1")!.Value.GetProperty("lastTurnPeer").GetBoolean());
    }

    private const string PeerMessage = "<cross-session-message from=\"local_1\" from-name=\"Wren Coordinator\">\nBuild #53.\n</cross-session-message>";

    private void record(string hostSessionId, string title) =>
        write(hostSessionId, JsonSerializer.Serialize(new { sessionId = hostSessionId, cliSessionId = "s1", title }));

    private void write(string hostSessionId, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_records, "claude_profile", "claude-code-sessions", "account", "org")).FullName;
        File.WriteAllText(Path.Combine(folder, $"{hostSessionId}.json"), content);
    }

    private async Task<RunningServer> startAsync(string? dataFolder = null, bool keep = false)
    {
        var server = new RunningServer
        {
            DataFolder = dataFolder ?? RunningServer.NewDataFolder(),
            KeepDataFolder = keep,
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

    private static string? titleOf(JsonElement board, string id) =>
        BoardStream.Session(board, id) is { } session && session.TryGetProperty("title", out var title) ? title.GetString() : null;

    private static async Task post(RunningServer server, object payload)
    {
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
