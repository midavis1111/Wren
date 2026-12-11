using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// The AWS source (#32), through the running host and its board stream, against the fake AWS: pipelines read every
/// 200 milliseconds here (every 15 seconds for real).
/// </summary>
public sealed class AwsPipelinesTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string PersonalToken = "github_pat_11PERSONAL0fakeTokenForWrenTestsOnly_ps02";
    private const string Repo = "laurenshope/repo-001";
    private const string Personal = "midavis1111/repo-001";
    private const string Profile = "wren-laurenshope";
    private const string OtherProfile = "wren-morningword";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string StagingEnvironment = "Laurenshope-Staging-2025";
    private static readonly AwsBeanstalkTarget StagingBeanstalk = new("Deploy", "Deploy", "laurens_hope", StagingEnvironment);

    // The staging pipeline's Beanstalk deploy action, when a test gives it one.
    private AwsBeanstalkTarget? _stagingBeanstalk;

    /// <inheritdoc />
    protected override void ConfigureHost(WebApplicationBuilder builder)
    {
        builder.Configuration["Wren:Ops:AwsInterval"] = "00:00:00.2";
        builder.Configuration["Wren:Ops:SourceCheckInterval"] = "00:00:00.2";
    }

    /// <summary>Watches repo-001, built by a staging and a production pipeline in the work AWS account; answers the AWS account's id.</summary>
    private async Task<string> setUpAsync(params FakePipeline[] extra)
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        GitHub.Branches[Repo] = ["main", "production", "staging"];
        await AddGitHubAsync(WorkToken, "GitHub · work");
        FakePipeline[] pipelines = [new("repo-001-staging", Repo, "staging", Stages: 3, Beanstalk: _stagingBeanstalk), new("repo-001-production", Repo, "production", Stages: 4, Approval: true), .. extra];
        Aws.Accounts[Profile] = new FakeAwsAccount("083728616419", "arn:aws:iam::083728616419:user/wren-laurenshope", pipelines.Length);
        Aws.Pipelines[Profile] = pipelines;
        var id = (await AddAwsAsync(Profile, "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;
        await watchAsync(Repo);
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/branches", new { branches = new[] { "main", "staging", "production" } }, HttpStatusCode.NoContent);
        return id;
    }

    private async Task watchAsync(params string[] repos)
    {
        await ReadAsync("PUT", "/watched", new { repos }, HttpStatusCode.NoContent);
        await Server.Services.GetRequiredService<RepoChecks>().WhenIdleAsync();
    }

    private static JsonElement? RepoIn(JsonElement sources, string repo) =>
        sources.GetProperty("aws") is { ValueKind: JsonValueKind.Object } aws
        && aws.GetProperty("data").GetProperty("repos").TryGetProperty(repo, out var found) ? found : null;

    private static JsonElement[] Pipelines(JsonElement repo) => [.. repo.GetProperty("pipelines").EnumerateArray()];

    private static JsonElement Named(JsonElement repo, string name) =>
        Pipelines(repo).Single(pipeline => pipeline.GetProperty("name").GetString() == name);

    private static string[] StageStates(JsonElement pipeline) =>
        [.. pipeline.GetProperty("stages").EnumerateArray().Select(stage => $"{stage.GetProperty("name").GetString()}:{stage.GetProperty("state").GetString()}")];

    private static JsonElement? Deploy(JsonElement pipeline) =>
        pipeline.TryGetProperty("deploy", out var deploy) && deploy.ValueKind == JsonValueKind.Object ? deploy : null;

    // A deploy's reads: its events and instances. The one DescribeEnvironments a tick, which finds config updates, isn't one.
    private int BeanstalkCalls() => Aws.Calls.Count(call => call.Contains("elasticbeanstalk:") && !call.Contains("elasticbeanstalk:DescribeEnvironments"));

    private int EnvironmentCalls() => Aws.Calls.Count(call => call.Contains("elasticbeanstalk:DescribeEnvironments"));

    private static bool ConfigUpdate(JsonElement pipeline) => pipeline.TryGetProperty("configUpdate", out var flag) && flag.GetBoolean();

    private static AwsBeanstalkEvent Event(DateTimeOffset at, string message) => new(at, "INFO", message);

    private static FakeExecution Execution(string id, string status, int minutesAgo) =>
        new(id, status, Now.AddMinutes(-minutesAgo), status == "InProgress" ? Now : Now.AddMinutes(-minutesAgo + 3));

    /// <summary>Two bound pipelines running at once both show their stages; the one at its approval says it is waiting.</summary>
    [Fact]
    public async Task Two_pipelines_running_at_once_both_show_their_stages_and_one_waits_on_approval()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-2", "InProgress", 2)];
        Aws.States["repo-001-staging"] =
        [
            new("Source", "st-2", "Succeeded"),
            new("Build", "st-2", "InProgress", Now.AddMinutes(-1)),
            new("Deploy", "st-1", "Succeeded"),
        ];
        Aws.Executions["repo-001-production"] = [Execution("pr-5", "InProgress", 40)];
        Aws.States["repo-001-production"] =
        [
            new("Source", "pr-5", "Succeeded"),
            new("Build", "pr-5", "Succeeded"),
            new("Approval", "pr-5", "InProgress", Now.AddMinutes(-30), AwaitingApproval: true),
            new("Deploy", "pr-4", "Succeeded"),
        ];
        await setUpAsync();

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2), Repo)!.Value;

        var staging = Named(repo, "repo-001-staging");
        Assert.Equal("running", staging.GetProperty("status").GetString());
        Assert.Equal("staging", staging.GetProperty("branch").GetString());
        Assert.Equal(["Source:done", "Build:running", "Deploy:notReached"], StageStates(staging));
        Assert.Equal(2, staging.GetProperty("stageNumber").GetInt32());
        Assert.Equal("9f3c2a1", staging.GetProperty("commit").GetString());
        Assert.Equal("Merge pull request #12", staging.GetProperty("title").GetString());

        var production = Named(repo, "repo-001-production");
        Assert.Equal("waiting", production.GetProperty("status").GetString());
        Assert.Equal(["Source:done", "Build:done", "Approval:waiting", "Deploy:notReached"], StageStates(production));
        Assert.Equal(3, production.GetProperty("stageNumber").GetInt32());

        // The Edge's Open link: the pipeline's console page, in its account's region.
        Assert.Equal(
            "https://us-west-2.console.aws.amazon.com/codesuite/codepipeline/pipelines/repo-001-production/view?region=us-west-2",
            production.GetProperty("url").GetString());
    }

    /// <summary>A failed pipeline shows its failed stage and its build's last 20 log lines, read only once.</summary>
    [Fact]
    public async Task A_failed_pipeline_shows_its_failed_stage_and_its_builds_last_20_log_lines_read_once()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-9", "Failed", 12)];
        Aws.States["repo-001-staging"] =
        [
            new("Source", "st-9", "Succeeded"),
            new("Build", "st-9", "Failed", Now.AddMinutes(-10), BuildId: "repo-001-build:7d1e", Error: "Build terminated with state: FAILED"),
            new("Deploy", "st-8", "Succeeded"),
        ];
        Aws.BuildLogs["repo-001-build:7d1e"] = [.. Enumerable.Range(1, 30).Select(line => $"log line {line}")];
        Aws.Executions["repo-001-production"] = [Execution("pr-4", "Succeeded", 120)];
        Aws.States["repo-001-production"] = [new("Source", "pr-4", "Succeeded"), new("Build", "pr-4", "Succeeded"), new("Approval", "pr-4", "Succeeded"), new("Deploy", "pr-4", "Succeeded")];
        await setUpAsync();

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2), Repo)!.Value;

        var staging = Named(repo, "repo-001-staging");
        Assert.Equal("failed", staging.GetProperty("status").GetString());
        Assert.Equal("Build", staging.GetProperty("failedStage").GetString());
        Assert.Equal("Build terminated with state: FAILED", staging.GetProperty("error").GetString());
        Assert.Equal(["Source:done", "Build:failed", "Deploy:notReached"], StageStates(staging));
        var lines = staging.GetProperty("logLines").EnumerateArray().Select(line => line.GetString()).ToArray();
        Assert.Equal(20, lines.Length);
        Assert.Equal("log line 11", lines[0]);
        Assert.Equal("log line 30", lines[^1]);

        // The latest finished run of each bound pipeline shows too, all done.
        var production = Named(repo, "repo-001-production");
        Assert.Equal("succeeded", production.GetProperty("status").GetString());
        Assert.All(StageStates(production), stage => Assert.EndsWith(":done", stage));

        // Finished runs are read once: their state and log don't change.
        await Task.Delay(1000);
        Assert.Single(Aws.Calls, call => call.Contains("logs:GetLogEvents"));
        Assert.Single(Aws.Calls, call => call.EndsWith("codepipeline:GetPipelineState repo-001-staging"));
    }

    /// <summary>Only bound pipelines are read: one Mike left out is never read and never shows.</summary>
    [Fact]
    public async Task Only_bound_pipelines_are_read_and_a_left_out_one_never_shows()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-2", "InProgress", 2)];
        Aws.States["repo-001-staging"] = [new("Source", "st-2", "InProgress", Now)];
        Aws.Executions["repo-001-production"] = [Execution("pr-5", "InProgress", 2)];
        Aws.States["repo-001-production"] = [new("Source", "pr-5", "InProgress", Now)];
        Aws.Executions["repo-001-production-copy"] = [Execution("cp-1", "InProgress", 2)];
        Aws.States["repo-001-production-copy"] = [new("Source", "cp-1", "InProgress", Now)];
        // A second pipeline on production: only the first one that isn't left out is bound.
        await setUpAsync(new FakePipeline("repo-001-production-copy", Repo, "production"));
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/left-out", new { pipelines = new[] { "repo-001-staging" } }, HttpStatusCode.NoContent);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found
            && Pipelines(found).Select(pipeline => pipeline.GetProperty("name").GetString()).SequenceEqual(["repo-001-production"])), Repo)!.Value;
        Assert.Single(Pipelines(repo));

        var callsBefore = Aws.Calls.Count;
        await Task.Delay(800);
        var later = Aws.Calls.Skip(callsBefore).ToArray();
        Assert.Contains(later, call => call.EndsWith("ListPipelineExecutions repo-001-production"));
        Assert.DoesNotContain(later, call => call.Contains("repo-001-staging") || call.Contains("repo-001-production-copy"));
    }

    /// <summary>A bound pipeline deleted from AWS stops showing; the repo's other pipeline and its account stay fine.</summary>
    [Fact]
    public async Task A_pipeline_deleted_from_AWS_stops_showing_and_breaks_nothing_else()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-2", "Succeeded", 30)];
        Aws.States["repo-001-staging"] = [new("Source", "st-2", "Succeeded")];
        Aws.Executions["repo-001-production"] = [Execution("pr-4", "Succeeded", 120)];
        Aws.States["repo-001-production"] = [new("Source", "pr-4", "Succeeded")];
        var work = await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2);

        Aws.GonePipelines["repo-001-staging"] = 0;

        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 1);
        var repo = RepoIn(sources, Repo)!.Value;
        Assert.Equal("repo-001-production", Pipelines(repo)[0].GetProperty("name").GetString());
        Assert.Equal("ok", repo.GetProperty("status").GetString());
        Assert.Equal("fresh", sources.GetProperty("aws").GetProperty("data").GetProperty("accounts").GetProperty(work).GetProperty("status").GetString());
        var health = (await AccountsAsync()).Single(account => account.GetProperty("id").GetString() == work).GetProperty("health");
        Assert.NotEqual("failing", health.GetProperty("state").GetString());
    }

    /// <summary>A profile AWS turns away marks only its own account's repos broken, and its health in Settings.</summary>
    [Fact]
    public async Task A_denied_profile_breaks_only_its_own_accounts_repos()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-2", "Succeeded", 30)];
        Aws.States["repo-001-staging"] = [new("Source", "st-2", "Succeeded")];
        var work = await setUpAsync();

        GitHub.Tokens[PersonalToken] = new FakeToken("midavis1111", "midavis1111", 3, InNinetyDays);
        GitHub.Branches[Personal] = ["main"];
        await AddGitHubAsync(PersonalToken, "GitHub · personal");
        Aws.Accounts[OtherProfile] = new FakeAwsAccount("511122233344", "arn:aws:iam::511122233344:user/wren-morningword", 1);
        Aws.Pipelines[OtherProfile] = [new("personal-main", Personal, "main")];
        Aws.Executions["personal-main"] = [Execution("pm-1", "Succeeded", 30)];
        Aws.States["personal-main"] = [new("Source", "pm-1", "Succeeded")];
        var other = (await AddAwsAsync(OtherProfile, "us-east-1")).GetProperty("account").GetProperty("id").GetString()!;
        await watchAsync(Repo, Personal);

        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } mine && Pipelines(mine).Length > 0 && RepoIn(candidate, Personal) is { } theirs && Pipelines(theirs).Length > 0);

        Aws.Accounts[Profile] = Aws.Accounts[Profile] with { DeniedAction = "codepipeline:ListPipelineExecutions" };

        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && found.GetProperty("status").GetString() == "broken");
        var aws = sources.GetProperty("aws");
        Assert.Equal("fresh", aws.GetProperty("status").GetString());
        Assert.Equal("Its profile may not read its pipelines", RepoIn(sources, Repo)!.Value.GetProperty("problem").GetString());
        Assert.Equal("ok", RepoIn(sources, Personal)!.Value.GetProperty("status").GetString());
        var accounts = aws.GetProperty("data").GetProperty("accounts");
        Assert.Equal("broken", accounts.GetProperty(work).GetProperty("status").GetString());
        Assert.Equal("fresh", accounts.GetProperty(other).GetProperty("status").GetString());

        var health = (await AccountsAsync()).Single(account => account.GetProperty("id").GetString() == work).GetProperty("health");
        Assert.Equal("failing", health.GetProperty("state").GetString());
        Assert.Equal("accessDenied", health.GetProperty("reason").GetString());
    }

    /// <summary>
    /// Beanstalk's events are read only while the pipeline's Beanstalk Deploy action runs, and the run shows its step;
    /// the finished run's last step is read once and kept (#65).
    /// </summary>
    [Fact]
    public async Task Beanstalk_is_read_only_while_the_deploy_action_runs_and_a_finished_run_once()
    {
        _stagingBeanstalk = StagingBeanstalk;
        Aws.Executions["repo-001-staging"] = [Execution("st-3", "InProgress", 10)];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "InProgress", Now.AddMinutes(-5)), new("Deploy", "st-2", "Succeeded")];
        Aws.Executions["repo-001-production"] = [Execution("pr-4", "Succeeded", 120)];
        Aws.States["repo-001-production"] = [new("Source", "pr-4", "Succeeded"), new("Build", "pr-4", "Succeeded"), new("Approval", "pr-4", "Succeeded"), new("Deploy", "pr-4", "Succeeded")];
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);
        var building = Named(RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2), Repo)!.Value, "repo-001-staging");

        // Building: no Beanstalk read, and no progress.
        await Task.Delay(800);
        Assert.Equal(0, BeanstalkCalls());
        Assert.Null(Deploy(building));

        // The Deploy action starts, and Beanstalk's update with it.
        var deployStarted = Now.AddMinutes(-2);
        Aws.BeanstalkEvents[StagingEnvironment] =
        [
            Event(Now.AddDays(-1), "Environment update completed successfully."),
            Event(deployStarted.AddSeconds(4), "Environment update is starting."),
            Event(deployStarted.AddSeconds(30), "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
            Event(deployStarted.AddSeconds(90), "Test instance passed health checks. Launching remaining new instances."),
        ];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "Succeeded"), new("Deploy", "st-3", "InProgress", deployStarted)];
        Aws.BeanstalkStatuses[StagingEnvironment] = "Updating";

        var deploying = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && Deploy(Named(found, "repo-001-staging")) is { } progress && progress.GetProperty("step").GetInt32() == 2), Repo)!.Value, "repo-001-staging");
        var deploy = Deploy(deploying)!.Value;
        // The pipeline's own deploy is what updates the environment: its run, not a config update.
        Assert.False(ConfigUpdate(deploying));
        Assert.Equal("Merge pull request #12", deploying.GetProperty("title").GetString());
        Assert.Equal(StagingEnvironment, deploy.GetProperty("environment").GetString());
        Assert.Equal("Remaining servers", deploy.GetProperty("stepName").GetString());
        Assert.Equal(5, deploy.GetProperty("steps").GetInt32());
        Assert.Contains($"{Profile} us-west-2 elasticbeanstalk:DescribeEvents {StagingEnvironment}", Aws.Calls);
        // Read again on every interval while it runs.
        var whileRunning = BeanstalkCalls();
        await Task.Delay(800);
        Assert.True(BeanstalkCalls() > whileRunning);

        // It finishes: the last step is read once, and kept.
        Aws.BeanstalkEvents[StagingEnvironment] =
        [
            .. Aws.BeanstalkEvents[StagingEnvironment],
            Event(deployStarted.AddSeconds(100), "Detached new instance(s) from temporary auto scaling group awseb-e-kv6n2zqyap-immutable-stack."),
            Event(deployStarted.AddSeconds(110), "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
            Event(deployStarted.AddSeconds(115), "Environment update completed successfully."),
        ];
        Aws.Executions["repo-001-staging"] = [new FakeExecution("st-3", "Succeeded", Now.AddMinutes(-10), Now)];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "Succeeded"), new("Deploy", "st-3", "Succeeded", Now)];
        Aws.BeanstalkStatuses[StagingEnvironment] = "Ready";

        var finished = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && Named(found, "repo-001-staging").GetProperty("status").GetString() == "succeeded"), Repo)!.Value, "repo-001-staging");
        Assert.Equal("Complete", Deploy(finished)!.Value.GetProperty("stepName").GetString());
        var once = BeanstalkCalls();
        await Task.Delay(800);
        Assert.Equal(once, BeanstalkCalls());
    }

    /// <summary>A pipeline whose Deploy action isn't Beanstalk makes no Beanstalk call, even while it deploys.</summary>
    [Fact]
    public async Task A_pipeline_without_a_Beanstalk_action_makes_no_Beanstalk_call()
    {
        Aws.Executions["repo-001-staging"] = [Execution("st-3", "InProgress", 10)];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "Succeeded"), new("Deploy", "st-3", "InProgress", Now.AddMinutes(-2))];
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);
        var staging = Named(RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length > 0), Repo)!.Value, "repo-001-staging");

        await Task.Delay(800);
        Assert.DoesNotContain(Aws.Calls, call => call.Contains("elasticbeanstalk:"));
        Assert.Null(Deploy(staging));
    }

    // Staging deployed yesterday; Beanstalk's own update (a config change in the Console) started 3 minutes ago.
    private void stagingDeployedYesterday()
    {
        _stagingBeanstalk = StagingBeanstalk;
        Aws.Executions["repo-001-staging"] = [new FakeExecution("st-2", "Succeeded", Now.AddDays(-1), Now.AddDays(-1).AddMinutes(30))];
        Aws.States["repo-001-staging"] = [new("Source", "st-2", "Succeeded"), new("Build", "st-2", "Succeeded"), new("Deploy", "st-2", "Succeeded", Now.AddDays(-1).AddMinutes(30))];
        Aws.Executions["repo-001-production"] = [Execution("pr-4", "Succeeded", 120)];
        Aws.States["repo-001-production"] = [new("Source", "pr-4", "Succeeded"), new("Build", "pr-4", "Succeeded"), new("Approval", "pr-4", "Succeeded"), new("Deploy", "pr-4", "Succeeded")];
    }

    /// <summary>
    /// A config change made outside the pipeline (the Console, the EB CLI) shows on its environment's pipeline while it
    /// runs: a "config update" run with the deploy progress line. When it ends, the pipeline shows its last real run again.
    /// </summary>
    [Fact]
    public async Task A_config_update_outside_the_pipeline_shows_on_its_pipeline_while_it_runs()
    {
        stagingDeployedYesterday();
        var updateStarted = Now.AddMinutes(-3);
        Aws.BeanstalkEvents[StagingEnvironment] =
        [
            Event(Now.AddDays(-1).AddMinutes(5), "Environment update is starting."),
            Event(Now.AddDays(-1).AddMinutes(29), "Environment update completed successfully."),
            Event(updateStarted, "Environment update is starting."),
            Event(updateStarted.AddSeconds(30), "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
            Event(updateStarted.AddSeconds(90), "Test instance passed health checks. Launching remaining new instances."),
        ];
        Aws.BeanstalkStatuses[StagingEnvironment] = "Updating";
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);

        var updating = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && ConfigUpdate(Named(found, "repo-001-staging"))), Repo)!.Value, "repo-001-staging");
        Assert.Equal("running", updating.GetProperty("status").GetString());
        Assert.Equal("staging", updating.GetProperty("branch").GetString());
        Assert.Equal(updateStarted, updating.GetProperty("startedAt").GetDateTimeOffset());
        var deploy = Deploy(updating)!.Value;
        Assert.Equal(StagingEnvironment, deploy.GetProperty("environment").GetString());
        Assert.Equal(2, deploy.GetProperty("step").GetInt32());
        Assert.Equal("Remaining servers", deploy.GetProperty("stepName").GetString());

        // It ends: back to yesterday's deploy.
        Aws.BeanstalkEvents[StagingEnvironment] = [.. Aws.BeanstalkEvents[StagingEnvironment], Event(Now, "Environment update completed successfully.")];
        Aws.BeanstalkStatuses[StagingEnvironment] = "Ready";
        var after = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && !ConfigUpdate(Named(found, "repo-001-staging"))), Repo)!.Value, "repo-001-staging");
        Assert.Equal("succeeded", after.GetProperty("status").GetString());
    }

    /// <summary>A config change that replaces no servers logs no update start: it shows as a config update with no steps.</summary>
    [Fact]
    public async Task A_config_update_without_steps_shows_without_the_progress_line()
    {
        stagingDeployedYesterday();
        Aws.BeanstalkEvents[StagingEnvironment] = [Event(Now.AddSeconds(-20), "Updating environment Laurenshope-Staging-2025's configuration settings.")];
        Aws.BeanstalkStatuses[StagingEnvironment] = "Updating";
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);

        var updating = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && ConfigUpdate(Named(found, "repo-001-staging"))), Repo)!.Value, "repo-001-staging");
        Assert.Equal("running", updating.GetProperty("status").GetString());
        Assert.Null(Deploy(updating));
    }

    /// <summary>
    /// Between deploys, one DescribeEnvironments a tick for the account finds config updates; with every environment
    /// Ready, nothing else of Beanstalk is read.
    /// </summary>
    [Fact]
    public async Task Between_deploys_one_environment_read_a_tick_and_nothing_more()
    {
        stagingDeployedYesterday();
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2);

        var before = EnvironmentCalls();
        await Task.Delay(800);
        Assert.True(EnvironmentCalls() > before);
        Assert.Contains($"{Profile} us-west-2 elasticbeanstalk:DescribeEnvironments {StagingEnvironment}", Aws.Calls);
        // The finished run's last step was read once, at the start; nothing since.
        var deployReads = BeanstalkCalls();
        await Task.Delay(800);
        Assert.Equal(deployReads, BeanstalkCalls());
    }

    /// <summary>A profile that may not read the environments shows the pipelines as before, and its account stays healthy.</summary>
    [Fact]
    public async Task A_denied_environment_read_breaks_nothing()
    {
        stagingDeployedYesterday();
        Aws.BeanstalkStatuses[StagingEnvironment] = "Updating";
        var work = await setUpAsync();
        Aws.Accounts[Profile] = Aws.Accounts[Profile] with { DeniedAction = "elasticbeanstalk:DescribeEnvironments" };
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2);

        await Task.Delay(800);
        Assert.Contains(Aws.Calls, call => call.Contains("elasticbeanstalk:DescribeEnvironments"));
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length == 2), Repo)!.Value;
        Assert.Equal("ok", repo.GetProperty("status").GetString());
        var staging = Named(repo, "repo-001-staging");
        Assert.Equal("succeeded", staging.GetProperty("status").GetString());
        Assert.False(ConfigUpdate(staging));
        var health = (await AccountsAsync()).Single(account => account.GetProperty("id").GetString() == work).GetProperty("health");
        Assert.NotEqual("failing", health.GetProperty("state").GetString());
    }

    /// <summary>
    /// While deploying, the run shows its new servers healthy out of those serving when the update started (#67), and an
    /// estimated finish from the environment's past deploys (#69), whose events are read once for the deploy, not every tick.
    /// </summary>
    [Fact]
    public async Task A_deploying_run_shows_its_server_counts_and_finish_and_reads_history_once()
    {
        _stagingBeanstalk = StagingBeanstalk;
        var deployStarted = Now.AddMinutes(-5);
        Aws.Executions["repo-001-staging"] = [Execution("st-3", "InProgress", 10)];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "Succeeded"), new("Deploy", "st-3", "InProgress", deployStarted)];
        // Three past deploys, each 10, 8, 2 and 5 minutes a step.
        AwsBeanstalkEvent[] past(DateTimeOffset at) =>
        [
            Event(at, "Environment update is starting."),
            Event(at.AddMinutes(10), "Test instance passed health checks. Launching remaining new instances."),
            Event(at.AddMinutes(18), "Detached new instance(s) from temporary auto scaling group awseb-immutable-stack."),
            Event(at.AddMinutes(20), "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
            Event(at.AddMinutes(25), "Environment update completed successfully."),
        ];
        Aws.BeanstalkEvents[StagingEnvironment] =
        [
            .. past(Now.AddDays(-21)), .. past(Now.AddDays(-14)), .. past(Now.AddDays(-7)),
            Event(deployStarted.AddSeconds(4), "Environment update is starting."),
            Event(deployStarted.AddSeconds(30), "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
            Event(deployStarted.AddSeconds(60), "Test instance passed health checks. Launching remaining new instances."),
        ];
        var oldLaunch = Now.AddDays(-7);
        Aws.BeanstalkInstances[StagingEnvironment] =
        [
            new("i-old1", "Ok", oldLaunch, "v-old"), new("i-old2", "Ok", oldLaunch, "v-old"), new("i-old3", "Ok", oldLaunch, "v-old"),
            new("i-test", "Ok", deployStarted.AddSeconds(40), "v-new"),
            new("i-new2", "Pending", deployStarted.AddSeconds(70), "v-new"),
        ];
        await setUpAsync();
        await using var stream = await BoardStream.OpenAsync(Server);

        var deploying = Named(RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } found && Deploy(Named(found, "repo-001-staging")) is { } progress && progress.GetProperty("step").GetInt32() == 2), Repo)!.Value, "repo-001-staging");
        var deploy = Deploy(deploying)!.Value;
        Assert.Equal(1, deploy.GetProperty("healthy").GetInt32());
        Assert.Equal(3, deploy.GetProperty("target").GetInt32());
        Assert.Equal(JsonValueKind.Null, deploy.GetProperty("shutDown").ValueKind);
        Assert.False(deploy.GetProperty("failed").GetBoolean());
        Assert.Equal(deployStarted.AddSeconds(4), deploy.GetProperty("startedAt").GetDateTimeOffset());
        // Step 2 started 4 minutes ago: 4 of its 8 left, then 2 and 5.
        var finishAt = deploy.GetProperty("finishAt").GetDateTimeOffset();
        Assert.InRange(finishAt, Now.AddMinutes(11).AddSeconds(-1), Now.AddMinutes(11).AddSeconds(1));
        Assert.Contains($"{Profile} us-west-2 elasticbeanstalk:DescribeInstancesHealth {StagingEnvironment}", Aws.Calls);

        // Ticks go on reading the events since the update and the instances, but the history only the once.
        var reads = Aws.BeanstalkEventReads.Count;
        await Task.Delay(800);
        Assert.True(Aws.BeanstalkEventReads.Count > reads);
        Assert.Single(Aws.BeanstalkEventReads, read => read.Since < Now.AddDays(-1));
    }

    /// <summary>
    /// A profile that may not read Beanstalk (any of its reads) shows the pipeline as before, without progress, and its
    /// account stays healthy and its repo ok (#71).
    /// </summary>
    [Theory]
    [InlineData("elasticbeanstalk:DescribeEvents")]
    [InlineData("elasticbeanstalk:DescribeInstancesHealth")]
    public async Task A_denied_Beanstalk_read_drops_the_progress_and_breaks_nothing(string denied)
    {
        _stagingBeanstalk = StagingBeanstalk;
        Aws.Executions["repo-001-staging"] = [Execution("st-3", "InProgress", 10)];
        Aws.States["repo-001-staging"] = [new("Source", "st-3", "Succeeded"), new("Build", "st-3", "Succeeded"), new("Deploy", "st-3", "InProgress", Now.AddMinutes(-2))];
        Aws.BeanstalkEvents[StagingEnvironment] = [Event(Now.AddMinutes(-2), "Environment update is starting.")];
        var work = await setUpAsync();
        Aws.Accounts[Profile] = Aws.Accounts[Profile] with { DeniedAction = denied };
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length > 0);

        await Task.Delay(800);
        Assert.Contains(Aws.Calls, call => call.Contains(denied));
        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && Pipelines(found).Length > 0);
        var repo = RepoIn(sources, Repo)!.Value;
        Assert.Equal("ok", repo.GetProperty("status").GetString());
        var staging = Named(repo, "repo-001-staging");
        Assert.Equal("running", staging.GetProperty("status").GetString());
        Assert.Null(Deploy(staging));
        var health = (await AccountsAsync()).Single(account => account.GetProperty("id").GetString() == work).GetProperty("health");
        Assert.NotEqual("failing", health.GetProperty("state").GetString());
    }
}
