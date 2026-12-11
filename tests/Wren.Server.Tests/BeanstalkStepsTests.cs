namespace Wren.Server.Tests;

/// <summary>
/// The Beanstalk step parser (#65): event lists from real immutable deploys, read with DescribeEvents on 2026-12-10 and
/// 2026-12-11, give the right step at each point.
/// </summary>
public sealed class BeanstalkStepsTests
{
    private const string Production = "LaurensHope-Production-2025";
    private const string Staging = "Laurenshope-Staging-2025";

    /// <summary>Production, 3 servers, 2026-12-10: 46 minutes, with a Degraded health event mid-deploy that cleared by itself.</summary>
    private static readonly AwsBeanstalkEvent[] ProductionDeploy = Events(
        ("2026-12-10T13:10:00Z", "INFO", "Environment update completed successfully."),
        ("2026-12-10T13:28:18Z", "INFO", "Environment update is starting."),
        ("2026-12-10T13:28:29Z", "INFO", "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
        ("2026-12-10T13:28:44Z", "INFO", "Created temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup-yptifcvH5QGd."),
        ("2026-12-10T13:36:10Z", "INFO", "Added instance [i-0f20c98e71e14db09] to your environment."),
        ("2026-12-10T13:39:10Z", "WARN", "Environment health has transitioned from Ok to Warning. Instance initialization failed on 1 out of 4 instances. Application update in progress (running for 10 minutes)."),
        ("2026-12-10T13:44:43Z", "INFO", "Started Application Update"),
        ("2026-12-10T13:45:13Z", "INFO", "Adding new instance(s) (i-0f20c98e71e14db09) to the load balancer."),
        ("2026-12-10T13:45:14Z", "INFO", "Waiting for instance(s) (i-0f20c98e71e14db09) to pass health checks. "),
        ("2026-12-10T13:46:10Z", "INFO", "Environment health has transitioned from Warning to Info. Application update in progress on 1 instance. 0 out of 1 instance completed (running for 17 minutes)."),
        ("2026-12-10T13:47:33Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-12-10T13:54:09Z", "INFO", "Added instances [i-017562d3e5c92a32a, i-066529f605a6693cf] to your environment."),
        ("2026-12-10T13:58:09Z", "WARN", "Environment health has transitioned from Info to Degraded. Instance initialization failed on 2 out of 6 instances. Application update in progress on 1 instance. 0 out of 1 instance completed (running for 29 minutes)."),
        ("2026-12-10T14:02:38Z", "INFO", "Successfully launched all instances."),
        ("2026-12-10T14:02:39Z", "INFO", "Waiting for instance(s) (i-017562d3e5c92a32a,i-066529f605a6693cf,i-0f20c98e71e14db09) to pass health checks. "),
        ("2026-12-10T14:04:32Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup-yptifcvH5QGd."),
        ("2026-12-10T14:04:35Z", "INFO", "Attached new instance(s) to the permanent auto scaling group awseb-e-utpwyse3ke-stack-AWSEBAutoScalingGroup-wBM64BtfcNRM."),
        ("2026-12-10T14:05:02Z", "INFO", "Starting post-deployment configuration on new instances."),
        ("2026-12-10T14:06:40Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-12-10T14:08:09Z", "INFO", "Removed instance [i-06c99048230d37cf8] from your environment."),
        ("2026-12-10T14:11:09Z", "INFO", "Removed instance [i-05a02e146b3058eaa] from your environment."),
        ("2026-12-10T14:14:09Z", "INFO", "Removed instance [i-025c8d34a34247c27] from your environment."),
        ("2026-12-10T14:14:30Z", "INFO", "New application version was deployed to running EC2 instances."),
        ("2026-12-10T14:14:30Z", "INFO", "Environment update completed successfully."),
        ("2026-12-10T14:15:09Z", "INFO", "Environment health has transitioned from Info to Ok. Application update completed 25 seconds ago and took 46 minutes."));

    /// <summary>Staging, one server, 2026-12-11: no "Test instance passed" event.</summary>
    private static readonly AwsBeanstalkEvent[] StagingDeploy = Events(
        ("2026-12-11T03:05:02Z", "INFO", "Environment update is starting."),
        ("2026-12-11T03:05:44Z", "INFO", "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
        ("2026-12-11T03:05:59Z", "INFO", "Created temporary auto scaling group awseb-e-kv6n2zqyap-immutable-stack-AWSEBAutoScalingGroup-TOlAFXovmaXj."),
        ("2026-12-11T03:12:44Z", "INFO", "Added instance [i-0ed946f6cfcc92489] to your environment."),
        ("2026-12-11T03:16:44Z", "WARN", "Environment health has transitioned from Ok to Degraded. Instance initialization failed on 1 out of 2 instances. Configuration update in progress (running for 11 minutes)."),
        ("2026-12-11T03:28:13Z", "INFO", "Waiting for instance(s) (i-0ed946f6cfcc92489) to pass health checks. "),
        ("2026-12-11T03:30:06Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-kv6n2zqyap-immutable-stack-AWSEBAutoScalingGroup-TOlAFXovmaXj."),
        ("2026-12-11T03:30:10Z", "INFO", "Attached new instance(s) to the permanent auto scaling group awseb-e-kv6n2zqyap-stack-AWSEBAutoScalingGroup-SVWnq5olkheV."),
        ("2026-12-11T03:32:20Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-12-11T03:33:43Z", "INFO", "Removed instance [i-02ea69dd527e96c8b] from your environment."),
        ("2026-12-11T03:34:18Z", "INFO", "Environment update completed successfully."));

    private static readonly DateTimeOffset ProductionDeployAction = DateTimeOffset.Parse("2026-12-10T13:28:10Z");
    private static readonly DateTimeOffset StagingDeployAction = DateTimeOffset.Parse("2026-12-11T03:04:58Z");

    private static AwsBeanstalkEvent[] Events(params (string At, string Severity, string Message)[] events) =>
        [.. events.Select(item => new AwsBeanstalkEvent(DateTimeOffset.Parse(item.At), item.Severity, item.Message))];

    /// <summary>The step after the events up to and including <paramref name="at"/>, as "2 of 5 Remaining servers".</summary>
    private static string? StepAt(AwsBeanstalkEvent[] events, string environment, DateTimeOffset after, string at, int? servers = null)
    {
        var until = DateTimeOffset.Parse(at);
        // DescribeEvents answers newest first: the parser must not depend on the order.
        var seen = events.Where(item => item.At <= until).Reverse().ToList();
        return BeanstalkSteps.Read(environment, seen, after, servers) is { } deploy ? $"{deploy.Step} of {deploy.Steps} {deploy.StepName}" : null;
    }

    /// <summary>Production's deploy goes through the five steps, each from its own event; health warnings change nothing.</summary>
    [Theory]
    [InlineData("2026-12-10T13:28:18Z", "1 of 5 Test server")]
    [InlineData("2026-12-10T13:39:10Z", "1 of 5 Test server")]
    [InlineData("2026-12-10T13:47:33Z", "2 of 5 Remaining servers")]
    [InlineData("2026-12-10T13:58:09Z", "2 of 5 Remaining servers")]
    [InlineData("2026-12-10T14:04:32Z", "3 of 5 Switching over")]
    [InlineData("2026-12-10T14:06:40Z", "4 of 5 Live and cleaning up")]
    [InlineData("2026-12-10T14:11:09Z", "4 of 5 Live and cleaning up")]
    [InlineData("2026-12-10T14:15:09Z", "5 of 5 Complete")]
    public void Production_goes_through_the_five_steps(string at, string step) =>
        Assert.Equal(step, StepAt(ProductionDeploy, Production, ProductionDeployAction, at));

    /// <summary>Before Beanstalk logs this run's update start, there is nothing to show: the earlier update isn't this run's.</summary>
    [Fact]
    public void Before_the_update_starts_there_is_no_step() =>
        Assert.Null(StepAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T13:28:17Z"));

    /// <summary>The environment is named on the progress.</summary>
    [Fact]
    public void The_progress_names_its_environment() =>
        Assert.Equal(Production, BeanstalkSteps.Read(Production, ProductionDeploy, ProductionDeployAction, null)!.Environment);

    /// <summary>
    /// A single-server environment has no remaining servers: once it switches over without a test-server pass it is known
    /// to be single-server, and counts four steps.
    /// </summary>
    [Theory]
    [InlineData("2026-12-11T03:16:44Z", "1 of 5 Test server")]
    [InlineData("2026-12-11T03:30:06Z", "2 of 4 Switching over")]
    [InlineData("2026-12-11T03:32:20Z", "3 of 4 Live and cleaning up")]
    [InlineData("2026-12-11T03:34:18Z", "4 of 4 Complete")]
    public void A_single_server_deploy_skips_the_remaining_servers(string at, string step) =>
        Assert.Equal(step, StepAt(StagingDeploy, Staging, StagingDeployAction, at));

    /// <summary>When the server count is known to be one, the single-server steps show from the start.</summary>
    [Fact]
    public void A_known_single_server_shows_its_own_first_step() =>
        Assert.Equal("1 of 4 New server", StepAt(StagingDeploy, Staging, StagingDeployAction, "2026-12-11T03:12:44Z", servers: 1));

    /// <summary>A message the parser doesn't know changes nothing.</summary>
    [Fact]
    public void An_unknown_message_changes_nothing()
    {
        AwsBeanstalkEvent[] events =
        [
            .. ProductionDeploy.Where(item => item.At <= DateTimeOffset.Parse("2026-12-10T13:47:33Z")),
            new(DateTimeOffset.Parse("2026-12-10T13:50:00Z"), "INFO", "Something Beanstalk has never said before."),
        ];
        Assert.Equal("2 of 5 Remaining servers", StepAt(events, Production, ProductionDeployAction, "2026-12-10T13:50:00Z"));
    }

    // ---- Server counts (#67) ----

    private static readonly DateTimeOffset OldLaunch = DateTimeOffset.Parse("2026-11-24T12:50:00Z");

    private static AwsInstanceHealth Instance(string id, string health, string launchedAt) =>
        new(id, health, DateTimeOffset.Parse(launchedAt), "code-pipeline-new");

    private static AwsInstanceHealth Old(string id) => new(id, "Ok", OldLaunch, "code-pipeline-old");

    private static readonly AwsInstanceHealth[] ProductionOld = [Old("i-06c99048230d37cf8"), Old("i-05a02e146b3058eaa"), Old("i-025c8d34a34247c27")];

    private static BeanstalkDeployView ReadAt(AwsBeanstalkEvent[] events, string environment, DateTimeOffset after, string at, IReadOnlyList<AwsInstanceHealth>? instances, int? servers = null)
    {
        var until = DateTimeOffset.Parse(at);
        return BeanstalkSteps.Read(environment, events.Where(item => item.At <= until).Reverse(), after, servers, instances)!;
    }

    private static string Counts(BeanstalkDeployView deploy) => $"{deploy.Healthy} of {deploy.Target}";

    /// <summary>Before the test server is up: none of the three old servers is new.</summary>
    [Fact]
    public void Before_the_test_server_is_healthy_none_of_three_is() =>
        Assert.Equal("0 of 3", Counts(ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T13:36:10Z",
            [.. ProductionOld, Instance("i-0f20c98e71e14db09", "Pending", "2026-12-10T13:28:43Z")])));

    /// <summary>The test server passed: one of three.</summary>
    [Fact]
    public void The_test_server_passing_is_one_of_three() =>
        Assert.Equal("1 of 3", Counts(ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T13:47:33Z",
            [.. ProductionOld, Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z")])));

    /// <summary>A new server that isn't Ok yet (Warning, Degraded, Pending) isn't counted healthy.</summary>
    [Fact]
    public void A_new_server_not_yet_ok_isnt_healthy() =>
        Assert.Equal("1 of 3", Counts(ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T13:58:09Z",
        [
            .. ProductionOld,
            Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z"),
            Instance("i-017562d3e5c92a32a", "Degraded", "2026-12-10T13:47:42Z"),
            Instance("i-066529f605a6693cf", "Pending", "2026-12-10T13:47:42Z"),
        ])));

    /// <summary>All three new servers up and Ok, before switching over: three of three.</summary>
    [Fact]
    public void All_new_servers_ok_is_three_of_three() =>
        Assert.Equal("3 of 3", Counts(ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:04:32Z",
        [
            .. ProductionOld,
            Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z"),
            Instance("i-017562d3e5c92a32a", "Ok", "2026-12-10T13:47:42Z"),
            Instance("i-066529f605a6693cf", "Ok", "2026-12-10T13:47:42Z"),
        ])));

    /// <summary>
    /// Once the old servers are gone, the target is still the three that served when the update started: those shut down
    /// count toward it.
    /// </summary>
    [Fact]
    public void After_the_old_servers_are_shut_down_the_target_stays_three()
    {
        var deploy = ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:15:09Z",
        [
            Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z"),
            Instance("i-017562d3e5c92a32a", "Ok", "2026-12-10T13:47:42Z"),
            Instance("i-066529f605a6693cf", "Ok", "2026-12-10T13:47:42Z"),
        ]);
        Assert.Equal("3 of 3", Counts(deploy));
        Assert.Equal(3, deploy.ShutDown);
    }

    /// <summary>A single-server environment, complete: one of one, its four steps.</summary>
    [Fact]
    public void A_single_server_environment_is_one_of_one()
    {
        var deploy = ReadAt(StagingDeploy, Staging, StagingDeployAction, "2026-12-11T03:34:18Z", [Instance("i-0ed946f6cfcc92489", "Ok", "2026-12-11T03:06:10Z")]);
        Assert.Equal("1 of 1", Counts(deploy));
        Assert.Equal(4, deploy.Steps);
    }

    /// <summary>One old server serving when the update started makes it single-server from its first step.</summary>
    [Fact]
    public void One_old_server_reads_single_server_from_the_start()
    {
        var deploy = ReadAt(StagingDeploy, Staging, StagingDeployAction, "2026-12-11T03:12:44Z",
            [Old("i-02ea69dd527e96c8b"), Instance("i-0ed946f6cfcc92489", "Pending", "2026-12-11T03:06:10Z")]);
        Assert.Equal("1 of 4 New server", $"{deploy.Step} of {deploy.Steps} {deploy.StepName}");
        Assert.Equal("0 of 1", Counts(deploy));
    }

    /// <summary>A known server count wins over what the instances say.</summary>
    [Fact]
    public void A_known_server_count_is_the_target() =>
        Assert.Equal(3, ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:11:09Z", [], servers: 3).Target);

    /// <summary>
    /// Admin, 2026-12-11: Wren started while the old servers were being terminated, when one had already left the
    /// instance list but no "Removed instance" was logged yet, so it counted one server. A test server passed, so there
    /// were remaining servers: it is never single-server.
    /// </summary>
    [Fact]
    public void A_deploy_whose_test_server_passed_is_never_single_server()
    {
        var deploy = ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:07:00Z",
        [
            Old("i-025c8d34a34247c27"),
            Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z"),
            Instance("i-017562d3e5c92a32a", "Ok", "2026-12-10T13:47:42Z"),
            Instance("i-066529f605a6693cf", "Ok", "2026-12-10T13:47:42Z"),
        ]);
        Assert.Equal("4 of 5 Live and cleaning up", $"{deploy.Step} of {deploy.Steps} {deploy.StepName}");
    }

    /// <summary>A remembered count that read too low grows as the old servers' removals are logged.</summary>
    [Fact]
    public void A_remembered_count_too_low_grows_with_the_removals() =>
        Assert.Equal(3, ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:14:09Z",
        [
            Instance("i-0f20c98e71e14db09", "Ok", "2026-12-10T13:28:43Z"),
            Instance("i-017562d3e5c92a32a", "Ok", "2026-12-10T13:47:42Z"),
            Instance("i-066529f605a6693cf", "Ok", "2026-12-10T13:47:42Z"),
        ], servers: 1).Target);

    /// <summary>Without instance health, the counts aren't known.</summary>
    [Fact]
    public void Without_instance_health_the_counts_are_unknown()
    {
        var deploy = ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T13:47:33Z", null);
        Assert.Null(deploy.Healthy);
        Assert.Null(deploy.Target);
    }

    /// <summary>Production 2026-12-10's three "Removed instance" events after step 4 started, one by one.</summary>
    [Theory]
    [InlineData("2026-12-10T14:04:32Z", null)]
    [InlineData("2026-12-10T14:06:40Z", 0)]
    [InlineData("2026-12-10T14:08:09Z", 1)]
    [InlineData("2026-12-10T14:11:09Z", 2)]
    [InlineData("2026-12-10T14:14:09Z", 3)]
    [InlineData("2026-12-10T14:15:09Z", 3)]
    public void Old_servers_shut_down_count_from_step_4(string at, int? shutDown) =>
        Assert.Equal(shutDown, ReadAt(ProductionDeploy, Production, ProductionDeployAction, at, null).ShutDown);

    /// <summary>One "Removed instances" event naming two counts both.</summary>
    [Fact]
    public void A_removed_event_naming_two_servers_counts_both()
    {
        AwsBeanstalkEvent[] events =
        [
            .. ProductionDeploy.Where(item => item.At <= DateTimeOffset.Parse("2026-12-10T14:06:40Z")),
            new(DateTimeOffset.Parse("2026-12-10T14:08:09Z"), "INFO", "Removed instances [i-06c99048230d37cf8, i-05a02e146b3058eaa] from your environment."),
        ];
        Assert.Equal(2, ReadAt(events, Production, ProductionDeployAction, "2026-12-10T14:08:09Z", null).ShutDown);
    }

    // ---- Start, finish and failure (#71) ----

    /// <summary>The admin deploy that failed on its test server, 2026-11-24 (UTC).</summary>
    private static readonly AwsBeanstalkEvent[] AdminFailure = Events(
        ("2026-11-24T03:08:59.132Z", "INFO", "Environment update is starting."),
        ("2026-11-24T03:09:42.287Z", "INFO", "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
        ("2026-11-24T03:09:57.941Z", "INFO", "Created temporary auto scaling group awseb-e-dei3sfehed-immutable-stack-AWSEBAutoScalingGroup-xu3X4fb31np0."),
        ("2026-11-24T03:17:44.056Z", "INFO", "Added instance [i-07eb6135f243f75e5] to your environment."),
        ("2026-11-24T03:18:44.079Z", "WARN", "Environment health has transitioned from Ok to Warning. Application update in progress (running for 9 minutes). 12.5 % of the requests to the ELB are failing with HTTP 5xx. Insufficient request rate (4.0 requests/min) to determine application health (8 minutes ago). 1 out of 3 instances are impacted"),
        ("2026-11-24T03:19:43.991Z", "INFO", "Environment health has transitioned from Warning to Ok. Application update in progress (running for 10 minutes)."),
        ("2026-11-24T03:20:44.028Z", "WARN", "Environment health has transitioned from Ok to Degraded. Instance initialization failed on 1 out of 3 instances. Application update in progress (running for 11 minutes)."),
        ("2026-11-24T03:28:37.646Z", "ERROR", "[Instance: i-07eb6135f243f75e5] Command failed on instance. An unexpected error has occurred [ErrorCode: 0000000001]."),
        ("2026-11-24T03:28:37.705Z", "INFO", "Command execution completed on all instances. Summary: [Successful: 0, Failed: 1]."),
        ("2026-11-24T03:28:37.794Z", "ERROR", "Unsuccessful command execution on instance id(s) 'i-07eb6135f243f75e5'. Aborting the operation."),
        ("2026-11-24T03:28:38.144Z", "ERROR", "Failed to deploy application."),
        ("2026-11-24T03:28:43.700Z", "INFO", "Environment health has transitioned from Degraded to Info. Application update in progress on 1 instance. 0 out of 1 instance completed (running for 19 minutes)."),
        ("2026-11-24T03:29:09.231Z", "ERROR", "[Instance: i-07eb6135f243f75e5] Command failed on instance. An unexpected error has occurred [ErrorCode: 0000000001]."),
        ("2026-11-24T03:29:09.300Z", "INFO", "Command execution completed on all instances. Summary: [Successful: 0, Failed: 1]."),
        ("2026-11-24T03:29:09.850Z", "INFO", "Deployment failed. Terminating new instances and temporary Auto Scaling group."),
        ("2026-11-24T03:29:43.747Z", "WARN", "Environment health has transitioned from Info to Degraded. Incorrect application version found on 1 out of 3 instances. Expected version \"code-pipeline-1795\" (deployment 41)."),
        ("2026-11-24T03:33:43.622Z", "INFO", "Removed instance [i-07eb6135f243f75e5] from your environment."));

    private static readonly DateTimeOffset AdminDeployAction = DateTimeOffset.Parse("2026-11-24T03:08:55Z");

    /// <summary>The admin failure: failed at step 1, the test server, with its first error whole, finished at the failure.</summary>
    [Fact]
    public void The_admin_failure_failed_at_step_1_with_its_first_error()
    {
        var deploy = BeanstalkSteps.Read("LaurensHope-Production-Admin-2025", AdminFailure.Reverse(), AdminDeployAction, null)!;
        Assert.True(deploy.Failed);
        Assert.Equal(1, deploy.Step);
        Assert.Equal("Test server", deploy.StepName);
        Assert.Equal("[Instance: i-07eb6135f243f75e5] Command failed on instance. An unexpected error has occurred [ErrorCode: 0000000001].", deploy.Error);
        Assert.Equal(DateTimeOffset.Parse("2026-11-24T03:08:59.132Z"), deploy.StartedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-11-24T03:28:38.144Z"), deploy.FinishedAt);
        Assert.Null(deploy.ShutDown);
        Assert.Null(deploy.FinishAt);
    }

    /// <summary>Errors logged before the failure isn't known yet are not a failure on their own.</summary>
    [Fact]
    public void An_error_before_the_failure_event_isnt_a_failure_yet()
    {
        var deploy = BeanstalkSteps.Read("LaurensHope-Production-Admin-2025",
            AdminFailure.Where(item => item.At < DateTimeOffset.Parse("2026-11-24T03:28:38Z")), AdminDeployAction, null)!;
        Assert.False(deploy.Failed);
        Assert.Null(deploy.Error);
        Assert.Null(deploy.FinishedAt);
    }

    /// <summary>The failure's error is trimmed of whitespace.</summary>
    [Fact]
    public void The_error_is_trimmed()
    {
        AwsBeanstalkEvent[] events =
        [
            new(DateTimeOffset.Parse("2026-11-24T03:08:59Z"), "INFO", "Environment update is starting."),
            new(DateTimeOffset.Parse("2026-11-24T03:20:00Z"), "ERROR", "  Something broke on the instance. \n"),
            new(DateTimeOffset.Parse("2026-11-24T03:20:01Z"), "ERROR", "Failed to deploy application."),
        ];
        Assert.Equal("Something broke on the instance.", BeanstalkSteps.Read("Admin", events, AdminDeployAction, null)!.Error);
    }

    /// <summary>"Deployment failed. Terminating new instances" alone is a failure too, at the step it was on.</summary>
    [Fact]
    public void Deployment_failed_terminating_new_instances_is_a_failure()
    {
        AwsBeanstalkEvent[] events =
        [
            .. ProductionDeploy.Where(item => item.At <= DateTimeOffset.Parse("2026-12-10T13:58:09Z")),
            new(DateTimeOffset.Parse("2026-12-10T14:00:00Z"), "INFO", "Deployment failed. Terminating new instances and temporary Auto Scaling group."),
        ];
        var deploy = BeanstalkSteps.Read(Production, events, ProductionDeployAction, null)!;
        Assert.True(deploy.Failed);
        Assert.Equal(2, deploy.Step);
        Assert.Null(deploy.Error);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T14:00:00Z"), deploy.FinishedAt);
    }

    /// <summary>Production 2026-12-10's Degraded health mid-deploy is not a failure, nor is anything else in that deploy.</summary>
    [Theory]
    [InlineData("2026-12-10T13:39:10Z")]
    [InlineData("2026-12-10T13:58:09Z")]
    [InlineData("2026-12-10T14:15:09Z")]
    public void A_degraded_health_event_mid_deploy_is_not_a_failure(string at)
    {
        var deploy = ReadAt(ProductionDeploy, Production, ProductionDeployAction, at, null);
        Assert.False(deploy.Failed);
        Assert.Null(deploy.Error);
    }

    /// <summary>Started at the update's start, finished at its completion; running has no finish.</summary>
    [Fact]
    public void Started_and_finished_come_from_the_update_start_and_completion()
    {
        var running = ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:11:09Z", null);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T13:28:18Z"), running.StartedAt);
        Assert.Null(running.FinishedAt);
        var complete = ReadAt(ProductionDeploy, Production, ProductionDeployAction, "2026-12-10T14:15:09Z", null);
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T14:14:30Z"), complete.FinishedAt);
    }

    // ---- Finish time (#69) ----

    /// <summary>
    /// Production's update events since 2026-11-03, read with DescribeEvents on 2026-12-11: seven immutable deploys,
    /// one quick configuration update (2026-11-17 14:49) that isn't a deploy, and noise in between.
    /// </summary>
    private static readonly AwsBeanstalkEvent[] ProductionHistory = Events(
        ("2026-11-03T11:36:03Z", "INFO", "Environment update is starting."),
        ("2026-11-03T11:36:40Z", "INFO", "Immutable deployment policy enabled. Launching one instance with the new settings to verify health."),
        ("2026-11-03T11:54:28Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-03T12:11:27Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-03T12:13:16Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-03T12:21:07Z", "INFO", "Environment update completed successfully."),
        ("2026-11-04T11:00:44Z", "INFO", "Environment update is starting."),
        ("2026-11-04T11:19:58Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-04T11:35:56Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-04T11:37:45Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-04T11:45:36Z", "INFO", "Environment update completed successfully."),
        ("2026-11-06T12:06:43Z", "INFO", "Environment update is starting."),
        ("2026-11-06T12:27:11Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-06T12:40:00Z", "WARN", "Environment health has transitioned from Info to Degraded. Instance initialization failed on 2 out of 6 instances."),
        ("2026-11-06T12:46:11Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-06T12:48:19Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-06T12:56:09Z", "INFO", "Environment update completed successfully."),
        ("2026-11-17T13:40:55Z", "INFO", "Environment update is starting."),
        ("2026-11-17T14:01:40Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-17T14:19:39Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-17T14:21:29Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-17T14:29:20Z", "INFO", "Environment update completed successfully."),
        ("2026-11-17T14:49:10Z", "INFO", "Environment update is starting."),
        ("2026-11-17T14:49:59Z", "INFO", "Environment update completed successfully."),
        ("2026-11-18T12:37:37Z", "INFO", "Environment update is starting."),
        ("2026-11-18T12:57:21Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-18T13:16:21Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-18T13:18:29Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-18T13:26:20Z", "INFO", "Environment update completed successfully."),
        ("2026-11-19T12:20:09Z", "INFO", "Environment update is starting."),
        ("2026-11-19T12:38:23Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-19T12:55:22Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-19T12:57:10Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-19T13:05:01Z", "INFO", "Environment update completed successfully."),
        ("2026-11-24T12:30:35Z", "INFO", "Environment update is starting."),
        ("2026-11-24T12:48:47Z", "INFO", "Test instance passed health checks. Launching remaining new instances."),
        ("2026-11-24T13:06:47Z", "INFO", "Detached new instance(s) from temporary auto scaling group awseb-e-utpwyse3ke-immutable-stack-AWSEBAutoScalingGroup."),
        ("2026-11-24T13:08:55Z", "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ("2026-11-24T13:16:45Z", "INFO", "Environment update completed successfully."));

    private static readonly DateTimeOffset ProductionStarted = DateTimeOffset.Parse("2026-12-10T13:28:18Z");

    private static BeanstalkHistory History(params AwsBeanstalkEvent[] events) => BeanstalkHistory.From(events.Reverse(), ProductionStarted);

    private static DateTimeOffset? FinishAt(string now, BeanstalkHistory history, string? eventsUntil = null)
    {
        var at = DateTimeOffset.Parse(now);
        var until = eventsUntil is null ? at : DateTimeOffset.Parse(eventsUntil);
        return BeanstalkSteps.Read(Production, ProductionDeploy.Where(item => item.At <= until), ProductionDeployAction, 3, null, history, at)!.FinishAt;
    }

    /// <summary>Each step's median across the seven past deploys; the quick configuration update isn't one.</summary>
    [Fact]
    public void The_medians_come_from_the_past_deploys()
    {
        var history = History(ProductionHistory);
        Assert.Equal(7, history.Deploys);
        Assert.Equal(
            [TimeSpan.Parse("00:19:14"), TimeSpan.Parse("00:17:59"), TimeSpan.Parse("00:01:50"), TimeSpan.Parse("00:07:51")],
            history.Medians);
    }

    /// <summary>The deploy being read, and anything after it, isn't its own history.</summary>
    [Fact]
    public void The_current_deploy_isnt_in_its_own_history() =>
        Assert.Equal(7, History([.. ProductionHistory, .. ProductionDeploy]).Deploys);

    /// <summary>A failed past deploy isn't a successful one.</summary>
    [Fact]
    public void A_failed_past_deploy_doesnt_count()
    {
        AwsBeanstalkEvent[] failed =
        [
            new(DateTimeOffset.Parse("2026-11-25T10:00:00Z"), "INFO", "Environment update is starting."),
            new(DateTimeOffset.Parse("2026-11-25T10:20:00Z"), "ERROR", "Failed to deploy application."),
            new(DateTimeOffset.Parse("2026-11-25T10:21:00Z"), "INFO", "Deployment failed. Terminating new instances and temporary Auto Scaling group."),
        ];
        Assert.Equal(7, History([.. ProductionHistory, .. failed]).Deploys);
    }

    /// <summary>At the update's start, the finish is the sum of the medians: 46 min 54 s, about when it really finished (14:14:30).</summary>
    [Fact]
    public void At_the_start_the_finish_is_the_sum_of_the_medians() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T14:15:12Z"), FinishAt("2026-12-10T13:28:18Z", History(ProductionHistory)));

    /// <summary>Partway into a step, the time spent comes off that step's median.</summary>
    [Fact]
    public void Partway_into_a_step_its_time_spent_comes_off() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T14:15:12Z"), FinishAt("2026-12-10T13:40:00Z", History(ProductionHistory)));

    /// <summary>A step running longer than its median pushes the finish later, never earlier.</summary>
    [Fact]
    public void A_slow_step_pushes_the_finish_later_never_earlier()
    {
        var history = History(ProductionHistory);
        var onTime = FinishAt("2026-12-10T13:40:00Z", history, "2026-12-10T13:46:10Z");
        // 21 min 42 s into the test server's step, past its 19 min 14 s median.
        var late = FinishAt("2026-12-10T13:50:00Z", history, "2026-12-10T13:46:10Z");
        var later = FinishAt("2026-12-10T13:55:00Z", history, "2026-12-10T13:46:10Z");
        Assert.Equal(DateTimeOffset.Parse("2026-12-10T14:17:40Z"), late);
        Assert.True(late > onTime);
        Assert.True(later > late);
    }

    /// <summary>Fewer than three past deploys give no finish time.</summary>
    [Fact]
    public void Fewer_than_three_past_deploys_give_no_finish()
    {
        var two = History([.. ProductionHistory.Where(item => item.At < DateTimeOffset.Parse("2026-11-05T00:00:00Z")),
            .. ProductionHistory.Where(item => item.At >= DateTimeOffset.Parse("2026-11-17T14:49:00Z") && item.At < DateTimeOffset.Parse("2026-11-18T00:00:00Z"))]);
        Assert.Equal(2, two.Deploys);
        Assert.Null(FinishAt("2026-12-10T13:40:00Z", two));
    }

    /// <summary>Without history, or once complete, there is no finish time.</summary>
    [Fact]
    public void No_history_or_complete_gives_no_finish()
    {
        Assert.Null(BeanstalkSteps.Read(Production, ProductionDeploy.Where(item => item.At <= DateTimeOffset.Parse("2026-12-10T13:40:00Z")), ProductionDeployAction, 3)!.FinishAt);
        Assert.Null(FinishAt("2026-12-10T14:15:09Z", History(ProductionHistory)));
    }

    /// <summary>A failed deploy has no finish time.</summary>
    [Fact]
    public void A_failed_deploy_has_no_finish() =>
        Assert.Null(BeanstalkSteps.Read("Admin", AdminFailure, AdminDeployAction, 3, null, History(ProductionHistory), DateTimeOffset.Parse("2026-11-24T03:30:00Z"))!.FinishAt);

    /// <summary>A second update after this run's is another run's: its events don't move this one.</summary>
    [Fact]
    public void A_later_update_belongs_to_another_run()
    {
        AwsBeanstalkEvent[] events =
        [
            .. ProductionDeploy.Where(item => item.At <= DateTimeOffset.Parse("2026-12-10T13:47:33Z")),
            new(DateTimeOffset.Parse("2026-12-10T15:00:00Z"), "INFO", "Environment update is starting."),
            new(DateTimeOffset.Parse("2026-12-10T15:20:00Z"), "INFO", "Deployment succeeded. Terminating old instances and temporary Auto Scaling group."),
        ];
        Assert.Equal("2 of 5 Remaining servers", StepAt(events, Production, ProductionDeployAction, "2026-12-10T15:20:00Z"));
    }
}
