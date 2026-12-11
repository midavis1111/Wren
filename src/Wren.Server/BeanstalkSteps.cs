namespace Wren.Server;

/// <summary>Where a pipeline's Elastic Beanstalk deploy stands, as Ops shows it under the run (#62, #65).</summary>
/// <param name="Environment">The Beanstalk environment, "LaurensHope-Production-2025".</param>
/// <param name="Step">The step it is on, counted from 1.</param>
/// <param name="StepName">That step's name: "Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete".</param>
/// <param name="Steps">How many steps this deploy has: 5, or 4 for a single-server environment.</param>
public sealed record BeanstalkDeployView(string Environment, int Step, string StepName, int Steps);

/// <summary>
/// Reads an immutable Beanstalk deploy's step from its environment's events (#62). Every Lauren's Hope environment deploys
/// immutably, so every deploy goes through the same steps, each starting at an event Beanstalk logs. Messages are matched
/// on stable phrases, never whole; a message it doesn't know changes nothing.
/// </summary>
public static class BeanstalkSteps
{
    /// <summary>The event that starts a deploy: this run's is the first at or after its Deploy action started.</summary>
    public const string UpdateStarting = "Environment update is starting.";

    /// <summary>
    /// How far before the Deploy action's start its update may be logged: AWS's two clocks round differently. An update
    /// started that close before isn't another run's, since a run's deploy is what starts it.
    /// </summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    // Each step's first event, by a phrase in its message, in order. Step 1 starts with the update itself.
    private static readonly (string Phrase, int Step)[] Marks =
    [
        ("Test instance passed health checks", 2),
        ("Detached new instance", 3),
        ("Deployment succeeded", 4),
        ("Environment update completed successfully", 5),
    ];

    private static readonly string[] Names = ["Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete"];

    // A single server has no remaining servers to launch, so no step 2, and its one new server isn't a test.
    private static readonly string[] SingleServerNames = ["New server", "Switching over", "Live and cleaning up", "Complete"];

    /// <summary>
    /// The step of the update that started at or after <paramref name="after"/> (less <see cref="Grace"/>); null when
    /// Beanstalk hasn't logged its start yet. Events come in any order.
    /// </summary>
    /// <param name="environment">The environment the events are from.</param>
    /// <param name="events">Its events.</param>
    /// <param name="after">When this run's Deploy action started.</param>
    /// <param name="servers">How many servers it serves with, when known; null reads single-server from the events.</param>
    public static BeanstalkDeployView? Read(string environment, IEnumerable<AwsBeanstalkEvent> events, DateTimeOffset after, int? servers)
    {
        var ordered = events.OrderBy(item => item.At).ToList();
        var start = ordered.FindIndex(item => item.At >= after - Grace && item.Message.StartsWith(UpdateStarting, StringComparison.Ordinal));
        if (start < 0)
            return null;

        var step = 1;
        var testPassed = false;
        foreach (var item in ordered.Skip(start + 1))
        {
            // The next update is another run's.
            if (item.Message.StartsWith(UpdateStarting, StringComparison.Ordinal))
                break;
            foreach (var (phrase, mark) in Marks)
            {
                if (item.Message.Contains(phrase, StringComparison.Ordinal))
                {
                    step = Math.Max(step, mark);
                    testPassed |= mark == 2;
                }
            }
        }

        // Unknown count: a deploy that switched over without a test server passing had only the one server.
        var single = servers == 1 || (servers is null && step >= 3 && !testPassed);
        if (!single)
            return new BeanstalkDeployView(environment, step, Names[step - 1], Names.Length);
        var singleStep = step == 1 ? 1 : step - 1;
        return new BeanstalkDeployView(environment, singleStep, SingleServerNames[singleStep - 1], SingleServerNames.Length);
    }
}
