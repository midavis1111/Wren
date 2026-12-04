using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, AWS pipelines and failed builds (#38): each pipeline event in the catalog, fired through the test API and
/// read back as a page would read it, from the board stream's sources.
/// </summary>
public sealed partial class TestModeTests
{
    private const string ProductionPipeline = "laurens-hope-inventory-admin-deploy-production";

    private static readonly string[] PipelineEvents =
        ["pipeline-starts", "pipeline-advances", "pipeline-waits", "pipeline-fails", "pipeline-succeeds", "build-fails"];

    /// <summary>Every pipeline event is in the catalog under AWS, in Ops, each with its label.</summary>
    [Fact]
    public async Task The_catalog_lists_every_pipeline_event_under_aws()
    {
        var server = await startAsync();

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var aws = Assert.Single(ops.GetProperty("groups").EnumerateArray(), group => group.GetProperty("name").GetString() == "AWS");

        Assert.Equal(PipelineEvents, aws.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(aws.GetProperty("events").EnumerateArray(), entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString())));
    }

    /// <summary>
    /// The first pipeline to start is the design sample's production one: running on its first stage of five, on its
    /// repo's production branch, with a commit, and the AWS source is fresh.
    /// </summary>
    [Fact]
    public async Task A_simulated_pipeline_starts_on_its_first_stage()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-starts"));

        var aws = await simulatedAwsAsync(server);
        Assert.Equal("fresh", aws.GetProperty("status").GetString());
        var (repo, pipeline) = Assert.Single(pipelinesIn(aws));
        Assert.Equal("laurens-hope/laurens-hope-inventory", repo);
        Assert.Equal(ProductionPipeline, pipeline.GetProperty("name").GetString());
        Assert.Equal("production", pipeline.GetProperty("branch").GetString());
        Assert.Equal("running", pipeline.GetProperty("status").GetString());
        Assert.Equal(1, pipeline.GetProperty("stageNumber").GetInt32());
        Assert.Equal(["running", "notReached", "notReached", "notReached", "notReached"], stageStates(pipeline));
        Assert.True(pipeline.GetProperty("stages")[0].GetProperty("seconds").GetInt32() >= 0);
        Assert.Equal(7, pipeline.GetProperty("commit").GetString()!.Length);
        Assert.False(string.IsNullOrEmpty(pipeline.GetProperty("title").GetString()));
        Assert.Equal(JsonValueKind.Null, pipeline.GetProperty("finishedAt").ValueKind);
    }

    /// <summary>Each press moves the running pipeline one stage: "3 of 5" after two, with the stages behind it done.</summary>
    [Fact]
    public async Task A_simulated_pipeline_advances_one_stage_per_press()
    {
        var server = await runningPipelineAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-advances"));
        Assert.Equal(2, Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline.GetProperty("stageNumber").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-advances"));

        var pipeline = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("running", pipeline.GetProperty("status").GetString());
        Assert.Equal(3, pipeline.GetProperty("stageNumber").GetInt32());
        Assert.Equal(["done", "done", "running", "notReached", "notReached"], stageStates(pipeline));
    }

    /// <summary>
    /// Advancing on to the approval stage holds the pipeline there, waiting, as AWS does; the next press approves it and
    /// it runs its last stage, where it has no stage left to move to.
    /// </summary>
    [Fact]
    public async Task Advancing_on_to_the_approval_stage_waits_and_the_next_press_moves_past_it()
    {
        var server = await runningPipelineAsync();
        foreach (var _ in Enumerable.Range(0, 3))
            await fireAsync(server, "pipeline-advances");

        var held = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("waiting", held.GetProperty("status").GetString());
        Assert.Equal(["done", "done", "done", "waiting", "notReached"], stageStates(held));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-advances"));

        var last = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("running", last.GetProperty("status").GetString());
        Assert.Equal(["done", "done", "done", "done", "running"], stageStates(last));
        Assert.False(eventOf(await stateAsync(server), "pipeline-advances").GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "pipeline-advances"));
    }

    /// <summary>The approval hold takes a running pipeline straight to its approval stage, waiting on approval.</summary>
    [Fact]
    public async Task A_simulated_pipeline_waits_on_a_manual_approval()
    {
        var server = await runningPipelineAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-waits"));

        var pipeline = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("waiting", pipeline.GetProperty("status").GetString());
        Assert.Equal(4, pipeline.GetProperty("stageNumber").GetInt32());
        Assert.Equal(["done", "done", "done", "waiting", "notReached"], stageStates(pipeline));
        Assert.True(pipeline.GetProperty("stages")[3].GetProperty("seconds").GetInt32() >= 0);
        // It is already waiting: there is no approval ahead of it any more.
        Assert.False(eventOf(await stateAsync(server), "pipeline-waits").GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "pipeline-waits"));
    }

    /// <summary>A pipeline fails at the stage it was on: that stage, its message, when it ended, and no build log.</summary>
    [Fact]
    public async Task A_simulated_pipeline_fails_at_its_stage()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-advances");
        await fireAsync(server, "pipeline-advances");
        var before = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-fails"));

        var failed = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal(3, failed.GetProperty("stageNumber").GetInt32());
        Assert.Equal(before.GetProperty("stages")[2].GetProperty("name").GetString(), failed.GetProperty("failedStage").GetString());
        Assert.Equal(["done", "done", "failed", "notReached", "notReached"], stageStates(failed));
        Assert.False(string.IsNullOrEmpty(failed.GetProperty("error").GetString()));
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("logLines").ValueKind);
        Assert.Equal(JsonValueKind.String, failed.GetProperty("finishedAt").ValueKind);
        // Nothing is running any more.
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "pipeline-fails"));
    }

    /// <summary>A pipeline waiting on its approval can fail there too: the approval was turned down.</summary>
    [Fact]
    public async Task A_simulated_pipeline_waiting_on_approval_fails_at_its_approval()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-waits");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-fails"));

        var failed = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal(["done", "done", "done", "failed", "notReached"], stageStates(failed));
        Assert.Equal(failed.GetProperty("stages")[3].GetProperty("name").GetString(), failed.GetProperty("failedStage").GetString());
    }

    /// <summary>
    /// A CodeBuild fails: the pipeline fails at a build stage with CodeBuild's message and the last 20 lines of its log.
    /// </summary>
    [Fact]
    public async Task A_simulated_codebuild_fails_with_its_last_20_log_lines()
    {
        var server = await runningPipelineAsync();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "build-fails"));

        var failed = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal("Build", failed.GetProperty("failedStage").GetString());
        Assert.Equal(2, failed.GetProperty("stageNumber").GetInt32());
        Assert.Equal(["done", "failed", "notReached", "notReached", "notReached"], stageStates(failed));
        Assert.Contains("FAILED", failed.GetProperty("error").GetString());
        var lines = failed.GetProperty("logLines").EnumerateArray().Select(line => line.GetString()).ToList();
        Assert.Equal(AwsPipelineReader.LogLines, lines.Count);
        Assert.All(lines, line => Assert.False(string.IsNullOrWhiteSpace(line)));
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    /// <summary>A build running further along fails where it is, not back at Build.</summary>
    [Fact]
    public async Task A_simulated_codebuild_fails_at_the_build_stage_the_pipeline_is_on()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-advances");
        await fireAsync(server, "pipeline-advances");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "build-fails"));

        var failed = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal(3, failed.GetProperty("stageNumber").GetInt32());
        Assert.Equal(["done", "done", "failed", "notReached", "notReached"], stageStates(failed));
        Assert.Equal(AwsPipelineReader.LogLines, failed.GetProperty("logLines").GetArrayLength());
    }

    /// <summary>A pipeline succeeds: every stage done, no stage it is on, and when it ended.</summary>
    [Fact]
    public async Task A_simulated_pipeline_succeeds()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-advances");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-succeeds"));

        var pipeline = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;
        Assert.Equal("succeeded", pipeline.GetProperty("status").GetString());
        Assert.All(stageStates(pipeline), state => Assert.Equal("done", state));
        Assert.Equal(JsonValueKind.Null, pipeline.GetProperty("stageNumber").ValueKind);
        Assert.Equal(JsonValueKind.Null, pipeline.GetProperty("failedStage").ValueKind);
        Assert.Equal(JsonValueKind.String, pipeline.GetProperty("finishedAt").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "pipeline-succeeds"));
    }

    /// <summary>
    /// Each start is another bound pipeline, every one of them bound to its simulated repo's deploy branch; the events
    /// then act on the newest. When every pipeline is running there is none left to start.
    /// </summary>
    [Fact]
    public async Task Each_start_is_another_bound_pipeline_and_events_act_on_the_newest()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        var bound = Simulator.Repos.SelectMany(repo => repo.Pipelines.Select(pipeline => (Repo: repo.Name, pipeline.Name, pipeline.Branch))).ToList();

        await fireAsync(server, "pipeline-starts");
        await fireAsync(server, "pipeline-starts");
        var two = pipelinesIn(await simulatedAwsAsync(server));
        Assert.Equal(2, two.Count);
        var second = two.Single(entry => entry.Pipeline.GetProperty("name").GetString() != ProductionPipeline).Pipeline.GetProperty("name").GetString();

        await fireAsync(server, "pipeline-advances");

        var after = pipelinesIn(await simulatedAwsAsync(server)).ToDictionary(entry => entry.Pipeline.GetProperty("name").GetString()!, entry => entry.Pipeline.GetProperty("stageNumber").GetInt32());
        Assert.Equal(1, after[ProductionPipeline]);
        Assert.Equal(2, after[second!]);

        while (await fireAsync(server, "pipeline-starts") == HttpStatusCode.NoContent)
            Assert.True(pipelinesIn(await simulatedAwsAsync(server)).Count <= bound.Count, "More pipelines started than are bound.");

        var all = pipelinesIn(await simulatedAwsAsync(server));
        Assert.Equal(
            bound.OrderBy(entry => entry.Name),
            all.Select(entry => (entry.Repo, Name: entry.Pipeline.GetProperty("name").GetString()!, Branch: entry.Pipeline.GetProperty("branch").GetString()!)).OrderBy(entry => entry.Name));
        var starts = eventOf(await stateAsync(server), "pipeline-starts");
        Assert.False(starts.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(starts.GetProperty("unavailable").GetString()));
    }

    /// <summary>A pipeline that has finished can start again: only its latest run shows, as AWS's reader reads it.</summary>
    [Fact]
    public async Task A_finished_simulated_pipeline_starts_again_and_only_its_latest_run_shows()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "build-fails");
        var failed = Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline;

        // Every other pipeline takes its turn first; the failed one comes round again.
        var presses = 0;
        while (named(pipelinesIn(await simulatedAwsAsync(server)), ProductionPipeline).GetProperty("status").GetString() == "failed")
        {
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-starts"));
            Assert.True(++presses <= 10, "The failed pipeline never started again.");
        }

        var again = named(pipelinesIn(await simulatedAwsAsync(server)), ProductionPipeline);
        Assert.Equal("running", again.GetProperty("status").GetString());
        Assert.Equal(1, again.GetProperty("stageNumber").GetInt32());
        Assert.Equal(JsonValueKind.Null, again.GetProperty("logLines").ValueKind);
        Assert.NotEqual(failed.GetProperty("commit").GetString(), again.GetProperty("commit").GetString());
    }

    /// <summary>
    /// A simulated repo with no bound pipeline isn't in the AWS source at all, which is what leaves out its Pipeline
    /// section; one with a pipeline that hasn't run is there, with nothing deploying.
    /// </summary>
    [Fact]
    public async Task A_simulated_repo_with_no_bound_pipeline_is_not_in_the_aws_source()
    {
        var server = await runningPipelineAsync();

        var repos = (await simulatedAwsAsync(server)).GetProperty("data").GetProperty("repos");

        var unbound = Assert.Single(Simulator.Repos, repo => repo.Pipelines.Count == 0);
        Assert.False(repos.TryGetProperty(unbound.Name, out _));
        Assert.All(Simulator.Repos.Where(repo => repo.Pipelines.Count > 0), repo => Assert.True(repos.TryGetProperty(repo.Name, out _)));
        Assert.Empty(repos.GetProperty("laurens-hope/laurens-hope-site").GetProperty("pipelines").EnumerateArray());
    }

    /// <summary>A pipeline event with no pipeline to act on is unavailable, with its reason, and refused.</summary>
    [Theory]
    [InlineData("pipeline-advances")]
    [InlineData("pipeline-waits")]
    [InlineData("pipeline-fails")]
    [InlineData("pipeline-succeeds")]
    [InlineData("build-fails")]
    public async Task A_pipeline_event_with_no_target_is_unavailable_and_refused(string id)
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var entry = eventOf(await stateAsync(server), id);
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, id));
        Assert.Empty(pipelinesIn(await simulatedAwsAsync(server)));
    }

    /// <summary>A pipeline waiting on approval is running no build: a CodeBuild can't fail in it.</summary>
    [Fact]
    public async Task A_codebuild_cannot_fail_while_the_only_pipeline_waits_on_approval()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-waits");

        Assert.False(eventOf(await stateAsync(server), "build-fails").GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "build-fails"));
    }

    /// <summary>Reset clears the simulated pipelines, and the first to start afterwards is the first again.</summary>
    [Fact]
    public async Task Reset_clears_the_simulated_pipelines()
    {
        var server = await runningPipelineAsync();
        await fireAsync(server, "pipeline-starts");
        await fireAsync(server, "build-fails");

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        Assert.Empty(pipelinesIn(await simulatedAwsAsync(server)));
        await fireAsync(server, "pipeline-starts");
        Assert.Equal(ProductionPipeline, Assert.Single(pipelinesIn(await simulatedAwsAsync(server))).Pipeline.GetProperty("name").GetString());
    }

    /// <summary>
    /// No simulated pipeline sends a call to AWS, and the real AWS source reads the same after them as before.
    /// </summary>
    [Fact]
    public async Task Simulated_pipelines_send_nothing_to_aws_and_leave_the_real_source_alone()
    {
        var awsFolder = RunningServer.NewDataFolder();
        try
        {
            var aws = new FakeAws(Path.Combine(awsFolder, "credentials"));
            var server = new RunningServer
            {
                DataFolder = _dataFolder,
                KeepDataFolder = true,
                Configure = builder =>
                {
                    builder.Configuration["Wren:Aws:CredentialsFile"] = Path.Combine(awsFolder, "credentials");
                    builder.Configuration["Wren:Ops:AwsInterval"] = "00:00:00.1";
                    builder.Services.AddSingleton<IAwsCredentials>(aws);
                },
            };
            await server.InitializeAsync();
            _servers.Add(server);
            var before = await realAwsAsync(server);

            await setModeAsync(server, true);
            foreach (var id in new[] { "pipeline-starts", "pipeline-advances", "pipeline-waits", "pipeline-fails", "pipeline-starts", "build-fails", "pipeline-starts", "pipeline-succeeds" })
                Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
            // Long enough for the real reader to have read several times over.
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await setModeAsync(server, false);

            Assert.Empty(aws.Calls);
            Assert.Equal(before, await realAwsAsync(server));
        }
        finally
        {
            if (Directory.Exists(awsFolder))
                Directory.Delete(awsFolder, recursive: true);
        }
    }

    // A host in test mode with one simulated pipeline, the production one, running on its first stage.
    private async Task<RunningServer> runningPipelineAsync()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "pipeline-starts"));
        return server;
    }

    // The simulated AWS source as a page connecting now would get it. Test mode must be on.
    private static async Task<JsonElement> simulatedAwsAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        return (await stream.SourcesWhereAsync(view => view.GetProperty("aws").ValueKind == JsonValueKind.Object)).GetProperty("aws");
    }

    // The real AWS source as a page connecting now would get it, as JSON. Test mode must be off.
    private static async Task<string> realAwsAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.False(await nextModeAsync(stream));
        return (await stream.NextEventAsync("sources", Wait)).GetProperty("aws").GetRawText();
    }

    // Every pipeline run the AWS source shows, with its repo.
    private static IReadOnlyList<(string Repo, JsonElement Pipeline)> pipelinesIn(JsonElement aws) =>
        aws.GetProperty("data").GetProperty("repos").EnumerateObject()
            .SelectMany(repo => repo.Value.GetProperty("pipelines").EnumerateArray().Select(pipeline => (repo.Name, pipeline)))
            .ToList();

    private static JsonElement named(IReadOnlyList<(string Repo, JsonElement Pipeline)> pipelines, string name) =>
        pipelines.Single(entry => entry.Pipeline.GetProperty("name").GetString() == name).Pipeline;

    private static string[] stageStates(JsonElement pipeline) =>
        [.. pipeline.GetProperty("stages").EnumerateArray().Select(stage => stage.GetProperty("state").GetString()!)];
}
