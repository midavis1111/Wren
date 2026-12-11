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
