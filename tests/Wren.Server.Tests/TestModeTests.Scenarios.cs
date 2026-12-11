using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, the path of work and scenarios (#41): the path event moves a simulated branch one step per press, and
/// each scenario is started through the test API and plays on the server's clock, which these tests move by hand.
/// Read back as a page would read it: the board stream, and the test API's own answer.
/// </summary>
public sealed partial class TestModeTests
{
    private const string Inventory = "laurens-hope/laurens-hope-inventory";
    private const string Site = "laurens-hope/laurens-hope-site";
    private const string MorningWord = "midavis1111/MorningWord";
    private const string NeverDeploys = "midavis1111/Wren";
    private const string StagingPipeline = "laurens-hope-inventory-admin-deploy-staging";
    private const string MorningWordPipeline = "morningword-deploy-main";

    private static readonly string[] Scenarios = ["busy-afternoon", "quiet-morning", "deploy-to-live", "bad-day", "edge-working", "edge-failed-and-waiting", "new-ask-while-two-wait", "walk-round", "beanstalk-deploy", "deploys-busy", "deploys-later", "deploys-every-state"];

    /// <summary>The path event is in the catalog under Path of work, in Ops; with no branch on this PC it can't apply.</summary>
    [Fact]
    public async Task The_catalog_lists_the_path_event_which_needs_a_branch()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var group = Assert.Single(ops.GetProperty("groups").EnumerateArray(), candidate => candidate.GetProperty("name").GetString() == "Path of work");
        var entry = Assert.Single(group.GetProperty("events").EnumerateArray());

        Assert.Equal("path-advances", entry.GetProperty("id").GetString());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString()));
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "path-advances"));
    }

    /// <summary>
    /// The Lauren's Hope shape, master to staging to production: each press moves the branch one step. Pushed with its
    /// own CI run, which passes; merged to master, where a run builds it; then to staging and to production, each
    /// deployed by its pipeline, production's after its approval. Then it has nowhere left to go.
    /// </summary>
    [Fact]
    public async Task Each_press_moves_a_branch_one_step_along_the_laurens_hope_path()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await fireAsync(server, "git-unpushed");
        const string branch = "issue-142";

        var pushed = await pressPathAsync(server, Inventory, branch);
        Assert.Equal(0, pushed.Folder.GetProperty("unpushed").GetInt32());
        Assert.Equal(0, pushed.Folder.GetProperty("uncommitted").GetInt32());
        Assert.True(pushed.Folder.GetProperty("ahead").GetInt32() > 0);
        Assert.Empty(pushed.MergedInto);
        Assert.Equal([branch], pushed.Running);

        var passed = await pressPathAsync(server, Inventory, branch);
        Assert.Empty(passed.Running);
        Assert.Equal([branch], passed.Passed);

        var onMaster = await pressPathAsync(server, Inventory, branch);
        Assert.Equal(["master"], onMaster.MergedInto);
        Assert.Equal(0, onMaster.Folder.GetProperty("ahead").GetInt32());
        Assert.Equal(["master"], onMaster.Running);
        Assert.Empty(onMaster.Pipelines);

        var built = await pressPathAsync(server, Inventory, branch);
        Assert.Empty(built.Running);
        Assert.Contains("master", built.Passed);

        var onStaging = await pressPathAsync(server, Inventory, branch);
        Assert.Equal(["master", "staging"], onStaging.MergedInto);
        Assert.Equal("running", onStaging.Pipelines[StagingPipeline]);

        var staged = await pressPathAsync(server, Inventory, branch);
        Assert.Equal("succeeded", staged.Pipelines[StagingPipeline]);
        Assert.Equal(["master", "staging"], staged.MergedInto);

        var onProduction = await pressPathAsync(server, Inventory, branch);
        Assert.Equal(["master", "staging", "production"], onProduction.MergedInto);
        Assert.Equal("running", onProduction.Pipelines[ProductionPipeline]);

        var held = await pressPathAsync(server, Inventory, branch);
        Assert.Equal("waiting", held.Pipelines[ProductionPipeline]);

        var live = await pressPathAsync(server, Inventory, branch);
        Assert.Equal("succeeded", live.Pipelines[ProductionPipeline]);
        Assert.Equal("succeeded", live.Pipelines[StagingPipeline]);

        var entry = eventOf(await stateAsync(server), "path-advances");
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "path-advances"));
    }

    /// <summary>The Morning Word shape, one deploy branch with a pipeline and no approval: pushed, CI, merged to main and deploying, deployed.</summary>
    [Fact]
    public async Task Each_press_moves_a_branch_one_step_along_the_morning_word_path()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var _ in Enumerable.Range(0, 3))
            await fireAsync(server, "session-start");
        const string branch = "issue-57";

        var pushed = await pressPathAsync(server, MorningWord, branch);
        Assert.True(pushed.Folder.GetProperty("ahead").GetInt32() > 0);
        Assert.Equal([branch], pushed.Running);
        Assert.Empty(pushed.MergedInto);

        var passed = await pressPathAsync(server, MorningWord, branch);
        Assert.Empty(passed.Running);
        Assert.Equal([branch], passed.Passed);

        var onMain = await pressPathAsync(server, MorningWord, branch);
        Assert.Equal(["main"], onMain.MergedInto);
        Assert.Equal("running", onMain.Pipelines[MorningWordPipeline]);
        Assert.Empty(onMain.Running);

        var live = await pressPathAsync(server, MorningWord, branch);
        Assert.Equal("succeeded", live.Pipelines[MorningWordPipeline]);

        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "path-advances"));
        // The other repos' branches haven't moved.
        var localGit = await simulatedLocalGitAsync(server);
        Assert.All(foldersIn(localGit).Where(entry => entry.Repo != MorningWord && !entry.Folder.GetProperty("isMain").GetBoolean()),
            entry => Assert.Empty(entry.Folder.GetProperty("mergedInto").EnumerateArray()));
    }

    /// <summary>A repo that never deploys says so, and its branch's path ends at pushed: one press, and no run or deploy starts.</summary>
    [Fact]
    public async Task A_branch_of_a_repo_that_never_deploys_ends_at_pushed()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var _ in Enumerable.Range(0, 4))
            await fireAsync(server, "session-start");
        await fireAsync(server, "git-unpushed");
        var before = await simulatedLocalGitAsync(server);
        Assert.False(before.GetProperty("data").GetProperty(NeverDeploys).GetProperty("deploys").GetBoolean());
        Assert.All(new[] { Inventory, MorningWord }, repo => Assert.True(before.GetProperty("data").GetProperty(repo).GetProperty("deploys").GetBoolean()));

        var pushed = await pressPathAsync(server, NeverDeploys, "issue-35");

        Assert.Equal(0, pushed.Folder.GetProperty("unpushed").GetInt32());
        Assert.Empty(pushed.Running);
        Assert.Empty(pushed.Passed);
        Assert.Empty(pushed.MergedInto);
        Assert.False(eventOf(await stateAsync(server), "path-advances").GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "path-advances"));
    }

    /// <summary>Every scenario is in the catalog, in Ops, with its label and what it does; none is playing.</summary>
    [Fact]
    public async Task The_catalog_lists_every_scenario()
    {
        var server = await startAsync();

        var state = await stateAsync(server);

        var ops = state.GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        Assert.Equal(Scenarios, ops.GetProperty("scenarios").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(ops.GetProperty("scenarios").EnumerateArray(), entry =>
        {
            Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString()));
            Assert.False(string.IsNullOrEmpty(entry.GetProperty("about").GetString()));
        });
        Assert.Empty(state.GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "work").GetProperty("scenarios").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("playing").ValueKind);
    }

    /// <summary>A scenario is refused while test mode is off; an id the catalog doesn't have and a body Wren can't read are refused too.</summary>
    [Fact]
    public async Task A_scenario_is_refused_while_test_mode_is_off_or_unknown()
    {
        var server = await startAsync();

        Assert.Equal(HttpStatusCode.Conflict, await playAsync(server, "busy-afternoon"));

        await setModeAsync(server, true);
        Assert.Equal(HttpStatusCode.NotFound, await playAsync(server, "no-such-scenario"));
        using var noId = await sendAsync(server, HttpMethod.Post, $"{TestPath}/scenarios", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noId.StatusCode);
        Assert.Empty(BoardStream.Sessions(await simulatedBoardAsync(server)));
        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
    }

    /// <summary>
    /// Busy afternoon loads at once, clearing what was there: four repos, one of them quiet, seven sessions on the
    /// other three, with runs and pipelines among them.
    /// </summary>
    [Fact]
    public async Task Busy_afternoon_loads_four_repos_one_quiet_and_seven_sessions()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await fireAsync(server, "git-worktree-added");

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "busy-afternoon"));

        // Loaded at once: nothing is left to play.
        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        var board = await simulatedBoardAsync(server);
        var sessions = BoardStream.Sessions(board);
        Assert.Equal(7, sessions.Count);
        var rows = board.GetProperty("repos").EnumerateArray().Where(row => row.GetProperty("sessions").GetArrayLength() > 0).Select(row => row.GetProperty("repo").GetString()!).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Contains(sessions, session => session.GetProperty("state").GetString() == "working");
        Assert.Contains(sessions, session => session.GetProperty("state").GetString() == "needsYou");
        Assert.Contains(sessions, session => session.GetProperty("state").GetString() == "yourTurn");

        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        var localGit = sources.GetProperty("localGit").GetProperty("data");
        Assert.Equal(4, localGit.EnumerateObject().Count());
        var quiet = Assert.Single(localGit.EnumerateObject(), repo => !rows.Contains(repo.Name));
        Assert.All(quiet.Value.GetProperty("folders").EnumerateArray(), folder =>
        {
            Assert.Equal(0, folder.GetProperty("uncommitted").GetInt32());
            Assert.Equal(0, folder.GetProperty("unpushed").GetInt32());
        });
        var actions = sources.GetProperty("github").GetProperty("data").GetProperty("repos");
        Assert.Empty(actions.GetProperty(quiet.Name).GetProperty("runs").EnumerateArray());
        Assert.Empty(actions.GetProperty(quiet.Name).GetProperty("finished").EnumerateArray());
        Assert.DoesNotContain(pipelinesIn(sources.GetProperty("aws")), entry => entry.Repo == quiet.Name);

        var runs = runsIn(sources.GetProperty("github"));
        Assert.Contains(runs, entry => entry.Run.GetProperty("status").GetString() == "running");
        Assert.Contains(runs, entry => entry.Run.GetProperty("status").GetString() == "failed");
        var pipelines = pipelinesIn(sources.GetProperty("aws"));
        Assert.Contains(pipelines, entry => entry.Pipeline.GetProperty("status").GetString() == "waiting");
        Assert.Contains(pipelines, entry => entry.Pipeline.GetProperty("status").GetString() == "running");
        Assert.All(runs, entry => Assert.Contains(entry.Repo, rows));
        Assert.All(pipelines, entry => Assert.Contains(entry.Repo, rows));
    }

    /// <summary>Quiet morning clears whatever was there: no sessions, nothing running, every source live.</summary>
    [Fact]
    public async Task Quiet_morning_has_no_sessions_and_nothing_running()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var id in new[] { "session-start", "session-working", "runs-start-together", "pipeline-starts", "git-uncommitted", "source-github-breaks" })
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "quiet-morning"));

        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        Assert.Empty(BoardStream.Sessions(await simulatedBoardAsync(server)));
        var sources = await simulatedSourcesAsync(server);
        Assert.All(Polled, source => Assert.Equal("fresh", sources.GetProperty(source).GetProperty("status").GetString()));
        Assert.Empty(runsIn(sources.GetProperty("github")));
        Assert.Empty(pipelinesIn(sources.GetProperty("aws")));
        Assert.Equal(4, sources.GetProperty("localGit").GetProperty("data").EnumerateObject().Count());
        Assert.All(foldersIn(sources.GetProperty("localGit")), entry => Assert.Equal(0, entry.Folder.GetProperty("uncommitted").GetInt32()));

        // The Edge's "Last finished" (#48, board 1): runs that passed a while ago, none in the last 10 minutes.
        var finished = sources.GetProperty("github").GetProperty("data").GetProperty("repos").EnumerateObject()
            .SelectMany(repo => repo.Value.GetProperty("finished").EnumerateArray()).ToList();
        Assert.Equal(4, finished.Count);
        Assert.All(finished, run => Assert.True(DateTimeOffset.UtcNow - run.GetProperty("at").GetDateTimeOffset() > TimeSpan.FromMinutes(10)));
    }

    /// <summary>
    /// Edge: working (#48, board 2): four repos, each with a session running a tool (one between tools, with its task
    /// list and a subagent); Morning Word's three workflows (running, queued, passed); and the site's slow end-to-end run.
    /// </summary>
    [Fact]
    public async Task Edge_working_shows_sessions_doing_things_and_runs_one_line_each()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "edge-working"));

        var sessions = BoardStream.Sessions(await simulatedBoardAsync(server));
        Assert.Equal(5, sessions.Count);
        Assert.All(sessions, session => Assert.True(session.GetProperty("doingKnown").GetBoolean()));
        var doing = sessions.Where(session => session.GetProperty("doing").ValueKind == JsonValueKind.Object)
            .Select(session => $"{session.GetProperty("doing").GetProperty("tool").GetString()}:{session.GetProperty("doing").GetProperty("target").GetString()}")
            .Order().ToList();
        Assert.Equal(["Bash:dotnet test LaurensHope.Inventory.slnx", "Bash:npm run build --prefix web", "Edit:Checkout/GiftCard.cs", "Read:src/ReadingPlan.ts"], doing);
        var between = Assert.Single(sessions, session => session.GetProperty("doing").ValueKind == JsonValueKind.Null);
        Assert.Equal(1, between.GetProperty("subagents").GetInt32());

        var sources = await simulatedSourcesAsync(server);
        var github = sources.GetProperty("github").GetProperty("data").GetProperty("repos");
        var morningWord = github.GetProperty(MorningWord);
        Assert.Equal(["running", "queued"], morningWord.GetProperty("runs").EnumerateArray().Select(run => run.GetProperty("status").GetString()).Order().Reverse());
        Assert.Contains(morningWord.GetProperty("finished").EnumerateArray(), run => run.GetProperty("passed").GetBoolean());
        var slow = Assert.Single(github.GetProperty(Site).GetProperty("runs").EnumerateArray());
        Assert.Equal(360, slow.GetProperty("usualSeconds").GetInt32());
        Assert.True(slow.GetProperty("usualRuns").GetInt32() >= 3);
        Assert.True(DateTimeOffset.UtcNow - slow.GetProperty("startedAt").GetDateTimeOffset() >= TimeSpan.FromMinutes(18));
    }

    /// <summary>Edge: failed and waiting (#48, board 7): a failed run with its page, and a deploy waiting on its approval with its.</summary>
    [Fact]
    public async Task Edge_failed_and_waiting_has_a_failed_run_and_a_deploy_waiting_on_approval()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "edge-failed-and-waiting"));

        var sources = await simulatedSourcesAsync(server);
        var failed = Assert.Single(runsIn(sources.GetProperty("github")), entry => entry.Run.GetProperty("status").GetString() == "failed");
        Assert.Equal(Site, failed.Repo);
        Assert.Equal(240, failed.Run.GetProperty("ranSeconds").GetInt32());
        Assert.StartsWith($"https://github.com/{Site}/actions/runs/", failed.Run.GetProperty("url").GetString());
        var waiting = Assert.Single(pipelinesIn(sources.GetProperty("aws")));
        Assert.Equal("waiting", waiting.Pipeline.GetProperty("status").GetString());
        Assert.InRange(waiting.Pipeline.GetProperty("stages").EnumerateArray().Single(stage => stage.GetProperty("state").GetString() == "waiting").GetProperty("seconds").GetInt32(), 38 * 60, 38 * 60 + 5);
        Assert.Contains("console.aws.amazon.com/codesuite/codepipeline/pipelines/", waiting.Pipeline.GetProperty("url").GetString());
    }

    /// <summary>
    /// Deploy from branch to live plays on the server's clock: the answer says which scenario is playing and how far
    /// along it is, a step at a time, and after a minute or two one branch has traveled its repo's whole path.
    /// </summary>
    [Fact]
    public async Task Deploy_from_branch_to_live_plays_to_its_end_on_the_clock()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await using var first = await BoardStream.OpenAsync(server);
        await using var second = await BoardStream.OpenAsync(server);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "deploy-to-live"));

        var playing = (await stateAsync(server)).GetProperty("playing");
        Assert.Equal("deploy-to-live", playing.GetProperty("id").GetString());
        Assert.False(string.IsNullOrEmpty(playing.GetProperty("label").GetString()));
        Assert.Equal(1, playing.GetProperty("step").GetInt32());
        var steps = playing.GetProperty("steps").GetInt32();
        Assert.True(steps > 3);
        // Every window gets the scenario's first step.
        foreach (var stream in new[] { first, second })
            Assert.Single(BoardStream.Sessions(await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 1)));

        // Nothing more happens until the clock moves.
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Equal(1, (await stateAsync(server)).GetProperty("playing").GetProperty("step").GetInt32());

        var played = TimeSpan.Zero;
        var step = 1;
        while (step < steps)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            played += TimeSpan.FromSeconds(5);
            Assert.True(played <= TimeSpan.FromMinutes(2), "The scenario took over two minutes.");
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            var now = (await stateAsync(server)).GetProperty("playing");
            var next = now.ValueKind == JsonValueKind.Null ? steps : now.GetProperty("step").GetInt32();
            Assert.InRange(next, step, step + 1);
            step = next;
        }

        Assert.True(played >= TimeSpan.FromMinutes(1), "The scenario took under a minute.");
        Assert.Equal(JsonValueKind.Null, (await stateWhereAsync(server, state => state.GetProperty("playing").ValueKind == JsonValueKind.Null)).GetProperty("playing").ValueKind);
        var session = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));
        var end = await pathAsync(server, Inventory, session.GetProperty("branch").GetString()!);
        Assert.Equal(["master", "staging", "production"], end.MergedInto);
        Assert.Equal("succeeded", end.Pipelines[StagingPipeline]);
        Assert.Equal("succeeded", end.Pipelines[ProductionPipeline]);
        Assert.Empty(end.Running);
    }

    /// <summary>
    /// Bad day plays to its end on the clock: a failed run, a failed deploy with its log, one account broken, and one
    /// source that has stopped reading, stale by the time the scenario ends, while the other sources stay live.
    /// </summary>
    [Fact]
    public async Task Bad_day_plays_to_a_failed_run_a_failed_deploy_a_stale_source_and_a_broken_account()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "bad-day"));
        Assert.Equal("bad-day", (await stateAsync(server)).GetProperty("playing").GetProperty("id").GetString());

        await playToEndAsync(server, clock);

        var sources = await freshElsewhereAsync(server, "localGit", clock.Now);
        Assert.Equal("stale", sources.GetProperty("localGit").GetProperty("status").GetString());
        Assert.Contains(runsIn(sources.GetProperty("github")), entry => entry.Run.GetProperty("status").GetString() == "failed");
        var failed = Assert.Single(pipelinesIn(sources.GetProperty("aws")), entry => entry.Pipeline.GetProperty("status").GetString() == "failed").Pipeline;
        Assert.Equal(JsonValueKind.Array, failed.GetProperty("logLines").ValueKind);
        var accounts = sources.GetProperty("github").GetProperty("data").GetProperty("accounts").EnumerateObject()
            .Concat(sources.GetProperty("aws").GetProperty("data").GetProperty("accounts").EnumerateObject()).ToList();
        Assert.Single(accounts, account => account.Value.GetProperty("status").GetString() == "broken");
        Assert.NotEmpty(BoardStream.Sessions(await simulatedBoardAsync(server)));
    }

    /// <summary>
    /// E12 (#46): A new ask while two wait plays its two steps on the server's clock. At once, Morning Word Needs you
    /// (Bash) and Wren asks to commit; at 3 seconds a merge question arrives on Morning Word, behind its older Ask. An
    /// answer moves its session on, as any simulated Ask's does.
    /// </summary>
    [Fact]
    public async Task A_new_ask_while_two_wait_plays_its_two_steps_on_the_clock()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        // A page is watching: with none, nothing would be held.
        await using var stream = await BoardStream.OpenAsync(server);
        await modeAsync(stream, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "new-ask-while-two-wait"));

        var first = await stream.BoardWhereAsync(board => openAsksIn(board).Count == 2);
        var needing = Assert.Single(asksIn(first, MorningWord));
        Assert.Equal("permission", needing.GetProperty("kind").GetString());
        Assert.Equal("Bash", needing.GetProperty("tool").GetString());
        var commit = Assert.Single(asksIn(first, NeverDeploys));
        Assert.Equal(["commit"], commit.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()));

        // Nothing more until the clock reaches 3 seconds.
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Equal(1, (await stateAsync(server)).GetProperty("playing").GetProperty("step").GetInt32());
        clock.Advance(TimeSpan.FromSeconds(3));

        var second = await stream.BoardWhereAsync(board => openAsksIn(board).Count == 3);
        var stack = asksIn(second, MorningWord);
        Assert.Equal(2, stack.Count);
        Assert.Equal(needing.GetProperty("id").GetString(), stack[0].GetProperty("id").GetString());
        var merge = stack[1];
        Assert.Equal("question", merge.GetProperty("kind").GetString());
        Assert.Equal(["merge", "notYet"], merge.GetProperty("buttons").EnumerateArray().Select(button => button.GetString()));
        Assert.Contains("?", merge.GetProperty("message").GetString());

        using var answered = await sendAsync(server, HttpMethod.Post, "/api/ops/asks/answer", new { id = merge.GetProperty("id").GetString(), key = "merge" });
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        var after = await stream.BoardWhereAsync(board => openAsksIn(board).Count == 2);
        var asker = BoardStream.Sessions(after).Single(session => session.GetProperty("id").GetString() == merge.GetProperty("sessionId").GetString());
        Assert.Equal("working", asker.GetProperty("state").GetString());
    }

    private static IReadOnlyList<JsonElement> asksIn(JsonElement board, string repo) =>
        board.GetProperty("repos").EnumerateArray().Where(row => row.GetProperty("repo").GetString() == repo).SelectMany(row => row.GetProperty("asks").EnumerateArray()).ToList();

    private static IReadOnlyList<JsonElement> openAsksIn(JsonElement board) =>
        [.. simulatedAsks(board).Where(ask => ask.GetProperty("state").GetString() == "open")];

    /// <summary>Starting a scenario while another plays stops the first: the board is cleared and only the new one plays.</summary>
    [Fact]
    public async Task Starting_a_scenario_while_another_plays_stops_the_first()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await playAsync(server, "deploy-to-live");
        clock.Advance(TimeSpan.FromSeconds(10));
        await stateWhereAsync(server, state => state.GetProperty("playing").GetProperty("step").GetInt32() > 1);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "bad-day"));

        var playing = (await stateAsync(server)).GetProperty("playing");
        Assert.Equal("bad-day", playing.GetProperty("id").GetString());
        Assert.Equal(1, playing.GetProperty("step").GetInt32());
        // The first scenario's branch is gone with the board it was on, and nothing of it plays on.
        await playToEndAsync(server, clock);
        var sources = await simulatedSourcesAsync(server);
        Assert.DoesNotContain(pipelinesIn(sources.GetProperty("aws")), entry => entry.Repo == Inventory && entry.Pipeline.GetProperty("status").GetString() == "succeeded");
        Assert.DoesNotContain(foldersIn(sources.GetProperty("localGit")), entry => entry.Folder.GetProperty("mergedInto").GetArrayLength() > 0 && !entry.Folder.GetProperty("isMain").GetBoolean());
    }

    /// <summary>Stop mid-scenario leaves the board as it stands: nothing more plays, however far the clock moves.</summary>
    [Fact]
    public async Task Stop_mid_scenario_leaves_the_board_as_it_stands()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await playAsync(server, "deploy-to-live");
        clock.Advance(TimeSpan.FromSeconds(10));
        await stateWhereAsync(server, state => state.GetProperty("playing").GetProperty("step").GetInt32() > 1);
        var branch = Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server))).GetProperty("branch").GetString()!;
        var before = await pathAsync(server, Inventory, branch);

        using var stop = await sendAsync(server, HttpMethod.Post, $"{TestPath}/scenarios/stop");

        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        clock.Advance(TimeSpan.FromMinutes(3));
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Single(BoardStream.Sessions(await simulatedBoardAsync(server)));
        var after = await pathAsync(server, Inventory, branch);
        Assert.Equal(before.MergedInto, after.MergedInto);
        Assert.Equal(before.Running, after.Running);
        Assert.Equal(before.Pipelines, after.Pipelines);
        // Stopping again, with nothing playing, is fine.
        using var again = await sendAsync(server, HttpMethod.Post, $"{TestPath}/scenarios/stop");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    /// <summary>Reset mid-scenario stops it and clears the board.</summary>
    [Fact]
    public async Task Reset_mid_scenario_stops_it_and_clears_the_board()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await playAsync(server, "deploy-to-live");
        clock.Advance(TimeSpan.FromSeconds(10));
        await stateWhereAsync(server, state => state.GetProperty("playing").GetProperty("step").GetInt32() > 1);

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        clock.Advance(TimeSpan.FromMinutes(3));
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(BoardStream.Sessions(await simulatedBoardAsync(server)));
        Assert.Empty(runsIn((await simulatedSourcesAsync(server)).GetProperty("github")));
    }

    /// <summary>Turning test mode off stops a playing scenario: back on, nothing is playing and nothing more happens.</summary>
    [Fact]
    public async Task Turning_test_mode_off_stops_a_playing_scenario()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await playAsync(server, "deploy-to-live");

        await setModeAsync(server, false);

        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        clock.Advance(TimeSpan.FromMinutes(3));
        await setModeAsync(server, true);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Equal(JsonValueKind.Null, (await stateAsync(server)).GetProperty("playing").ValueKind);
        Assert.Empty(runsIn((await simulatedSourcesAsync(server)).GetProperty("github")));
    }

    /// <summary>No website can start or stop a scenario.</summary>
    [Fact]
    public async Task The_scenario_api_refuses_requests_without_wrens_own_origin()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        foreach (var (path, body) in new (string, object?)[] { ($"{TestPath}/scenarios", new { id = "busy-afternoon" }), ($"{TestPath}/scenarios/stop", null) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{path}");
            if (body is not null)
                request.Content = JsonContent.Create(body);
            Headers.Apply(request, "origin:https://evil.example");
            using var response = await server.SendAsync(request);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        Assert.Empty(BoardStream.Sessions(await simulatedBoardAsync(server)));
    }

    /// <summary>Where a branch stands on its repo's path, from every source.</summary>
    /// <param name="Folder">The branch's folder, as Local git reads it.</param>
    /// <param name="MergedInto">The deploy branches its commits are on.</param>
    /// <param name="Running">The branches of the repo with a run queued or running.</param>
    /// <param name="Passed">The branches of the repo whose latest finished run passed.</param>
    /// <param name="Pipelines">Each of the repo's pipelines that has run, with its status.</param>
    private sealed record PathRead(
        JsonElement Folder, string[] MergedInto, string[] Running, string[] Passed, Dictionary<string, string> Pipelines);

    private static async Task<HttpStatusCode> playAsync(RunningServer server, string id)
    {
        using var response = await sendAsync(server, HttpMethod.Post, $"{TestPath}/scenarios", new { id });
        return response.StatusCode;
    }

    // One press of the path event, and where the branch then stands.
    private static async Task<PathRead> pressPathAsync(RunningServer server, string repo, string branch)
    {
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "path-advances"));
        return await pathAsync(server, repo, branch);
    }

    private static async Task<PathRead> pathAsync(RunningServer server, string repo, string branch)
    {
        var sources = await simulatedSourcesAsync(server);
        var folder = sources.GetProperty("localGit").GetProperty("data").GetProperty(repo).GetProperty("folders").EnumerateArray()
            .Single(candidate => candidate.GetProperty("branch").GetString() == branch);
        var actions = sources.GetProperty("github").GetProperty("data").GetProperty("repos").GetProperty(repo);
        var aws = sources.GetProperty("aws").GetProperty("data").GetProperty("repos");
        return new PathRead(
            folder,
            [.. folder.GetProperty("mergedInto").EnumerateArray().Select(target => target.GetString()!)],
            [.. actions.GetProperty("runs").EnumerateArray().Where(run => run.GetProperty("status").GetString() != "failed").Select(run => run.GetProperty("branch").GetString()!)],
            [.. actions.GetProperty("finished").EnumerateArray().Where(run => run.GetProperty("passed").GetBoolean()).Select(run => run.GetProperty("branch").GetString()!)],
            aws.TryGetProperty(repo, out var read)
                ? read.GetProperty("pipelines").EnumerateArray().ToDictionary(run => run.GetProperty("name").GetString()!, run => run.GetProperty("status").GetString()!)
                : []);
    }

    // Reads the test API until its answer matches: for what the server does on its own, between its clock's ticks.
    private static async Task<JsonElement> stateWhereAsync(RunningServer server, Func<JsonElement, bool> matches)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            var state = await stateAsync(server);
            if (matches(state))
                return state;
            Assert.True(DateTime.UtcNow < deadline, "The test API's answer never matched.");
            await Task.Delay(TimeSpan.FromMilliseconds(25));
        }
    }

    // Moves the clock on, a step's worth at a time, until nothing is playing.
    private static async Task playToEndAsync(RunningServer server, ManualClock clock)
    {
        for (var moved = 0; (await stateAsync(server)).GetProperty("playing").ValueKind != JsonValueKind.Null; moved++)
        {
            Assert.True(moved < 60, "The scenario never ended.");
            clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromMilliseconds(150));
        }
    }
}
