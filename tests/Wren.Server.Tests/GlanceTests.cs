using System.Net;
using System.Text;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// The glance (#70): a session's current turn, read on demand from the end of its own transcript (ADR 0004), by session
/// id only. Fixture transcripts are trimmed from a real one, their text replaced; the big ones are made here.
/// </summary>
public sealed class GlanceTests : IAsyncLifetime
{
    private const string Repo = "midavis1111/Wren";
    private const string Cwd = @"D:\Work\Wren";
    private const string ToolResultMarker = "TOOL-RESULT-MARKER";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wren-tests", Guid.NewGuid().ToString("N"));
    private readonly string _projects;
    private readonly RunningServer _server;

    public GlanceTests()
    {
        _projects = Path.Combine(_root, "projects");
        _server = serverOn(RunningServer.NewDataFolder(), keep: false);
    }

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_projects);
        return _server.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        TestRepos.ForceDelete(_root);
    }

    [Fact]
    public async Task A_finished_turn_shows_its_prompt_narration_labeled_tool_rows_in_order_and_its_reply()
    {
        await sessionAsync("s-1", fixture("glance-finished.jsonl"));

        var glance = await glanceAsync("s-1");

        Assert.Equal("ok", glance.GetProperty("status").GetString());
        Assert.False(glance.GetProperty("earlierCut").GetBoolean());
        Assert.Equal(
        [
            "prompt: Add the glance endpoint.\n\nKeep it small.",
            "narration: I'll read the diff endpoint first.",
            "tool Read: src/Wren.Server/OpsEndpoints.cs",
            "narration: Found it. Now the tests.",
            "tool Bash: Run the backend tests",
            "tool PowerShell: git status --short",
            "tool Grep: FolderOf",
            "tool WebFetch: https://learn.microsoft.com/dotnet/api/system.io.filestream",
            "tool Agent: Review the glance diff",
            "tool mcp__Claude_Browser__navigate: http://localhost:5171/ops",
            "tool WebSearch: FileShare.Delete semantics",
            "tool Glob: **/*.jsonl",
            "tool Edit: notes.md",
            "tool mcp__ccd_turn__update_plan: (none)",
            "reply: All green: 3 tests pass.",
        ], describe(glance));
    }

    /// <summary>No tool result, nor anything else the feed doesn't show (thinking, a subagent's lines, reminders), is read into it.</summary>
    [Fact]
    public async Task No_tool_result_text_appears_anywhere_in_the_glance()
    {
        await sessionAsync("s-1", fixture("glance-finished.jsonl"));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var marker in new[] { ToolResultMarker, "THINKING-MARKER", "SIDECHAIN-MARKER", "META-MARKER", "REMINDER-MARKER", "ATTACHMENT-MARKER", "EARLIER-TURN-MARKER", "PLAN-MARKER", "PROMPT-MARKER", "EDIT-MARKER", "TITLE-MARKER", "NOT-JSON-MARKER" })
            Assert.DoesNotContain(marker, body);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_turn_over_100_rows_shows_its_newest_100_with_earlier_rows_cut()
    {
        var lines = new List<string> { userPrompt("Read every file.") };
        foreach (var index in Enumerable.Range(1, 150))
        {
            lines.Add(toolUse("Read", new { file_path = $@"{Cwd}\f{index}.cs" }));
            lines.Add(toolResult($"{ToolResultMarker} {index}"));
        }
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        var items = describe(glance);
        Assert.Equal(100, items.Length);
        Assert.Equal("tool Read: f51.cs", items[0]);
        Assert.Equal("tool Read: f150.cs", items[^1]);
        Assert.True(glance.GetProperty("earlierCut").GetBoolean());
        // The turn's prompt is past the 100 rows, but the header still says what it was asked (walk item 11).
        var opening = glance.GetProperty("opening");
        Assert.Equal("Read every file.", opening.GetProperty("text").GetString());
        Assert.False(opening.GetProperty("quiet").GetBoolean());
    }

    /// <summary>Walk item 11: a turn another session's message opened names it as one in its opening, past the cut too.</summary>
    [Fact]
    public async Task A_cut_turn_opened_by_another_session_s_message_has_a_quiet_opening()
    {
        var lines = new List<string> { userPrompt("An earlier turn."), assistantText("Done.", "end_turn"), userPrompt("<cross-session-message from=\"x\">Go on.</cross-session-message>") };
        foreach (var index in Enumerable.Range(1, 120))
        {
            lines.Add(toolUse("Read", new { file_path = $@"{Cwd}\f{index}.cs" }));
            lines.Add(toolResult($"{ToolResultMarker} {index}"));
        }
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.True(glance.GetProperty("earlierCut").GetBoolean());
        Assert.True(glance.GetProperty("opening").GetProperty("quiet").GetBoolean());
        Assert.Equal(JsonValueKind.Null, glance.GetProperty("opening").GetProperty("text").ValueKind);
    }

    /// <summary>A turn read whole has its prompt as its opening too; one whose prompt is past the byte bound has none.</summary>
    [Fact]
    public async Task A_whole_turn_s_opening_is_its_prompt()
    {
        await sessionAsync("s-1", transcriptOf([userPrompt("Fix the report."), assistantText("On it.")]));

        var glance = await glanceAsync("s-1");

        Assert.Equal("Fix the report.", glance.GetProperty("opening").GetProperty("text").GetString());
    }

    /// <summary>
    /// A transcript of several MB: the read starts partway through a line, which is dropped, and a ~600 KB line is
    /// skipped unread, yet the turn comes back whole.
    /// </summary>
    [Fact]
    public async Task A_multi_MB_transcript_with_a_partial_first_line_and_an_oversized_line_still_returns_the_turn()
    {
        var lines = new List<string> { userPrompt("An old turn."), toolUse("Bash", new { command = "old", description = "Old command" }) };
        // About 6 MB of an earlier turn's tool results, so the read window starts partway through one of them.
        foreach (var index in Enumerable.Range(1, 600))
            lines.Add(toolResult($"{ToolResultMarker} {index} {new string('x', 10_000 + index)}"));
        lines.Add(assistantText("EARLIER-TURN-MARKER", "end_turn"));
        lines.Add(userPrompt("Find the slow query."));
        lines.Add(assistantText("Looking at the query log."));
        lines.Add(assistantText("OVERSIZED-MARKER " + new string('y', 600 * 1024)));
        lines.Add(toolUse("Grep", new { pattern = "SELECT \\*" }));
        lines.Add(toolResult(ToolResultMarker));
        lines.Add(assistantText("Found it: the report query.", "end_turn"));
        var path = transcriptOf(lines);
        Assert.True(new FileInfo(path).Length > 6_000_000);
        await sessionAsync("s-1", path);

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();
        var glance = JsonSerializer.Deserialize<JsonElement>(body);

        Assert.Equal("ok", glance.GetProperty("status").GetString());
        Assert.False(glance.GetProperty("earlierCut").GetBoolean());
        Assert.Equal(
            ["prompt: Find the slow query.", "narration: Looking at the query log.", "tool Grep: SELECT \\*", "reply: Found it: the report query."],
            describe(glance));
        Assert.DoesNotContain("OVERSIZED-MARKER", body);
    }

    /// <summary>A turn whose prompt lies further back than the byte bound comes back with what the bound reached, cut.</summary>
    [Fact]
    public async Task A_turn_whose_prompt_is_past_the_byte_bound_comes_back_cut()
    {
        var lines = new List<string> { userPrompt("Start the long job."), assistantText("Working.") };
        foreach (var index in Enumerable.Range(1, 600))
            lines.Add(toolResult($"{ToolResultMarker} {index} {new string('x', 10_000)}"));
        lines.Add(assistantText("Still working."));
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal("ok", glance.GetProperty("status").GetString());
        Assert.True(glance.GetProperty("earlierCut").GetBoolean());
        Assert.Equal(["narration: Still working."], describe(glance));
        Assert.Equal(JsonValueKind.Null, glance.GetProperty("opening").ValueKind);
    }

    /// <summary>
    /// A path that isn't a full path to a .jsonl inside the projects folder is never read, though each of these files
    /// would read as a whole turn; so is a session whose events sent no path, or a path to no file.
    /// </summary>
    [Theory]
    [InlineData("outside")]
    [InlineData("sibling")]
    [InlineData("dot-dot")]
    [InlineData("not-jsonl")]
    [InlineData("relative")]
    [InlineData("missing")]
    [InlineData("none")]
    public async Task A_transcript_path_wren_may_not_read_is_unreadable(string kind)
    {
        var inside = fixture("glance-finished.jsonl");
        string? path = kind switch
        {
            "outside" => copyTo(inside, Path.Combine(_root, "elsewhere", "s-1.jsonl")),
            "sibling" => copyTo(inside, Path.Combine(_root, "projects-other", "x", "s-1.jsonl")),
            "dot-dot" => Path.Combine(_projects, "x", "..", "..", Path.GetFileName(copyTo(inside, Path.Combine(_root, "s-1.jsonl")))),
            "not-jsonl" => copyTo(inside, Path.Combine(_projects, "x", "s-1.txt")),
            "relative" => Path.Combine("D--Work-Wren", Path.GetFileName(inside)),
            "missing" => Path.Combine(_projects, "x", "no-such.jsonl"),
            _ => null,
        };
        await sessionAsync("s-1", path);

        var glance = await glanceAsync("s-1");

        Assert.Equal("unreadable", glance.GetProperty("status").GetString());
        Assert.Empty(glance.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_transcript_with_nothing_wren_understands_is_unreadable()
    {
        await sessionAsync("s-1", transcriptOf(["not json", """{"type":"queue-operation","operation":"enqueue"}""", """{"type":"cost-state","totalCostUSD":1}"""]));

        var glance = await glanceAsync("s-1");

        Assert.Equal("unreadable", glance.GetProperty("status").GetString());
        Assert.Empty(glance.GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("/api/ops/glance?session=no-such-session")]
    [InlineData("/api/ops/glance?session=")]
    [InlineData("/api/ops/glance")]
    public async Task An_unknown_session_gets_404(string url)
    {
        await sessionAsync("s-1", fixture("glance-finished.jsonl"));

        using var response = await getAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A page names a session, never a path: a path it sends is ignored.</summary>
    [Fact]
    public async Task A_page_cannot_name_a_path()
    {
        await sessionAsync("s-1", fixture("glance-midturn.jsonl"));
        var other = fixture("glance-finished.jsonl", "other");
        var query = $"path={Uri.EscapeDataString(other)}&transcript_path={Uri.EscapeDataString(other)}";

        var glance = JsonSerializer.Deserialize<JsonElement>(await (await getAsync($"/api/ops/glance?session=s-1&{query}")).Content.ReadAsStringAsync());
        using var unknown = await getAsync($"/api/ops/glance?session=no-such-session&{query}");

        Assert.Equal("prompt: Run the whole suite in the background.", describe(glance)[0]);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>A quiet turn's prompt (here another session's message) is named, never shown raw.</summary>
    [Fact]
    public async Task A_quiet_turn_s_prompt_is_quiet_with_no_text()
    {
        await sessionAsync("s-1", fixture("glance-quiet.jsonl"));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();
        var glance = JsonSerializer.Deserialize<JsonElement>(body);

        Assert.Equal(
            ["prompt (quiet): (none)", "narration: Checking the board.", "tool Read: docs/board.md", "reply: The board is fine."],
            describe(glance));
        Assert.DoesNotContain("PEER-MARKER", body);
        Assert.DoesNotContain("EARLIER-TURN-MARKER", body);
    }

    [Fact]
    public async Task A_quiet_turn_that_has_only_just_begun_is_its_prompt_alone()
    {
        var lines = File.ReadAllLines(fixturePath("glance-quiet.jsonl")).Take(5).ToList();
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal(["prompt (quiet): (none)"], describe(glance));
        Assert.False(glance.GetProperty("earlierCut").GetBoolean());
    }

    /// <summary>A background task's notice that arrives mid-turn, after a tool result, is part of the turn and doesn't open one.</summary>
    [Fact]
    public async Task A_task_notification_mid_turn_does_not_cut_the_turn()
    {
        await sessionAsync("s-1", fixture("glance-midturn.jsonl"));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();
        var glance = JsonSerializer.Deserialize<JsonElement>(body);

        Assert.Equal(
            ["prompt: Run the whole suite in the background.", "tool Bash: Start the suite", "reply: The suite passed."],
            describe(glance));
        Assert.DoesNotContain("NOTICE-MARKER", body);
    }

    [Fact]
    public async Task A_slash_command_prompt_shows_as_the_command_and_its_args()
    {
        var command = "<command-name>/goal</command-name>\n            <command-message>goal</command-message>\n            <command-args>Finish the keybinds</command-args>";
        await sessionAsync("s-1", transcriptOf([userPrompt(command), assistantText("On it.")]));

        var glance = await glanceAsync("s-1");

        Assert.Equal(["prompt: /goal Finish the keybinds", "narration: On it."], describe(glance));
    }

    /// <summary>
    /// Output Claude Code writes as plain user lines (a local command's stdout and caveat, a ! command's input and
    /// output, a compaction summary) is never Mike's prompt, and its text never shows (review finding 1).
    /// </summary>
    [Theory]
    [InlineData("<local-command-stdout>OUTPUT-MARKER</local-command-stdout>")]
    [InlineData("<local-command-stderr>OUTPUT-MARKER</local-command-stderr>")]
    [InlineData("<local-command-caveat>Caveat OUTPUT-MARKER</local-command-caveat>")]
    [InlineData("<bash-input>OUTPUT-MARKER</bash-input>")]
    [InlineData("<bash-stdout>OUTPUT-MARKER</bash-stdout><bash-stderr></bash-stderr>")]
    [InlineData("compact")]
    public async Task Command_output_and_a_compaction_summary_are_never_the_prompt(string text)
    {
        var output = text == "compact"
            ? line(new { type = "user", isCompactSummary = true, message = new { role = "user", content = "This session is being continued. OUTPUT-MARKER" }, cwd = Cwd })
            : userPrompt(text);
        await sessionAsync("s-1", transcriptOf([userPrompt("Fix the report."), assistantText("Fixed it.", "end_turn"), output]));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(["prompt: Fix the report.", "reply: Fixed it."], describe(JsonSerializer.Deserialize<JsonElement>(body)));
        Assert.DoesNotContain("OUTPUT-MARKER", body);
    }

    /// <summary>A line with a lone surrogate escape (text cut mid-emoji) is skipped, not a failed glance (review finding 2).</summary>
    [Fact]
    public async Task A_line_with_a_lone_surrogate_is_skipped()
    {
        var broken = assistantText("SURROGATE").Replace("SURROGATE", "cut \\ud83d here");
        await sessionAsync("s-1", transcriptOf([userPrompt("Fix the report."), broken, assistantText("Fixed it.", "end_turn")]));

        var glance = await glanceAsync("s-1");

        Assert.Equal(["prompt: Fix the report.", "reply: Fixed it."], describe(glance));
    }

    /// <summary>
    /// "[Request interrupted by user]" ends a turn: it is never shown as Mike's prompt, and a quiet prompt after it opens
    /// the next turn (review finding 5).
    /// </summary>
    [Fact]
    public async Task An_interrupt_ends_a_turn_and_is_never_the_prompt()
    {
        var interrupt = line(new { type = "user", message = new { role = "user", content = new object[] { new { type = "text", text = "[Request interrupted by user]" } } }, cwd = Cwd });
        await sessionAsync("s-1", transcriptOf([userPrompt("Fix the report."), toolUse("Read", new { file_path = @"D:\Work\Wren\a.cs" }), interrupt]));

        Assert.Equal(["prompt: Fix the report.", @"tool Read: a.cs"], describe(await glanceAsync("s-1")));

        var peer = userPrompt("<cross-session-message from=\"x\">PEER-MARKER</cross-session-message>");
        await sessionAsync("s-2", transcriptOf([userPrompt("Fix the report."), toolUse("Read", new { file_path = @"D:\Work\Wren\a.cs" }), interrupt, peer, assistantText("Checking.")]));

        Assert.Equal(["prompt (quiet): (none)", "narration: Checking."], describe(await glanceAsync("s-2")));
    }

    /// <summary>
    /// Stuck (#72): the running command's usual time is the median of its earlier runs in the transcript (the tool and
    /// the command's first two words), timed from each tool_use to its result.
    /// </summary>
    [Fact]
    public async Task The_running_command_s_usual_time_is_the_median_of_its_earlier_runs()
    {
        var start = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        var lines = new List<string> { userPrompt("An earlier turn.") };
        lines.AddRange(commandRun("dotnet test Wren.slnx", start, 60));
        lines.AddRange(commandRun("dotnet build Wren.slnx", start.AddMinutes(5), 900));
        lines.AddRange(commandRun("dotnet test tests/A", start.AddMinutes(30), 180));
        lines.Add(assistantText("Done.", "end_turn"));
        lines.Add(userPrompt("Run the tests again."));
        lines.AddRange(commandRun("dotnet  test --filter X", start.AddMinutes(40), 120));
        lines.Add(toolUse("Bash", new { command = "dotnet test Wren.slnx" }, "toolu_running", start.AddMinutes(50)));
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal(120, glance.GetProperty("usualSeconds").GetInt32());
        var running = glance.GetProperty("items").EnumerateArray().Last();
        Assert.False(running.GetProperty("done").GetBoolean());
        Assert.Equal(start.AddMinutes(50), running.GetProperty("at").GetDateTimeOffset());
    }

    /// <summary>D1: with fewer than 3 earlier runs there is no usual time at all; stuck then rests on the quiet time alone.</summary>
    [Fact]
    public async Task A_command_with_fewer_than_three_earlier_runs_has_no_usual_time()
    {
        var start = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        var lines = new List<string> { userPrompt("Run them.") };
        lines.AddRange(commandRun("npm test --prefix web", start, 20));
        lines.AddRange(commandRun("npm test --prefix web", start.AddMinutes(1), 30));
        lines.Add(toolUse("Bash", new { command = "npm test --prefix web" }, "toolu_running", start.AddMinutes(2)));
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal(JsonValueKind.Null, glance.GetProperty("usualSeconds").ValueKind);
        Assert.False(glance.GetProperty("items").EnumerateArray().Last().GetProperty("done").GetBoolean());
    }

    /// <summary>A turn with no tool still running has no usual time: nothing can be stuck.</summary>
    [Fact]
    public async Task A_turn_with_nothing_running_has_no_usual_time()
    {
        var start = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        var lines = new List<string> { userPrompt("Run them.") };
        lines.AddRange(commandRun("npm test --prefix web", start, 20));
        lines.Add(assistantText("All pass.", "end_turn"));
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal(JsonValueKind.Null, glance.GetProperty("usualSeconds").ValueKind);
        Assert.True(glance.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("kind").GetString() == "tool").GetProperty("done").GetBoolean());
    }

    /// <summary>
    /// How long with no new rows before a running tool counts as stuck: 10 minutes by default, sent in seconds. The minutes
    /// setting changes it; the seconds setting, for a walk that can't wait minutes (20 seconds), wins over both.
    /// </summary>
    [Theory]
    [InlineData(null, null, 600)]
    [InlineData("25", null, 1500)]
    [InlineData(null, "20", 20)]
    [InlineData("25", "20", 20)]
    [InlineData("0", "-5", 600)]
    public async Task The_quiet_time_is_ten_minutes_by_default_and_follows_the_settings(string? minutes, string? seconds, int expected)
    {
        var other = new RunningServer
        {
            DataFolder = RunningServer.NewDataFolder(),
            Configure = builder =>
            {
                builder.Configuration["Wren:Ops:ProjectsFolder"] = _projects;
                if (minutes is not null)
                    builder.Configuration["Wren:Ops:GlanceQuietMinutes"] = minutes;
                if (seconds is not null)
                    builder.Configuration["Wren:Ops:GlanceQuietSeconds"] = seconds;
            },
        };
        await other.InitializeAsync();
        try
        {
            await sessionAsync(other, "s-1", fixture("glance-midturn.jsonl"));
            using var response = await other.GetAsync("/api/ops/glance?session=s-1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
            var glance = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert.Equal(expected, glance.GetProperty("quietSeconds").GetInt32());
            Assert.False(glance.TryGetProperty("quietMinutes", out _));
        }
        finally
        {
            await other.DisposeAsync();
        }
    }

    /// <summary>
    /// The walk's stuck case (#77): a real transcript with a command running and no earlier runs of it has no usual time,
    /// and the quiet seconds come through, so the glance turns amber on no new rows alone.
    /// </summary>
    [Fact]
    public async Task A_walk_host_with_20_quiet_seconds_sends_them_with_no_usual_time_for_a_new_command()
    {
        var other = new RunningServer
        {
            DataFolder = RunningServer.NewDataFolder(),
            Configure = builder =>
            {
                builder.Configuration["Wren:Ops:ProjectsFolder"] = _projects;
                builder.Configuration["Wren:Ops:GlanceQuietSeconds"] = "20";
            },
        };
        await other.InitializeAsync();
        try
        {
            var start = DateTimeOffset.UtcNow.AddSeconds(-45);
            await sessionAsync(other, "s-1", transcriptOf([userPrompt("Run the suite."), toolUse("Bash", new { command = "dotnet test Wren.slnx" }, "toolu_running", start)]));
            using var response = await other.GetAsync("/api/ops/glance?session=s-1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
            var glance = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert.Equal(20, glance.GetProperty("quietSeconds").GetInt32());
            Assert.Equal(JsonValueKind.Null, glance.GetProperty("usualSeconds").ValueKind);
            var running = glance.GetProperty("items").EnumerateArray().Last();
            Assert.False(running.GetProperty("done").GetBoolean());
            Assert.Equal(start, running.GetProperty("at").GetDateTimeOffset());
        }
        finally
        {
            await other.DisposeAsync();
        }
    }

    /// <summary>
    /// The mask (#74): every known secret shape is masked in the prompt, narration, tool-row labels and the reply before it
    /// leaves Wren, kept to its first few characters and dots.
    /// </summary>
    [Fact]
    public async Task Each_known_secret_shape_is_masked_everywhere_the_glance_sends_text()
    {
        const string gitHub = "ghp_x4Kq8T2mVn7Lr9Pz3Wc5Yb1Hd6Jf0Gs4Ae8U";
        const string pat = "github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz";
        const string aws = "AKIAIOSFODNN7EXAMPLE";
        const string bearer = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJtaWtlIn0.c2lnbmF0dXJl";
        var lines = new List<string>
        {
            userPrompt("Sign in with password=Hunter2Hunter2 and carry on."),
            assistantText($"Pulling with the token from .env ({gitHub}) was refused."),
            toolUse("Bash", new { command = $"curl -H \"Authorization: Bearer {bearer}\" https://api.example.com" }),
            toolUse("Bash", new { command = "aws s3 ls", description = $"List buckets as {aws}" }),
            toolUse("Read", new { file_path = $@"{Cwd}\notes-{gitHub}.md" }),
            assistantText($"Done. The fine-grained token {pat} still works; PWD: s3cretValue9", "end_turn"),
        };
        await sessionAsync("s-1", transcriptOf(lines));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();
        var glance = JsonSerializer.Deserialize<JsonElement>(body);

        foreach (var secret in new[] { gitHub, pat, aws, bearer, "Hunter2Hunter2", "s3cretValue9", gitHub[6..], aws[6..], bearer[2..] })
            Assert.DoesNotContain(secret, body);
        var shown = string.Join("\n", describe(glance));
        Assert.Contains("password=Hu••••••••", shown);
        Assert.Contains("ghp_x4••••••••", shown);
        Assert.Contains("Bearer ey••••••••", shown);
        Assert.Contains("AKIAIO••••••••", shown);
        Assert.Contains("github_pat_11••••••••", shown);
        Assert.Contains("PWD: s3••••••••", shown);
    }

    /// <summary>The words alone (password, token, bearer, a bare AKIA) are not secrets, and are sent as they are.</summary>
    [Fact]
    public async Task Text_without_secrets_is_sent_as_it_is()
    {
        await sessionAsync("s-1", transcriptOf([userPrompt("Fix the password reset page and the token refresh."), assistantText("The bearer of bad news: AKIA is a prefix.", "end_turn")]));

        var glance = await glanceAsync("s-1");

        Assert.Equal(["prompt: Fix the password reset page and the token refresh.", "reply: The bearer of bad news: AKIA is a prefix."], describe(glance));
    }

    /// <summary>Can't-read (#74): a transcript another program holds locked is unreadable, never an empty feed.</summary>
    [Fact]
    public async Task A_locked_transcript_is_unreadable()
    {
        var path = fixture("glance-finished.jsonl");
        await sessionAsync("s-1", path);

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var glance = await glanceAsync("s-1");

            Assert.Equal("unreadable", glance.GetProperty("status").GetString());
            Assert.Empty(glance.GetProperty("items").EnumerateArray());
        }
    }

    /// <summary>Line types Wren doesn't know, mixed in with ones it does, are skipped: the known ones still show.</summary>
    [Fact]
    public async Task Unknown_line_types_among_known_ones_still_show_the_known_ones()
    {
        await sessionAsync("s-1", transcriptOf(
        [
            """{"type":"mystery-line","payload":{"what":"MYSTERY-MARKER"}}""",
            userPrompt("Fix the report."),
            """{"type":"progress","data":{"text":"MYSTERY-MARKER"}}""",
            assistantText("Reading it."),
            """{"type":"user","message":{"role":"user","content":42}}""",
            """{"type":"assistant","message":"MYSTERY-MARKER"}""",
            assistantText("Fixed it.", "end_turn"),
        ]));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(["prompt: Fix the report.", "narration: Reading it.", "reply: Fixed it."], describe(JsonSerializer.Deserialize<JsonElement>(body)));
        Assert.DoesNotContain("MYSTERY-MARKER", body);
    }

    /// <summary>The Test page can make a simulated session's glance can't-read, so the walk can shoot it (#74).</summary>
    [Fact]
    public async Task The_test_page_can_make_a_simulated_session_s_glance_unreadable()
    {
        using (var on = await sendAsync(HttpMethod.Put, "/api/test/mode", new { on = true }))
            Assert.True(on.IsSuccessStatusCode);
        using (var started = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        using (var second = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);

        using (var unreadable = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-glance-unreadable" }))
            Assert.Equal(HttpStatusCode.NoContent, unreadable.StatusCode);

        var newest = await glanceAsync("sim-0002");
        Assert.Equal("unreadable", newest.GetProperty("status").GetString());
        Assert.Empty(newest.GetProperty("items").EnumerateArray());
        Assert.Equal("ok", (await glanceAsync("sim-0001")).GetProperty("status").GetString());

        // A reset forgets it: the next sim-0002 reads again.
        using (var reset = await sendAsync(HttpMethod.Post, "/api/test/reset"))
            Assert.True(reset.IsSuccessStatusCode);
        using (var again = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        using (var twice = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, twice.StatusCode);
        Assert.Equal("ok", (await glanceAsync("sim-0002")).GetProperty("status").GetString());
    }

    /// <summary>
    /// A subagent (#75) is one tool row with its description: not done while it runs, done once its result is in. Its own
    /// lines (a sidechain) never show.
    /// </summary>
    [Fact]
    public async Task A_subagent_is_one_row_with_its_description_not_done_while_it_runs()
    {
        var start = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        var sidechain = line(new
        {
            isSidechain = true,
            type = "assistant",
            message = new { id = "msg_s", type = "message", role = "assistant", content = new object[] { new { type = "text", text = "SIDECHAIN-MARKER" } }, stop_reason = "tool_use" },
            cwd = Cwd,
        });
        var lines = new List<string>
        {
            userPrompt("Coordinate the work."),
            toolUse("Agent", new { description = "Review the glance diff", prompt = "PROMPT-MARKER", subagent_type = "general-purpose" }, "toolu_review", start),
            toolResult(ToolResultMarker, "toolu_review", start.AddMinutes(3)),
            toolUse("Agent", new { description = "Draw Q1 pop-up prototypes", prompt = "PROMPT-MARKER" }, "toolu_draw", start.AddMinutes(4)),
            sidechain,
        };
        await sessionAsync("s-1", transcriptOf(lines));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();
        var glance = JsonSerializer.Deserialize<JsonElement>(body);

        Assert.Equal(["prompt: Coordinate the work.", "tool Agent: Review the glance diff", "tool Agent: Draw Q1 pop-up prototypes"], describe(glance));
        var rows = glance.GetProperty("items").EnumerateArray().Skip(1).Select(item => item.GetProperty("done").GetBoolean()).ToArray();
        Assert.Equal([true, false], rows);
        Assert.DoesNotContain("SIDECHAIN-MARKER", body);
        Assert.DoesNotContain("PROMPT-MARKER", body);
    }

    /// <summary>
    /// Review findings 1, 2 and 5: prefixed names (DB_PASSWORD, OPENAI_API_KEY), JSON keys, quoted values with spaces,
    /// and a token the 200-character label limit cuts are all masked.
    /// </summary>
    [Theory]
    [InlineData("DB_PASSWORD=hunter2hunter", "hunter2hunter")]
    [InlineData("PGPASSWORD=hunter2hunter", "hunter2hunter")]
    [InlineData("OPENAI_API_KEY=sk-abcdefghijklmnop", "abcdefghijklmnop")]
    [InlineData("AWS_SECRET_ACCESS_KEY=wJalrXUtnFEMIK7MDENG", "alrXUtnFEMIK7MDENG")]
    [InlineData("GITHUB_TOKEN=abcdef0123456789", "cdef0123456789")]
    [InlineData("{\"password\": \"hunter2hunter\"}", "hunter2hunter")]
    [InlineData("\"api_key\":\"abc123abc123\"", "c123abc123")]
    [InlineData("password=\"correct horse battery\"", "horse battery")]
    public async Task Prefixed_json_and_quoted_secrets_are_masked(string secret, string hidden)
    {
        await sessionAsync("s-1", transcriptOf([userPrompt("Go."), assistantText($"Using {secret} now.", "end_turn")]));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain(hidden, body);
        Assert.Contains("••••••••", body);
    }

    [Fact]
    public async Task A_token_cut_by_the_label_limit_is_still_masked()
    {
        // The 199 characters kept before the "…" end 8 characters into the token.
        var command = new string('x', 186) + " ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        await sessionAsync("s-1", transcriptOf([userPrompt("Go."), toolUse("Bash", new { command })]));

        using var response = await getAsync("/api/ops/glance?session=s-1");
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("cdefgh", body);
    }

    /// <summary>Review finding 3: a long command running beside a quicker tool that has finished is still the one running.</summary>
    [Fact]
    public async Task A_command_running_beside_a_finished_tool_still_has_its_usual_time()
    {
        var start = DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        var lines = new List<string> { userPrompt("Run them.") };
        lines.AddRange(commandRun("npm test --prefix web", start, 60));
        lines.AddRange(commandRun("npm test --prefix web", start.AddMinutes(2), 60));
        lines.AddRange(commandRun("npm test --prefix web", start.AddMinutes(4), 60));
        lines.Add(toolUse("Bash", new { command = "npm test --prefix web" }, "toolu_long", start.AddMinutes(6)));
        lines.Add(toolUse("Read", new { file_path = $@"{Cwd}\a.cs" }, "toolu_read", start.AddMinutes(6)));
        lines.Add(toolResult(ToolResultMarker, "toolu_read", start.AddMinutes(6)));
        await sessionAsync("s-1", transcriptOf(lines));

        var glance = await glanceAsync("s-1");

        Assert.Equal(60, glance.GetProperty("usualSeconds").GetInt32());
    }

    [Fact]
    public async Task A_simulated_session_in_test_mode_gets_the_sample_turn()
    {
        using (var on = await sendAsync(HttpMethod.Put, "/api/test/mode", new { on = true }))
            Assert.True(on.IsSuccessStatusCode);
        using (var started = await sendAsync(HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);

        var glance = await glanceAsync("sim-0001");

        Assert.Equal("ok", glance.GetProperty("status").GetString());
        var sample = SimulatedGlance.At(DateTimeOffset.UtcNow, 600);
        Assert.Equal(sample.Items.Count, glance.GetProperty("items").GetArrayLength());
        Assert.Equal("prompt: " + sample.Items[0].Text, describe(glance)[0]);
        Assert.Equal(sample.Items[0].Text, glance.GetProperty("opening").GetProperty("text").GetString());
        Assert.Equal(120, glance.GetProperty("usualSeconds").GetInt32());
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("none")]
    [InlineData(null)]
    public async Task The_glance_refuses_cross_origin_requests(string? site)
    {
        await sessionAsync("s-1", fixture("glance-finished.jsonl"));

        using var response = await _server.GetAsync("/api/ops/glance?session=s-1", configure: request =>
        {
            if (site is not null)
                request.Headers.Add("Sec-Fetch-Site", site);
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>The transcript path a session's events sent is saved with the board, so its glance still reads after a restart.</summary>
    [Fact]
    public async Task A_session_s_transcript_path_survives_a_restart()
    {
        var dataFolder = RunningServer.NewDataFolder();
        var path = fixture("glance-midturn.jsonl");
        var first = serverOn(dataFolder, keep: true);
        await first.InitializeAsync();
        try
        {
            await sessionAsync(first, "s-1", path);
        }
        finally
        {
            await first.DisposeAsync();
        }

        var second = serverOn(dataFolder, keep: false);
        await second.InitializeAsync();
        try
        {
            using var response = await second.GetAsync("/api/ops/glance?session=s-1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
            var glance = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert.Equal("ok", glance.GetProperty("status").GetString());
            Assert.Equal("prompt: Run the whole suite in the background.", describe(glance)[0]);
        }
        finally
        {
            await second.DisposeAsync();
        }
    }

    private RunningServer serverOn(string dataFolder, bool keep) => new()
    {
        DataFolder = dataFolder,
        KeepDataFolder = keep,
        Configure = builder => builder.Configuration["Wren:Ops:ProjectsFolder"] = _projects,
    };

    // The fixture, copied where Claude Code keeps transcripts: a project folder under the projects folder.
    private string fixture(string name, string session = "s-1") =>
        copyTo(fixturePath(name), Path.Combine(_projects, "D--Work-Wren", $"{session}-{Guid.NewGuid():N}.jsonl"));

    private static string fixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string copyTo(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
        return to;
    }

    // A transcript of these lines in the projects folder.
    private string transcriptOf(IEnumerable<string> lines)
    {
        var path = Path.Combine(_projects, "D--Work-Wren", $"{Guid.NewGuid():N}.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(lines.Select(line => line + "\n")), new UTF8Encoding(false));
        return path;
    }

    private static string line(object value) => JsonSerializer.Serialize(value);

    private static string userPrompt(string text) => line(new
    {
        parentUuid = (string?)null,
        isSidechain = false,
        type = "user",
        message = new { role = "user", content = text },
        uuid = Guid.NewGuid().ToString(),
        cwd = Cwd,
        sessionId = "s-1",
    });

    private static string assistantText(string text, string stop = "tool_use") => line(new
    {
        isSidechain = false,
        type = "assistant",
        message = new { id = "msg_x", type = "message", role = "assistant", content = new object[] { new { type = "text", text } }, stop_reason = stop },
        uuid = Guid.NewGuid().ToString(),
        cwd = Cwd,
        sessionId = "s-1",
    });

    private static string toolUse(string name, object input, string id = "toolu_x", DateTimeOffset? at = null) => line(new
    {
        isSidechain = false,
        type = "assistant",
        message = new { id = "msg_x", type = "message", role = "assistant", content = new object[] { new { type = "tool_use", id, name, input } }, stop_reason = "tool_use" },
        uuid = Guid.NewGuid().ToString(),
        timestamp = at,
        cwd = Cwd,
        sessionId = "s-1",
    });

    private static string toolResult(string text, string id = "toolu_x", DateTimeOffset? at = null) => line(new
    {
        isSidechain = false,
        type = "user",
        message = new { role = "user", content = new object[] { new { tool_use_id = id, type = "tool_result", content = text } } },
        uuid = Guid.NewGuid().ToString(),
        timestamp = at,
        cwd = Cwd,
        sessionId = "s-1",
    });

    // A command run that took this many seconds, starting at the given time: its tool_use and its result.
    private static IEnumerable<string> commandRun(string command, DateTimeOffset start, int seconds)
    {
        var id = "toolu_" + Guid.NewGuid().ToString("N");
        yield return toolUse("Bash", new { command }, id, start);
        yield return toolResult(ToolResultMarker, id, start.AddSeconds(seconds));
    }

    // A session on the real board whose hook events sent this transcript path (none when null).
    private Task sessionAsync(string sessionId, string? transcriptPath) => sessionAsync(_server, sessionId, transcriptPath);

    private static async Task sessionAsync(RunningServer server, string sessionId, string? transcriptPath)
    {
        var payload = SessionEvents.Event("UserPromptSubmit", sessionId, Repo, "ops-glance", new { prompt = "Build it" });
        payload["cwd"] = Cwd;
        if (transcriptPath is null)
            payload.Remove("transcript_path");
        else
            payload["transcript_path"] = transcriptPath;
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // Each item as one line: its kind, a tool row's tool, and its label or text.
    private static string[] describe(JsonElement glance) =>
    [
        .. glance.GetProperty("items").EnumerateArray().Select(item =>
        {
            var kind = item.GetProperty("kind").GetString();
            string? text(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            return kind switch
            {
                "tool" => $"tool {text("tool")}: {text("label") ?? "(none)"}",
                "prompt" when item.GetProperty("quiet").GetBoolean() => $"prompt (quiet): {text("text") ?? "(none)"}",
                _ => $"{kind}: {text("text")}",
            };
        }),
    ];

    private async Task<JsonElement> glanceAsync(string sessionId)
    {
        using var response = await getAsync($"/api/ops/glance?session={Uri.EscapeDataString(sessionId)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> sendAsync(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{_server.Port}{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (body is not null)
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return await _server.SendAsync(request);
    }

    // A GET as Wren's own page sends it.
    private Task<HttpResponseMessage> getAsync(string path) =>
        _server.GetAsync(path, configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
}
