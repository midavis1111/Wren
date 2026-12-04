using System.Text.Json;

namespace Wren.Server;

/// <summary>A simulated account: one of the design sample's, never one of Mike's.</summary>
/// <param name="Id">Its id, as the simulated sources name it.</param>
/// <param name="Name">Its name, as Settings would show it.</param>
public sealed record SimulatedAccount(string Id, string Name);

/// <summary>A pipeline bound to one of a simulated repo's deploy branches.</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Branch">The deploy branch it is bound to.</param>
public sealed record SimulatedPipeline(string Name, string Branch);

/// <summary>
/// A simulated watched repo, carrying everything Ops would take from Settings for a real one, so test mode takes
/// nothing from Mike's real accounts and watched repos.
/// </summary>
/// <param name="Name">owner/name, from the design sample.</param>
/// <param name="GitHubAccountId">The simulated GitHub account it is read with.</param>
/// <param name="AwsAccountId">The simulated AWS account its pipelines are read with; null when it has none.</param>
/// <param name="DeployBranches">Its deploy branches, in order.</param>
/// <param name="Pipelines">The pipelines bound to its deploy branches.</param>
/// <param name="Folder">Its made-up folder on this PC.</param>
public sealed record SimulatedRepo(
    string Name, string GitHubAccountId, string? AwsAccountId, IReadOnlyList<string> DeployBranches, IReadOnlyList<SimulatedPipeline> Pipelines, string Folder);

/// <summary>One simulation as the Test page lists it.</summary>
/// <param name="Id">What the page sends to fire it.</param>
/// <param name="Label">The words on its button.</param>
/// <param name="Available">False when it can't apply to the simulated board as it stands.</param>
/// <param name="Unavailable">Why it can't apply, in a few words; null when it can.</param>
public sealed record SimulationView(string Id, string Label, bool Available, string? Unavailable);

/// <summary>The simulations of one source, in the order they were registered.</summary>
/// <param name="Name">The source, or other grouping, as the Test page titles it.</param>
/// <param name="Events">Its single events.</param>
public sealed record SimulationGroupView(string Name, IReadOnlyList<SimulationView> Events);

/// <summary>One area's simulations. An area with none yet (Work) is listed with no groups.</summary>
/// <param name="Id">The area's id, as the front end's registry names it.</param>
/// <param name="Name">The area's name.</param>
/// <param name="Groups">Its groups, by source.</param>
public sealed record SimulationAreaView(string Id, string Name, IReadOnlyList<SimulationGroupView> Groups);

/// <summary>What the Test page reads: the mode, and the catalog of what the server can simulate.</summary>
/// <param name="TestMode">True while test mode is on.</param>
/// <param name="Areas">Every area, each with its simulations.</param>
public sealed record TestStateView(bool TestMode, IReadOnlyList<SimulationAreaView> Areas);

/// <summary>What became of a request to fire a simulation.</summary>
public enum FireResult
{
    /// <summary>It was applied to the simulated set.</summary>
    Fired,

    /// <summary>The catalog has no simulation with that id.</summary>
    Unknown,

    /// <summary>Test mode is off: nothing is simulated while Ops shows real data.</summary>
    Off,

    /// <summary>It can't apply to the simulated board as it stands.</summary>
    CantApply,
}

/// <summary>
/// Turns a named simulation into the same calls a real source makes: a simulated session event is applied to the
/// simulated board through <see cref="SessionBoard.Apply"/>, as the hook's events are (a restored session through
/// <see cref="SessionBoard.Restore"/>, as the saved board is loaded), and simulated repos are
/// reported to the simulated sources as reads, as the real readers report theirs. Holds the one catalog of
/// simulations: a later feature adds its own by registering them in the constructor here, and nowhere else. Each
/// simulation picks its own target on the simulated board as it stands.
/// </summary>
public sealed class Simulator
{
    /// <summary>Ops's area id.</summary>
    public const string OpsArea = "ops";

    /// <summary>Work's area id: in the catalog, with no simulations until Work has a screen.</summary>
    public const string WorkArea = "work";

    /// <summary>The group for simulated Claude sessions.</summary>
    public const string SessionsGroup = "Claude sessions";

    /// <summary>The simulated accounts, from the design sample.</summary>
    public static IReadOnlyList<SimulatedAccount> Accounts { get; } =
    [
        new("sim-gh-work", "GitHub · work"),
        new("sim-gh-personal", "GitHub · personal"),
        new("sim-aws-work", "AWS · work"),
        new("sim-aws-personal", "AWS · personal"),
    ];

    /// <summary>The simulated watched repos, from the design sample.</summary>
    public static IReadOnlyList<SimulatedRepo> Repos { get; } =
    [
        new("laurens-hope/laurens-hope-site", "sim-gh-work", "sim-aws-work", ["master", "production"],
            [new("laurens-hope-site-deploy-master", "master"), new("laurens-hope-site-deploy-production", "production")],
            @"C:\Users\mike\source\repos\laurens-hope-site"),
        new("laurens-hope/laurens-hope-inventory", "sim-gh-work", "sim-aws-work", ["master", "staging", "production"],
            [new("laurens-hope-inventory-admin-deploy-staging", "staging"), new("laurens-hope-inventory-admin-deploy-production", "production")],
            @"C:\Users\mike\source\repos\laurens-hope-inventory"),
        new("midavis1111/MorningWord", "sim-gh-personal", "sim-aws-personal", ["main"], [new("morningword-deploy-main", "main")],
            @"C:\Users\mike\source\repos\MorningWord"),
        new("midavis1111/Wren", "sim-gh-personal", null, ["main"], [], @"C:\Users\mike\source\repos\Wren"),
    ];

    // What each simulated session works on, in the order sessions start; the list goes round.
    private static readonly IReadOnlyList<(string Repo, string Branch, string Prompt)> SessionSamples =
    [
        ("laurens-hope/laurens-hope-inventory", "issue-142", "Add the low-stock report to the admin dashboard"),
        ("laurens-hope/laurens-hope-site", "issue-318", "Fix the gift-card balance check at checkout"),
        ("midavis1111/MorningWord", "issue-57", "Keep the reading plan when the phone is offline"),
        ("midavis1111/Wren", "issue-35", "Build the Test page"),
    ];

    // What a session started beside another is asked: the coordinator and side sessions case. The list goes round.
    private static readonly IReadOnlyList<string> SidePrompts =
    [
        "Side session: write the tests for this branch",
        "Side session: review the diff so far",
        "Side session: update the docs to match",
    ];

    // The task list a simulated session keeps, as the task-list tool would send it.
    private static readonly IReadOnlyList<string> TaskSample =
    [
        "Read the ticket and the code it touches",
        "Write the failing tests",
        "Build the change",
        "Run the full test suite",
        "Review the diff",
    ];

    // A command long enough to wrap on the board and in session detail.
    private const string LongCommand =
        "dotnet test LaurensHope.Inventory.slnx --configuration Release --filter \"FullyQualifiedName~LowStockReportTests|FullyQualifiedName~AdminDashboardTests\" "
        + "--logger \"trx;LogFileName=low-stock-report.trx\" --results-directory ./artifacts/test-results --collect \"XPlat Code Coverage\" "
        + "-- RunConfiguration.TestSessionTimeout=600000";

    private const string TaskListTool = "mcp__ccd_turn__update_plan";
    private const string NoneWorking = "No simulated session is Working";

    // How long ago a restored session last reported: the "last known, N min ago" on its row.
    private static readonly TimeSpan RestoredAgo = TimeSpan.FromMinutes(12);

    private static readonly IReadOnlyList<(string Id, string Name)> Areas = [(OpsArea, "Ops"), (WorkArea, "Work")];

    private readonly TestMode _mode;
    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private readonly List<Simulation> _catalog = [];
    private readonly List<StartedSession> _sessions = [];
    private int _started;
    private int _samplesUsed;
    private DateTimeOffset? _readingSince;

    /// <summary>Registers every simulation.</summary>
    public Simulator(TestMode mode, TimeProvider clock)
    {
        _mode = mode;
        _clock = clock;

        register("session-start", "A session starts", OpsArea, SessionsGroup, () => null, startSession);
        register("session-start-same-branch", "Another session starts on the same branch", OpsArea, SessionsGroup,
            () => _sessions.Count == 0 ? "No simulated session to start beside" : null, startBeside);
        registerSession("session-working", "A session goes Working", "No simulated session is waiting",
            view => view.State is SessionState.YourTurn or SessionState.NeedsYou,
            session => apply(session, "UserPromptSubmit", hookEvent => hookEvent with { Prompt = session.Prompt }));
        registerSession("session-your-turn", "A session goes Your turn", NoneWorking, working,
            session => apply(session, "Stop", hookEvent => hookEvent with
            {
                LastAssistantMessage = "That’s built and the tests pass. Have a look, and say the word when you want it committed.",
            }));
        registerSession("session-needs-you", "A session Needs you (long command)", NoneWorking, working,
            session => apply(session, "PermissionRequest", hookEvent => hookEvent with { ToolName = "Bash", ToolInput = json(new { command = LongCommand }) }));
        registerSession("session-fails", "A session’s turn fails (rate limit)", NoneWorking, working,
            session => apply(session, "StopFailure", hookEvent => hookEvent with
            {
                Error = "rate_limit",
                LastAssistantMessage = "Rate limit reached. The turn stopped before it finished; try again in a few minutes.",
            }));
        registerSession("session-tasks", "A session’s task list appears", "No Working simulated session needs a task list",
            view => working(view) && (view.Tasks is null || view.Tasks.All(step => step.Status == TaskLists.Completed)),
            session => taskList(session, new { items = TaskSample.Select((content, index) => new { content, status = index == 0 ? TaskLists.InProgress : TaskLists.Pending }) }));
        registerSession("session-task-advance", "A session’s task list advances a step", "No Working simulated session has a step left",
            view => working(view) && view.Tasks is not null && view.Tasks.Any(step => step.Status != TaskLists.Completed),
            session => taskList(session, new { advance = true }));
        registerSession("subagent-start", "A subagent starts", NoneWorking, working,
            session => apply(session, "SubagentStart", hookEvent => hookEvent with { AgentId = "sim-agent" }));
        registerSession("subagent-stop", "A subagent stops", "No simulated session has a subagent running",
            view => view.Subagents > 0,
            session => apply(session, "SubagentStop", hookEvent => hookEvent with { AgentId = "sim-agent" }));
        registerSession("session-ends", "A session ends", "No simulated session is still going",
            view => view.State != SessionState.Ended,
            session => apply(session, "SessionEnd"));
        registerSession("session-last-known", "A session is restored, last known", "No simulated session to restore",
            view => view.State != SessionState.Ended && !view.LastKnown,
            restore);
    }

    /// <summary>The mode, and the catalog with what can apply right now.</summary>
    public TestStateView State()
    {
        lock (_lock)
        {
            var areas = Areas.Select(area => new SimulationAreaView(area.Id, area.Name, _catalog
                .Where(simulation => simulation.Area == area.Id)
                .GroupBy(simulation => simulation.Group)
                .Select(group => new SimulationGroupView(group.Key, group.Select(view).ToList()))
                .ToList())).ToList();
            return new TestStateView(_mode.On, areas);
        }
    }

    /// <summary>
    /// Turns test mode on or off. Turning it on reads the simulated sources first, so pages get them fresh.
    /// </summary>
    public void SetMode(bool on)
    {
        lock (_lock)
        {
            if (on)
                read();
            _mode.Set(on);
        }
    }

    /// <summary>Fires one simulation by id, on the simulated board as it stands. Refused while test mode is off.</summary>
    public FireResult Fire(string id)
    {
        lock (_lock)
        {
            var simulation = _catalog.FirstOrDefault(candidate => candidate.Id == id);
            if (simulation is null)
                return FireResult.Unknown;
            if (!_mode.On)
                return FireResult.Off;
            if (simulation.CantApply() is not null)
                return FireResult.CantApply;
            simulation.Fire();
            read();
            return FireResult.Fired;
        }
    }

    /// <summary>Clears the simulated board and sources to empty, as when test mode was first turned on.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _sessions.Clear();
            _started = 0;
            _samplesUsed = 0;
            _readingSince = null;
            _mode.SimulatedBoard.Clear();
            _mode.SimulatedSources.Clear();
            if (_mode.On)
                read();
        }
    }

    /// <summary>
    /// The simulated readers' turn: reports every simulated source's read, as the real readers do on their timers, so
    /// a simulated source stays fresh by the same clock a real one does.
    /// </summary>
    public void Read()
    {
        lock (_lock)
        {
            if (_mode.On)
                read();
        }
    }

    private void register(string id, string label, string area, string group, Func<string?> cantApply, Action fire) =>
        _catalog.Add(new Simulation(id, label, area, group, cantApply, fire));

    // A session event: it acts on the newest simulated session the board shows as a target, and can't apply with none.
    private void registerSession(string id, string label, string noTarget, Func<SessionView, bool> isTarget, Action<StartedSession> fire) =>
        register(id, label, OpsArea, SessionsGroup, () => newest(isTarget) is null ? noTarget : null, () => fire(newest(isTarget)!));

    private static SimulationView view(Simulation simulation)
    {
        var problem = simulation.CantApply();
        return new SimulationView(simulation.Id, simulation.Label, problem is null, problem);
    }

    private static bool working(SessionView view) => view.State == SessionState.Working;

    private static JsonElement json(object value) => JsonSerializer.SerializeToElement(value);

    // A new session on the next sample's repo and branch: it waits for its first prompt, as a real one does.
    private void startSession()
    {
        var sample = SessionSamples[_samplesUsed % SessionSamples.Count];
        _samplesUsed++;
        start(sample.Repo, sample.Branch, sample.Prompt);
    }

    // Another session on the newest one's repo and branch: press it twice for a coordinator and two side sessions.
    private void startBeside()
    {
        var beside = _sessions[^1];
        var sharing = _sessions.Count(session => session.Repo == beside.Repo && session.Branch == beside.Branch);
        start(beside.Repo, beside.Branch, SidePrompts[(sharing - 1) % SidePrompts.Count]);
    }

    private void start(string repo, string branch, string prompt)
    {
        _started++;
        var session = new StartedSession($"sim-{_started:0000}", repo, branch, prompt);
        _sessions.Add(session);
        apply(session, "SessionStart", hookEvent => hookEvent with { Source = "startup" });
    }

    // One hook event for a simulated session, through the entry point the hook's own events use. `with` adds the
    // event's own fields.
    private void apply(StartedSession session, string hookEventName, Func<SessionEvent, SessionEvent>? with = null)
    {
        var hookEvent = new SessionEvent(session.Id, hookEventName, session.Repo, session.Branch, Cwd: worktreeOf(session));
        _mode.SimulatedBoard.Apply(with?.Invoke(hookEvent) ?? hookEvent);
    }

    // One call to the task-list tool, as the hook reports it after the tool ran.
    private void taskList(StartedSession session, object input) =>
        apply(session, "PostToolUse", hookEvent => hookEvent with { ToolName = TaskListTool, ToolInput = json(input) });

    // Puts the session back as a restart would, having last reported a while ago. Not a hook event: it goes through
    // the entry point the saved board is loaded with.
    private void restore(StartedSession session)
    {
        var shown = sessionViews()[session.Id];
        var lastEventAt = _clock.GetUtcNow() - RestoredAgo;
        _mode.SimulatedBoard.Restore(new SavedSession(session.Repo, shown with
        {
            LastEventAt = lastEventAt,
            StateSince = shown.StateSince < lastEventAt ? shown.StateSince : lastEventAt,
        }));
    }

    // The newest simulated session the board shows as a target, or null.
    private StartedSession? newest(Func<SessionView, bool> isTarget)
    {
        var views = sessionViews();
        return _sessions.LastOrDefault(session => views.TryGetValue(session.Id, out var shown) && isTarget(shown));
    }

    private Dictionary<string, SessionView> sessionViews() =>
        _mode.SimulatedBoard.Current().Repos.SelectMany(row => row.Sessions).ToDictionary(session => session.Id, StringComparer.Ordinal);

    private static string worktreeOf(StartedSession session) =>
        $"{Repos.First(repo => repo.Name == session.Repo).Folder}-{session.Branch}";

    // Every simulated source's read, reported through the entry points the real readers use. Called under the lock.
    private void read()
    {
        var now = _clock.GetUtcNow();
        _readingSince ??= now;
        var sources = _mode.SimulatedSources;

        sources.LocalGitRead(Repos.ToDictionary(repo => repo.Name, repo => localGit(repo, now), StringComparer.OrdinalIgnoreCase));
        sources.GitHubRead(new GitHubSource(
            Repos.ToDictionary(repo => repo.Name, repo => new ActionsRepo(repo.Name, repo.GitHubAccountId, "ok", null, null, [], null, []), StringComparer.OrdinalIgnoreCase),
            accountReads(Repos.Select(repo => repo.GitHubAccountId), now)));
        var deploying = Repos.Where(repo => repo.AwsAccountId is not null && repo.Pipelines.Count > 0).ToList();
        sources.AwsRead(new AwsSource(
            deploying.ToDictionary(repo => repo.Name, repo => new AwsRepo(repo.Name, repo.AwsAccountId!, "ok", null, null, []), StringComparer.OrdinalIgnoreCase),
            accountReads(deploying.Select(repo => repo.AwsAccountId!), now)));
    }

    // A simulated repo's folders: its main clone, clean on its first deploy branch, and a worktree for each simulated
    // session's branch.
    private LocalGitRepo localGit(SimulatedRepo repo, DateTimeOffset now)
    {
        var first = repo.DeployBranches[0];
        var folders = new List<LocalGitFolder> { new(repo.Folder, first, IsMain: true, Missing: false, 0, 0, 0, 0, repo.DeployBranches) };
        foreach (var session in _sessions.Where(session => session.Repo == repo.Name))
        {
            if (folders.All(folder => folder.Branch != session.Branch))
                folders.Add(new LocalGitFolder(worktreeOf(session), session.Branch, IsMain: false, Missing: false, 0, 0, 0, 0, []));
        }
        return new LocalGitRepo(repo.Name, LocalGitStatus.Ok, null, null, first, now, 0, folders, repo.DeployBranches, Deploys: true);
    }

    private Dictionary<string, AccountRead> accountReads(IEnumerable<string> ids, DateTimeOffset now) =>
        ids.Distinct().ToDictionary(id => id, _ => new AccountRead(SourceState.Fresh, _readingSince!.Value, now, null));

    /// <summary>One registered simulation.</summary>
    /// <param name="Id">What the page sends to fire it.</param>
    /// <param name="Label">The words on its button.</param>
    /// <param name="Area">The area it belongs to.</param>
    /// <param name="Group">Its source group within the area.</param>
    /// <param name="CantApply">Why it can't apply to the simulated board as it stands, or null when it can.</param>
    /// <param name="Fire">Applies it.</param>
    private sealed record Simulation(string Id, string Label, string Area, string Group, Func<string?> CantApply, Action Fire);

    /// <summary>A simulated session the simulator started.</summary>
    /// <param name="Id">Its session id.</param>
    /// <param name="Repo">Its simulated repo.</param>
    /// <param name="Branch">Its branch.</param>
    /// <param name="Prompt">What it is asked each time it goes Working.</param>
    private sealed record StartedSession(string Id, string Repo, string Branch, string Prompt);
}

/// <summary>
/// The simulated sources' reader: while test mode is on, reports their reads every
/// <see cref="OpsOptions.SourceCheckInterval"/>, well inside every source's own interval, so they stay fresh.
/// </summary>
public sealed class SimulatedReader(Simulator simulator, OpsOptions options) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SourceCheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                simulator.Read();
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }
}
