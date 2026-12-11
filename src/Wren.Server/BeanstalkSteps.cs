namespace Wren.Server;

/// <summary>Where a pipeline's Elastic Beanstalk deploy stands, as Ops shows it under the run (#62, #65).</summary>
/// <param name="Environment">The Beanstalk environment, "LaurensHope-Production-2025".</param>
/// <param name="Step">The step it is on, counted from 1.</param>
/// <param name="StepName">That step's name: "Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete".</param>
/// <param name="Steps">How many steps this deploy has: 5, or 4 for a single-server environment.</param>
/// <param name="Healthy">New servers healthy (#67): those on the deploy's version with Ok health; null when not known.</param>
/// <param name="Target">How many servers served when the update started (#67); null when not known.</param>
/// <param name="ShutDown">Old servers shut down since step 4 started (#67): its "Removed instance" events; null before step 4.</param>
/// <param name="FinishAt">The estimated finish (#69); null with fewer than 3 past deploys, once failed or complete.</param>
/// <param name="Failed">True when the deploy failed at <paramref name="Step"/> (#71): the old servers are still live.</param>
/// <param name="Error">A failed deploy's first ERROR event's message, whole (the front end shortens it); null otherwise.</param>
/// <param name="StartedAt">When Beanstalk logged the update starting.</param>
/// <param name="FinishedAt">When it completed or failed; null while it runs.</param>
public sealed record BeanstalkDeployView(
    string Environment, int Step, string StepName, int Steps,
    int? Healthy = null, int? Target = null, int? ShutDown = null, DateTimeOffset? FinishAt = null,
    bool Failed = false, string? Error = null, DateTimeOffset? StartedAt = null, DateTimeOffset? FinishedAt = null);

/// <summary>An environment's past successful deploys, for the finish time (#69).</summary>
/// <param name="Deploys">How many past successful immutable deploys it found.</param>
/// <param name="Medians">
/// Each step's median duration, steps 1 to 4 of the five-step model. Step 2 is zero when no past deploy had one (a
/// single-server environment); a single-server deploy's step 1 runs until it switches over.
/// </param>
public sealed record BeanstalkHistory(int Deploys, IReadOnlyList<TimeSpan> Medians)
{
    /// <summary>How far back Beanstalk keeps events, and so how far back the history is read.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(42);

    /// <summary>
    /// The past deploys among <paramref name="events"/> that started before <paramref name="before"/> (the deploy being
    /// read), in any order. A deploy counts when it completed without failing and went through the immutable steps; a
    /// configuration update that starts and completes with no steps between isn't one.
    /// </summary>
    public static BeanstalkHistory From(IEnumerable<AwsBeanstalkEvent> events, DateTimeOffset before)
    {
        var ordered = events.OrderBy(item => item.At).ToList();
        var durations = new List<TimeSpan>[] { [], [], [], [] };
        var deploys = 0;
        for (var index = 0; index < ordered.Count; index++)
        {
            if (ordered[index].At >= before || !BeanstalkSteps.IsUpdateStart(ordered[index]))
                continue;
            var past = BeanstalkSteps.Parse(ordered, index);
            if (past.Failed || past.Step < 5 || past.Starts[2] is not { } detached || past.Starts[3] is not { } succeeded || past.Starts[4] is not { } completed)
                continue;
            deploys++;
            durations[0].Add((past.Starts[1] ?? detached) - past.StartedAt);
            if (past.Starts[1] is { } testPassed)
                durations[1].Add(detached - testPassed);
            durations[2].Add(succeeded - detached);
            durations[3].Add(completed - succeeded);
        }
        return new BeanstalkHistory(deploys, [.. durations.Select(median)]);
    }

    private static TimeSpan median(List<TimeSpan> values)
    {
        if (values.Count == 0)
            return TimeSpan.Zero;
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}

/// <summary>
/// Reads an immutable Beanstalk deploy's step from its environment's events (#62). Every Lauren's Hope environment deploys
/// immutably, so every deploy goes through the same steps, each starting at an event Beanstalk logs. Messages are matched
/// on stable phrases, never whole; a message it doesn't know changes nothing.
/// </summary>
public static class BeanstalkSteps
{
    /// <summary>The event that starts a deploy: this run's is the first at or after its Deploy action started.</summary>
    public const string UpdateStarting = "Environment update is starting.";

    /// <summary>How many past deploys a finish time needs (#69).</summary>
    public const int MinimumHistory = 3;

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

    // The only events that mean the deploy failed (#71); a health transition to Warning or Degraded never does.
    private static readonly string[] Failures = ["Failed to deploy application", "Deployment failed. Terminating new instances"];

    // An old server shut down, "Removed instance [i-1] from your environment." (or "instances [i-1, i-2]").
    private const string Removed = "Removed instance";

    private static readonly string[] Names = ["Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete"];

    // A single server has no remaining servers to launch, so no step 2, and its one new server isn't a test.
    private static readonly string[] SingleServerNames = ["New server", "Switching over", "Live and cleaning up", "Complete"];

    /// <summary>
    /// The update that started at or after <paramref name="after"/> (less <see cref="Grace"/>); null when Beanstalk hasn't
    /// logged its start yet. Events and instances come in any order.
    /// </summary>
    /// <param name="environment">The environment the events are from.</param>
    /// <param name="events">Its events.</param>
    /// <param name="after">When this run's Deploy action started.</param>
    /// <param name="servers">
    /// How many servers served when the update started, when known; <paramref name="instances"/> counting more wins. Null
    /// works it out from <paramref name="instances"/>, and failing that reads single-server from the events.
    /// </param>
    /// <param name="instances">The environment's instances now, for the server counts; null when not read.</param>
    /// <param name="history">Its past deploys, for the finish time; null for none.</param>
    /// <param name="now">The time now, for the finish time.</param>
    public static BeanstalkDeployView? Read(
        string environment, IEnumerable<AwsBeanstalkEvent> events, DateTimeOffset after, int? servers,
        IReadOnlyList<AwsInstanceHealth>? instances = null, BeanstalkHistory? history = null, DateTimeOffset? now = null)
    {
        var ordered = events.OrderBy(item => item.At).ToList();
        var start = ordered.FindIndex(item => item.At >= after - Grace && IsUpdateStart(item));
        if (start < 0)
            return null;
        var deploy = Parse(ordered, start);

        // New servers launched after the update started; the old ones before it, and those shut down since were old too.
        int? healthy = instances?.Count(instance => instance.LaunchedAt >= deploy.StartedAt && instance.HealthStatus == "Ok");
        // A known count can have read too low: an old server leaves the instance list before its removal is logged. The
        // larger of the two wins, so it grows back as the removals come in.
        var target = servers;
        if (instances is not null && instances.Count(instance => instance.LaunchedAt < deploy.StartedAt) + (deploy.ShutDown ?? 0) is > 0 and var counted)
            target = Math.Max(target ?? 0, counted);

        // A test server passing means there were remaining servers, whatever the count says. Unknown count: a deploy
        // that switched over without a test server passing had only the one server.
        var single = deploy.Starts[1] is null && (target == 1 || (target is null && deploy.Step >= 3));
        var finishAt = finish(deploy, single, history, now);
        var view = new BeanstalkDeployView(
            environment, deploy.Step, Names[deploy.Step - 1], Names.Length, healthy, target, deploy.ShutDown, finishAt,
            deploy.Failed, deploy.Error, deploy.StartedAt, deploy.FinishedAt);
        if (!single)
            return view;
        var singleStep = deploy.Step == 1 ? 1 : deploy.Step - 1;
        return view with { Step = singleStep, StepName = SingleServerNames[singleStep - 1], Steps = SingleServerNames.Length };
    }

    /// <summary>Whether the event starts an update.</summary>
    internal static bool IsUpdateStart(AwsBeanstalkEvent item) => item.Message.StartsWith(UpdateStarting, StringComparison.Ordinal);

    /// <summary>One update, from its start event at <paramref name="start"/> in <paramref name="ordered"/> (oldest first).</summary>
    /// <param name="StartedAt">When it started.</param>
    /// <param name="Step">The step it reached, 1 to 5 of the five-step model.</param>
    /// <param name="Starts">When each step started, steps 1 to 5; null for one it never reached.</param>
    /// <param name="ShutDown">Old servers removed since step 4 started; null before it.</param>
    /// <param name="Failed">It failed.</param>
    /// <param name="Error">When failed, its first ERROR event's message, trimmed.</param>
    /// <param name="FinishedAt">When it completed or failed.</param>
    internal sealed record Update(
        DateTimeOffset StartedAt, int Step, DateTimeOffset?[] Starts, int? ShutDown, bool Failed, string? Error, DateTimeOffset? FinishedAt);

    /// <summary>Reads the update that starts at <paramref name="start"/>, up to the next update, its completion or its failure.</summary>
    internal static Update Parse(IReadOnlyList<AwsBeanstalkEvent> ordered, int start)
    {
        var startedAt = ordered[start].At;
        var starts = new DateTimeOffset?[5];
        starts[0] = startedAt;
        var step = 1;
        var shutDown = 0;
        string? firstError = null;
        for (var index = start + 1; index < ordered.Count; index++)
        {
            var item = ordered[index];
            // The next update is another run's.
            if (IsUpdateStart(item))
                break;
            if (item.Severity == "ERROR" && firstError is null)
                firstError = item.Message.Trim();
            if (Failures.Any(phrase => item.Message.Contains(phrase, StringComparison.Ordinal)))
                return new Update(startedAt, step, starts, step >= 4 ? shutDown : null, true, firstError, item.At);
            foreach (var (phrase, mark) in Marks)
            {
                if (item.Message.Contains(phrase, StringComparison.Ordinal))
                {
                    step = Math.Max(step, mark);
                    starts[mark - 1] ??= item.At;
                }
            }
            if (step >= 4 && item.Message.Contains(Removed, StringComparison.Ordinal))
                shutDown += removedCount(item.Message);
            if (step == 5)
                return new Update(startedAt, step, starts, shutDown, false, null, starts[4]);
        }
        return new Update(startedAt, step, starts, step >= 4 ? shutDown : null, false, null, null);
    }

    // The ids between the brackets; one when it names none.
    private static int removedCount(string message)
    {
        var open = message.IndexOf('[');
        var close = open < 0 ? -1 : message.IndexOf(']', open);
        return close < 0 ? 1 : Math.Max(1, message[(open + 1)..close].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length);
    }

    // Now, plus what's left of the current step's median (never less than nothing), plus the medians of the steps after it.
    // Past its median a step pushes the finish later with the clock; before it, the finish holds still.
    private static DateTimeOffset? finish(Update deploy, bool single, BeanstalkHistory? history, DateTimeOffset? now)
    {
        if (history is null || history.Deploys < MinimumHistory || now is null || deploy.Failed || deploy.Step >= 5 || deploy.Starts[deploy.Step - 1] is not { } stepStart)
            return null;
        var spent = now.Value - stepStart;
        var left = history.Medians[deploy.Step - 1] - spent;
        if (left < TimeSpan.Zero)
            left = TimeSpan.Zero;
        for (var step = deploy.Step + 1; step <= 4; step++)
        {
            if (!(single && step == 2))
                left += history.Medians[step - 1];
        }
        return now.Value + left;
    }
}
