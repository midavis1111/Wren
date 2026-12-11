using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, Beanstalk deploy progress (spec #62, #73): one event per state Design drew (board 3), a step-by-step
/// playback, and the scenarios that load the boards' afternoons, read back as a page reads them, from the board stream.
/// </summary>
public sealed partial class TestModeTests
{
    private const string SiteProduction = "laurens-hope-site-deploy-production";
    private const string SiteStaging = "laurens-hope-site-deploy-master";

    private static readonly string[] DeployEvents =
    [
        "deploy-test-server", "deploy-remaining-servers", "deploy-switching-over", "deploy-live", "deploy-completes", "deploy-fails",
        "deploy-single-server", "deploy-next-step", "deploy-no-finish-time", "deploy-finish-time", "beanstalk-denied", "beanstalk-allowed",
    ];

    /// <summary>Every deploy event is in the catalog, in its own group under Ops.</summary>
    [Fact]
    public async Task The_catalog_lists_every_beanstalk_deploy_event()
    {
        var server = await startAsync();

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var group = Assert.Single(ops.GetProperty("groups").EnumerateArray(), candidate => candidate.GetProperty("name").GetString() == "Beanstalk deploys");

        Assert.Equal(DeployEvents, group.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
    }

    /// <summary>Each step's event puts the site's production deploy on that step, on its pipeline's Deploy stage, with its counts and a finish time.</summary>
    [Theory]
    [InlineData("deploy-test-server", 1, "Test server", 0, null)]
    [InlineData("deploy-remaining-servers", 2, "Remaining servers", 1, null)]
    [InlineData("deploy-switching-over", 3, "Switching over", 3, null)]
    [InlineData("deploy-live", 4, "Live and cleaning up", 3, 2)]
    public async Task A_step_event_shows_that_step_with_its_counts_and_a_finish_time(string id, int step, string name, int healthy, int? shutDown)
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));

        var run = named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction);
        Assert.Equal("running", run.GetProperty("status").GetString());
        Assert.Equal("Deploy", run.GetProperty("stages").EnumerateArray().Last().GetProperty("name").GetString());
        Assert.Equal("running", stageStates(run).Last());
        var deploy = run.GetProperty("deploy");
        Assert.Equal(step, deploy.GetProperty("step").GetInt32());
        Assert.Equal(name, deploy.GetProperty("stepName").GetString());
        Assert.Equal(5, deploy.GetProperty("steps").GetInt32());
        Assert.Equal(healthy, deploy.GetProperty("healthy").GetInt32());
        Assert.Equal(3, deploy.GetProperty("target").GetInt32());
        if (shutDown is { } gone)
            Assert.Equal(gone, deploy.GetProperty("shutDown").GetInt32());
        Assert.True(deploy.GetProperty("finishAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.False(deploy.GetProperty("failed").GetBoolean());
    }

    /// <summary>The single-server deploy is staging's: four steps, its one new server up.</summary>
    [Fact]
    public async Task The_single_server_event_shows_staging_on_its_new_server()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        await fireAsync(server, "deploy-single-server");

        var deploy = named(pipelinesIn(await simulatedAwsAsync(server)), SiteStaging).GetProperty("deploy");
        Assert.Equal((1, 4, "New server", 1, 1), (deploy.GetProperty("step").GetInt32(), deploy.GetProperty("steps").GetInt32(), deploy.GetProperty("stepName").GetString(),
            deploy.GetProperty("healthy").GetInt32(), deploy.GetProperty("target").GetInt32()));
    }

    /// <summary>A failed deploy stopped on its test server: the run failed at Deploy, Beanstalk's error, no finish time, and after how long.</summary>
    [Fact]
    public async Task The_failed_event_stops_the_deploy_on_its_test_server()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        await fireAsync(server, "deploy-fails");

        var run = named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction);
        Assert.Equal("failed", run.GetProperty("status").GetString());
        Assert.Equal("Deploy", run.GetProperty("failedStage").GetString());
        var deploy = run.GetProperty("deploy");
        Assert.True(deploy.GetProperty("failed").GetBoolean());
        Assert.Equal(1, deploy.GetProperty("step").GetInt32());
        Assert.Contains("Command failed on instance", deploy.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, deploy.GetProperty("finishAt").ValueKind);
        Assert.Equal(TimeSpan.FromMinutes(20), run.GetProperty("finishedAt").GetDateTimeOffset() - run.GetProperty("startedAt").GetDateTimeOffset());
    }

    /// <summary>A completed deploy: the pipeline succeeded, the deploy on its last step, 46 minutes from start to end.</summary>
    [Fact]
    public async Task The_completed_event_finishes_the_deploy_in_46_minutes()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        await fireAsync(server, "deploy-completes");

        var run = named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction);
        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        var deploy = run.GetProperty("deploy");
        Assert.Equal((5, "Complete"), (deploy.GetProperty("step").GetInt32(), deploy.GetProperty("stepName").GetString()));
        Assert.Equal(TimeSpan.FromMinutes(46), deploy.GetProperty("finishedAt").GetDateTimeOffset() - deploy.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, deploy.GetProperty("finishAt").ValueKind);
    }

    /// <summary>Too few past deploys takes every deploy's finish time away, and the other event brings it back.</summary>
    [Fact]
    public async Task Too_few_past_deploys_drops_the_finish_time_until_it_is_back()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        Assert.False(eventOf(await stateAsync(server), "deploy-no-finish-time").GetProperty("available").GetBoolean());
        await fireAsync(server, "deploy-remaining-servers");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "deploy-no-finish-time"));
        Assert.Equal(JsonValueKind.Null, named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction).GetProperty("deploy").GetProperty("finishAt").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "deploy-finish-time"));
        Assert.Equal(JsonValueKind.String, named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction).GetProperty("deploy").GetProperty("finishAt").ValueKind);
    }

    /// <summary>Beanstalk denied: the run shows exactly as a pipeline without Beanstalk, and allowing it again brings the line back.</summary>
    [Fact]
    public async Task Beanstalk_denied_drops_the_progress_and_nothing_else()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "deploy-remaining-servers");

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "beanstalk-denied"));
        var aws = await simulatedAwsAsync(server);
        var run = named(pipelinesIn(aws), SiteProduction);
        Assert.Equal(JsonValueKind.Null, run.GetProperty("deploy").ValueKind);
        Assert.Equal("running", run.GetProperty("status").GetString());
        Assert.Equal("fresh", aws.GetProperty("status").GetString());
        Assert.Equal("ok", aws.GetProperty("data").GetProperty("repos").GetProperty(Site).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "beanstalk-allowed"));
        Assert.Equal(JsonValueKind.Object, named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction).GetProperty("deploy").ValueKind);
    }

    /// <summary>
    /// Next step plays a deploy through: the test server comes up, the rest come up one at a time, it switches over, the
    /// old servers shut down one at a time, and it completes with the pipeline.
    /// </summary>
    [Fact]
    public async Task Next_step_plays_a_deploy_from_its_test_server_to_complete()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "deploy-test-server");

        var seen = new List<string>();
        while (eventOf(await stateAsync(server), "deploy-next-step").GetProperty("available").GetBoolean())
        {
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "deploy-next-step"));
            var deploy = named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction).GetProperty("deploy");
            seen.Add($"{deploy.GetProperty("step").GetInt32()}:{deploy.GetProperty("healthy")}:{deploy.GetProperty("shutDown")}");
            Assert.True(seen.Count <= 12, "The deploy never completed.");
        }

        Assert.Equal(["1:1:", "2:1:", "2:2:", "2:3:", "3:3:", "4:3:0", "4:3:1", "4:3:2", "4:3:3", "5:3:3"], seen);
        Assert.Equal("succeeded", named(pipelinesIn(await simulatedAwsAsync(server)), SiteProduction).GetProperty("status").GetString());
    }

    /// <summary>
    /// A pipeline whose Deploy is Beanstalk starts its deploy on its first step when it reaches its Deploy stage, and not
    /// before; one that deploys another way never shows one.
    /// </summary>
    [Fact]
    public async Task Advancing_onto_a_beanstalk_deploy_stage_starts_the_deploy()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        // The inventory's production pipeline, then the site's staging one.
        await fireAsync(server, "pipeline-starts");
        await fireAsync(server, "pipeline-starts");

        await fireAsync(server, "pipeline-advances");
        await fireAsync(server, "pipeline-advances");
        Assert.Equal(JsonValueKind.Null, named(pipelinesIn(await simulatedAwsAsync(server)), SiteStaging).GetProperty("deploy").ValueKind);
        await fireAsync(server, "pipeline-advances");

        var pipelines = pipelinesIn(await simulatedAwsAsync(server));
        var deploy = named(pipelines, SiteStaging).GetProperty("deploy");
        Assert.Equal((1, "New server"), (deploy.GetProperty("step").GetInt32(), deploy.GetProperty("stepName").GetString()));
        Assert.Equal(JsonValueKind.Null, named(pipelines, ProductionPipeline).GetProperty("deploy").ValueKind);

        while (await fireAsync(server, "pipeline-starts") == HttpStatusCode.NoContent) { }
        Assert.All(pipelinesIn(await simulatedAwsAsync(server)).Where(entry => entry.Repo == MorningWord),
            entry => Assert.Equal(JsonValueKind.Null, entry.Pipeline.GetProperty("deploy").ValueKind));
    }

    /// <summary>The boards' scenarios load every state at once: an afternoon, later on, and the rest of the states.</summary>
    [Fact]
    public async Task The_deploy_scenarios_load_the_boards_states()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "deploys-busy"));
        Assert.Equal(["New server", "Remaining servers", "Test server!"], await deployStatesAsync(server));

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "deploys-later"));
        Assert.Equal(["Complete", "Live and cleaning up", "Remaining servers"], await deployStatesAsync(server));

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "deploys-every-state"));
        Assert.Equal(["Switching over", "Test server", "New server", "Complete"], await deployStatesAsync(server));
    }

    // Each deploy shown, as "Step name", "!" after a failed one, in the order pipelines are bound.
    private static async Task<List<string>> deployStatesAsync(RunningServer server) =>
        [.. pipelinesIn(await simulatedAwsAsync(server))
            .Select(entry => entry.Pipeline.GetProperty("deploy"))
            .Where(deploy => deploy.ValueKind == JsonValueKind.Object)
            .Select(deploy => deploy.GetProperty("stepName").GetString() + (deploy.GetProperty("failed").GetBoolean() ? "!" : ""))];
}
