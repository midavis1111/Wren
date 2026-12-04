using System.Text.Json;

namespace Wren.Server;

/// <summary>A simulated account: one of the design sample's, never one of Mike's.</summary>
/// <param name="Id">Its id, as the simulated sources name it.</param>
/// <param name="Name">Its name, as Settings would show it.</param>
public sealed record SimulatedAccount(string Id, string Name);

/// <summary>A pipeline bound to one of a simulated repo's deploy branches.</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Branch">The deploy branch it is bound to.</param>
/// <param name="Approval">True when it holds for a manual approval before it deploys.</param>
public sealed record SimulatedPipeline(string Name, string Branch, bool Approval = false);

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

    /// <summary>The group for simulated GitHub Actions runs.</summary>
    public const string GitHubGroup = "GitHub";

    /// <summary>The group for simulated AWS pipelines and builds.</summary>
    public const string AwsGroup = "AWS";

    /// <summary>The group for simulated folders and worktrees on this PC.</summary>
    public const string LocalGitGroup = "Local git";

    /// <summary>The group for a source or an account going stale, breaking and recovering.</summary>
    public const string SourcesGroup = "Sources and accounts";

    /// <summary>The simulated GitHub account whose token expires.</summary>
    public const string BreakingGitHubAccount = "sim-gh-work";

    /// <summary>The simulated AWS account whose profile isn't found.</summary>
    public const string BreakingAwsAccount = "sim-aws-work";

    /// <summary>The design sample's pipeline: the first to start.</summary>
    public const string FirstPipeline = "laurens-hope-inventory-admin-deploy-production";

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
            [new("laurens-hope-site-deploy-master", "master"), new("laurens-hope-site-deploy-production", "production", Approval: true)],
            @"C:\Users\mike\source\repos\laurens-hope-site"),
        new("laurens-hope/laurens-hope-inventory", "sim-gh-work", "sim-aws-work", ["master", "staging", "production"],
            [new("laurens-hope-inventory-admin-deploy-staging", "staging"), new(FirstPipeline, "production", Approval: true)],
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
    private const string NoneRunning = "No simulated run is running";

    // How long ago a restored session last reported: the "last known, N min ago" on its row.
    private static readonly TimeSpan RestoredAgo = TimeSpan.FromMinutes(12);

    // The simulated workflows, in the order runs are queued; the list goes round. The third's name is long enough to
    // wrap. "Several workflows start at once" starts one run of each.
    private static readonly IReadOnlyList<SimulatedWorkflow> Workflows =
    [
        new("ci.yml", 240, [new("build", ["Checkout", "Restore", "Build"]), new("test", ["Unit tests", "Integration tests", "Upload results"])]),
        new("e2e.yml", 360, [new("e2e", ["Checkout", "Install browsers", "Playwright tests", "Upload report"])]),
        new("build-test-and-publish-admin-container-image.yml", 420,
            [new("build", ["Checkout", "Build image", "Scan image"]), new("publish", ["Sign in to the registry", "Push image"])]),
    ];

    // How many times its usual time the slow run has been running: well past the twice that Ops flags.
    private const int SlowTimes = 3;

    private const string NonePipelineRunning = "No simulated pipeline is running";

    // A pipeline's stages, in order. Source and the approval run no build; the rest are CodeBuild actions.
    private static readonly SimulatedStage Approve = new("Approve", StageKind.Approval);
    private static readonly IReadOnlyList<SimulatedStage> Stages =
        [new("Source", StageKind.Source), new("Build", StageKind.Build), new("Test", StageKind.Build), new("Deploy", StageKind.Build)];
    private static readonly IReadOnlyList<SimulatedStage> StagesWithApproval = [.. Stages.Take(3), Approve, Stages[3]];

    // Every bound pipeline, in the order they start: the design sample's first; the list goes round.
    private static readonly IReadOnlyList<SimulatedPipeline> BoundPipelines =
        [.. Repos.SelectMany(repo => repo.Pipelines).OrderBy(pipeline => pipeline.Name != FirstPipeline)];

    // The commit message each simulated pipeline run deploys; the list goes round.
    private static readonly IReadOnlyList<string> PipelineTitles =
    [
        "Merge pull request #142 from laurens-hope/issue-142",
        "Fix the gift-card balance check at checkout",
        "Keep the reading plan when the phone is offline",
    ];

    // The last lines of a failed build's log, as CloudWatch gives them: exactly as many as the real reader shows.
    private static readonly IReadOnlyList<string> BuildLog =
    [
        "[Container] Running command dotnet test LaurensHope.Inventory.slnx --configuration Release --no-build",
        "Test run for /codebuild/output/src/tests/LaurensHope.Inventory.Tests/bin/Release/net10.0/LaurensHope.Inventory.Tests.dll (.NETCoreApp,Version=v10.0)",
        "Starting test execution, please wait...",
        "A total of 1 test files matched the specified pattern.",
        "  Passed LowStockReportTests.A_product_at_its_threshold_is_listed [42 ms]",
        "  Passed LowStockReportTests.A_discontinued_product_is_left_out [18 ms]",
        "  Failed LowStockReportTests.The_report_sums_stock_across_warehouses [131 ms]",
        "  Error Message:",
        "   Assert.Equal() Failure: Values differ",
        "   Expected: 12",
        "   Actual:   7",
        "  Stack Trace:",
        "     at LaurensHope.Inventory.Tests.LowStockReportTests.The_report_sums_stock_across_warehouses() in /codebuild/output/src/tests/LaurensHope.Inventory.Tests/LowStockReportTests.cs:line 88",
        "Failed!  - Failed:     1, Passed:   412, Skipped:     0, Total:   413, Duration: 48 s",
        "[Container] Command did not exit successfully dotnet test LaurensHope.Inventory.slnx --configuration Release --no-build exit status 1",
        "[Container] Phase complete: BUILD State: FAILED",
        "[Container] Phase context status code: COMMAND_EXECUTION_ERROR Message: Error while executing command: dotnet test LaurensHope.Inventory.slnx --configuration Release --no-build. Reason: exit status 1",
        "[Container] Entering phase POST_BUILD",
        "[Container] Phase complete: POST_BUILD State: SUCCEEDED",
        "[Container] Phase complete: UPLOAD_ARTIFACTS State: SUCCEEDED",
    ];

    private const string NoWorktree = "No simulated worktree is on this PC";
    private const string NoFolderWork = "No simulated folder has uncommitted or unpushed work";

    // How much each press adds to a folder's counts.
    private const int UncommittedFiles = 3;
    private const int UnpushedCommits = 2;
    private const int CommitsAhead = 3;
    private const int CommitsBehind = 5;

    // How long ago an old fetch was: long enough that ahead and behind can't be trusted.
    private static readonly TimeSpan OldFetch = TimeSpan.FromDays(3);

    // The branch each added worktree is on, in the order they are added; the list goes round, numbered from then on.
    private static readonly IReadOnlyList<string> WorktreeBranches = ["fix-flaky-tests", "try-the-new-cache", "docs-cleanup"];

    // Why a source or an account can't be read, in the real readers' own words. A whole source is broken when every
    // one of its accounts is turned away.
    private const string GitProblem = "git couldn't be started";
    private const string TokenExpired = "Its token expired";
    private const string TokenRefused = "Its token isn’t accepted";
    private const string NoGitHubAccount = "No GitHub account can be read";
    private const string ProfileNotFound = "Its profile isn’t on this PC";
    private const string ProfileSignedOut = "Its profile is signed out";
    private const string NoAwsAccount = "No AWS account can be read";

    private static readonly IReadOnlyList<(string Id, string Name)> Areas = [(OpsArea, "Ops"), (WorkArea, "Work")];

    private readonly TestMode _mode;
    private readonly TimeProvider _clock;
    private readonly OpsOptions _options;

    // How each polled source's simulated reader is doing; one not listed reads well.
    private readonly Dictionary<Polled, Reading> _reading = [];

    // Each simulated account's state, kept as the real readers keep theirs: a slot of its own on the same clock.
    private readonly Dictionary<string, SourceSlot<bool>> _accountSlots = new(StringComparer.Ordinal);
    private readonly HashSet<string> _brokenAccounts = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly List<Simulation> _catalog = [];
    private readonly List<StartedSession> _sessions = [];
    private readonly List<StartedRun> _runs = [];
    private int _started;
    private int _samplesUsed;
    private int _runsStarted;
    private int _workflowsUsed;
    private readonly List<StartedPipeline> _pipelines = [];
    private int _pipelinesStarted;
    private int _pipelinesUsed;

    // Every simulated folder: each repo's main clone first, then worktrees in the order they came (a session's when it
    // starts, or one added by its own event).
    private readonly List<StartedFolder> _folders = [.. mainClones()];
    private readonly Dictionary<string, DateTimeOffset> _fetchedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _mergedBranches = new(StringComparer.Ordinal);
    private int _worktreesAdded;

    /// <summary>Registers every simulation.</summary>
    public Simulator(TestMode mode, TimeProvider clock, OpsOptions options)
    {
        _mode = mode;
        _clock = clock;
        _options = options;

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

        register("run-queued", "A run is queued", OpsArea, GitHubGroup, () => null, queueRun);
        registerRun("run-starts", "A queued run starts", "No simulated run is queued",
            run => run.Status == RunStatus.Queued,
            run => run with { Status = RunStatus.Running, StartedAt = _clock.GetUtcNow() });
        registerRun("run-advances", "A run moves to its next step", "No running simulated run has a step left",
            run => running(run) && !onLastStep(run),
            run => run.Step + 1 < run.Workflow.Jobs[run.Job].Steps.Count ? run with { Step = run.Step + 1 } : run with { Job = run.Job + 1, Step = 0 });
        registerRun("run-passes", "A run passes", NoneRunning, running,
            run => run with { Status = RunStatus.Passed, FinishedAt = _clock.GetUtcNow() });
        registerRun("run-fails", "A run fails at its step", NoneRunning, running,
            run => run with { Status = RunStatus.Failed, FinishedAt = _clock.GetUtcNow() });
        registerRun("run-cancelled", "A run is cancelled", "No simulated run is queued or running", live, _ => null);
        registerRun("run-slow", "A run takes far longer than usual", NoneRunning, running,
            run => run with { StartedAt = _clock.GetUtcNow() - TimeSpan.FromSeconds(run.Workflow.UsualSeconds * SlowTimes + 30) });
        register("runs-start-together", "Several workflows start at once", OpsArea, GitHubGroup, () => null, startTogether);

        register("pipeline-starts", "A pipeline starts", OpsArea, AwsGroup,
            () => nextPipeline() is null ? "Every simulated pipeline is running" : null, startPipeline);
        registerPipeline("pipeline-advances", "A pipeline moves to its next stage", "No simulated pipeline has a stage left",
            pipeline => live(pipeline) && pipeline.Stage + 1 < stagesOf(pipeline).Count,
            pipeline => onStage(pipeline, pipeline.Stage + 1));
        registerPipeline("pipeline-waits", "A pipeline waits on a manual approval", "No running simulated pipeline has an approval ahead",
            pipeline => pipeline.Status == PipelineStatus.Running && approvalOf(pipeline) > pipeline.Stage,
            pipeline => onStage(pipeline, approvalOf(pipeline)));
        registerPipeline("pipeline-fails", "A pipeline fails at its stage", NonePipelineRunning, live,
            pipeline => pipeline with
            {
                Status = PipelineStatus.Failed,
                FinishedAt = _clock.GetUtcNow(),
                Error = pipeline.Status == PipelineStatus.Waiting ? "Approval rejected" : "Action execution failed",
            });
        registerPipeline("pipeline-succeeds", "A pipeline succeeds", NonePipelineRunning, live,
            pipeline => pipeline with { Status = PipelineStatus.Succeeded, FinishedAt = _clock.GetUtcNow() });
        registerPipeline("build-fails", "A CodeBuild fails, with its last log lines", "No simulated pipeline is running a build",
            pipeline => pipeline.Status == PipelineStatus.Running,
            pipeline => pipeline with
            {
                Status = PipelineStatus.Failed,
                // Still on Source, it gets as far as its build and fails there.
                Stage = stagesOf(pipeline)[pipeline.Stage].Kind == StageKind.Build ? pipeline.Stage : pipeline.Stage + 1,
                FinishedAt = _clock.GetUtcNow(),
                Error = "Build terminated with state: FAILED",
                LogLines = BuildLog,
            });

        registerFolder("git-uncommitted", "A folder gets uncommitted files",
            folder => folder with { Uncommitted = folder.Uncommitted + UncommittedFiles });
        // A commit on no branch of origin isn't on its deploy branch either: it is ahead as well.
        registerFolder("git-unpushed", "A folder gets unpushed commits",
            folder => folder with { Unpushed = folder.Unpushed + UnpushedCommits, Ahead = folder.Ahead + UnpushedCommits });
        registerFolder("git-ahead", "A folder goes ahead of its deploy branch", folder => folder with { Ahead = folder.Ahead + CommitsAhead });
        registerFolder("git-behind", "A folder goes behind its deploy branch", folder => folder with { Behind = folder.Behind + CommitsBehind });
        register("git-fetch-old", "A folder’s last fetch becomes old", OpsArea, LocalGitGroup, () => null,
            () => _fetchedAt[_folders[folderInPlay()].Repo] = _clock.GetUtcNow() - OldFetch);
        register("git-worktree-added", "A worktree is added", OpsArea, LocalGitGroup, () => null, addWorktree);
        register("git-worktree-missing", "A worktree’s folder goes missing", OpsArea, LocalGitGroup,
            () => _folders.Any(worktreeHere) ? null : NoWorktree,
            () =>
            {
                var index = _folders.FindLastIndex(worktreeHere);
                _folders[index] = _folders[index] with { Gone = true };
            });
        register("git-branch-merged", "A branch becomes merged and could be cleaned up", OpsArea, LocalGitGroup, () => null, () =>
        {
            var repo = _folders[folderInPlay()].Repo;
            _mergedBranches[repo] = _mergedBranches.GetValueOrDefault(repo) + 1;
        });
        register("git-clean", "Everything in a folder is committed and pushed", OpsArea, LocalGitGroup,
            () => _folders.Any(hasWork) ? null : NoFolderWork,
            () =>
            {
                var index = _folders.FindLastIndex(hasWork);
                var folder = _folders[index];
                // A main clone pushes to its deploy branch, so it is no longer ahead by those commits; a work branch
                // pushes to its own, and stays ahead.
                _folders[index] = folder with { Uncommitted = 0, Unpushed = 0, Ahead = folder.IsMain ? folder.Ahead - folder.Unpushed : folder.Ahead };
            });

        // Sessions isn't polled, so it has no stale: its in-between state is degraded, when the process check can't
        // read Claude Code's session files. Each goes through the entry point the real board is told by: a sweep's
        // report, and an event Wren can't read. A sweep also drops sessions past their time limit, as a real one does.
        register("source-sessions-stale", "Sessions goes degraded (session files can’t be read)", OpsArea, SourcesGroup,
            () => sessionsStatus() switch
            {
                SourceStatus.Ok => null,
                SourceStatus.Degraded => "Sessions is already degraded",
                _ => "Sessions is broken",
            },
            () => _mode.SimulatedBoard.Sweep(LivenessReport.Unreadable));
        register("source-sessions-breaks", "Sessions breaks (an event Wren can’t read)", OpsArea, SourcesGroup,
            () => sessionsStatus() == SourceStatus.Broken ? "Sessions is already broken" : null,
            () => _mode.SimulatedBoard.MarkNotUnderstood());
        register("source-sessions-recovers", "Sessions recovers", OpsArea, SourcesGroup,
            () => sessionsStatus() == SourceStatus.Ok ? "Sessions is live" : null,
            () =>
            {
                // An event Wren understands ends broken, even one the board has no use for; a process check that
                // reads its files again ends degraded.
                _mode.SimulatedBoard.Apply(new SessionEvent("sim-source", "Notification", Repos[0].Name, "", NotificationType: "idle_prompt"));
                _mode.SimulatedBoard.Sweep(LivenessReport.Off);
            });
        registerSource(Polled.LocalGit, "local-git", "Local git");
        registerSource(Polled.GitHub, "github", "GitHub");
        registerSource(Polled.Aws, "aws", "AWS");
        registerAccount("github", "GitHub", BreakingGitHubAccount, "A GitHub account breaks (token expired)");
        registerAccount("aws", "AWS", BreakingAwsAccount, "An AWS account breaks (profile not found)");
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
            _runs.Clear();
            _started = 0;
            _samplesUsed = 0;
            _runsStarted = 0;
            _workflowsUsed = 0;
            _pipelines.Clear();
            _pipelinesStarted = 0;
            _pipelinesUsed = 0;
            _folders.Clear();
            _folders.AddRange(mainClones());
            _fetchedAt.Clear();
            _mergedBranches.Clear();
            _worktreesAdded = 0;
            _reading.Clear();
            _accountSlots.Clear();
            _brokenAccounts.Clear();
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

    // A run event: it acts on the newest simulated run that is a target, and can't apply with none. `change` answers
    // the run as it is afterwards, or null when it leaves GitHub's list (cancelled).
    private void registerRun(string id, string label, string noTarget, Func<StartedRun, bool> isTarget, Func<StartedRun, StartedRun?> change) =>
        register(id, label, OpsArea, GitHubGroup, () => _runs.Any(isTarget) ? null : noTarget, () =>
        {
            var index = _runs.FindLastIndex(run => isTarget(run));
            if (change(_runs[index]) is { } changed)
                _runs[index] = changed;
            else
                _runs.RemoveAt(index);
            forgetOlderRuns();
        });

    // A pipeline event: it acts on the newest simulated pipeline run that is a target, and can't apply with none.
    private void registerPipeline(string id, string label, string noTarget, Func<StartedPipeline, bool> isTarget, Func<StartedPipeline, StartedPipeline> change) =>
        register(id, label, OpsArea, AwsGroup, () => _pipelines.Any(isTarget) ? null : noTarget, () =>
        {
            var index = _pipelines.FindLastIndex(pipeline => isTarget(pipeline));
            _pipelines[index] = change(_pipelines[index]);
        });

    // A folder event: it acts on the folder in play, and can always apply (a main clone is always there).
    private void registerFolder(string id, string label, Func<StartedFolder, StartedFolder> change) =>
        register(id, label, OpsArea, LocalGitGroup, () => null, () =>
        {
            var index = folderInPlay();
            _folders[index] = change(_folders[index]);
        });

    // A polled source's three events. Stale is the reader no longer answering: nothing shows until two of the
    // source's read intervals have passed on the clock, as for a real source, and it then stays stale until it
    // recovers. Broken shows at once.
    private void registerSource(Polled source, string key, string name)
    {
        register($"source-{key}-stale", $"{name} goes stale (after two missed reads)", OpsArea, SourcesGroup,
            () => reading(source) switch
            {
                Reading.Well => null,
                Reading.NotAnswering => $"{name} has already stopped reading",
                _ => $"{name} is broken",
            },
            () => _reading[source] = Reading.NotAnswering);
        register($"source-{key}-breaks", $"{name} breaks", OpsArea, SourcesGroup,
            () => reading(source) == Reading.Broken ? $"{name} is already broken" : null,
            () => _reading[source] = Reading.Broken);
        register($"source-{key}-recovers", $"{name} recovers", OpsArea, SourcesGroup,
            () => reading(source) == Reading.Well ? $"{name} is live" : null,
            () => _reading.Remove(source));
    }

    // One account's two events: it is turned away while its source's other account still reads, and reads again.
    private void registerAccount(string key, string name, string accountId, string breaks)
    {
        register($"account-{key}-breaks", breaks, OpsArea, SourcesGroup,
            () => _brokenAccounts.Contains(accountId) ? $"The simulated {name} account is already broken" : null,
            () => _brokenAccounts.Add(accountId));
        register($"account-{key}-recovers", $"The {name} account recovers", OpsArea, SourcesGroup,
            () => _brokenAccounts.Contains(accountId) ? null : $"No simulated {name} account is broken",
            () => _brokenAccounts.Remove(accountId));
    }

    private Reading reading(Polled source) => _reading.GetValueOrDefault(source, Reading.Well);

    private SourceStatus sessionsStatus() => _mode.SimulatedBoard.Current().Source.Status;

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

        // A session works in its branch's worktree: the folder is there, new if it had gone missing.
        var path = worktreeOf(session);
        _folders.RemoveAll(folder => folder.Path == path && folder.Gone);
        if (_folders.All(folder => folder.Path != path))
            _folders.Add(new StartedFolder(repo, path, branch, IsMain: false));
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

    private static bool running(StartedRun run) => run.Status == RunStatus.Running;

    private static bool live(StartedRun run) => run.Status is RunStatus.Queued or RunStatus.Running;

    private static bool onLastStep(StartedRun run) =>
        run.Job == run.Workflow.Jobs.Count - 1 && run.Step == run.Workflow.Jobs[run.Job].Steps.Count - 1;

    // The next workflow's run, queued.
    private void queueRun()
    {
        addRun(Workflows[_workflowsUsed % Workflows.Count], RunStatus.Queued);
        _workflowsUsed++;
    }

    // One run of every workflow, all running on one repo and branch.
    private void startTogether()
    {
        foreach (var workflow in Workflows)
            addRun(workflow, RunStatus.Running);
    }

    // A new run on the newest simulated session's repo and branch, so it joins the situation on the board; with no
    // session, on the first repo's first deploy branch.
    private void addRun(SimulatedWorkflow workflow, RunStatus status)
    {
        var (repo, branch) = _sessions.Count > 0 ? (_sessions[^1].Repo, _sessions[^1].Branch) : (Repos[0].Name, Repos[0].DeployBranches[0]);
        _runsStarted++;
        _runs.Add(new StartedRun(1000 + _runsStarted, repo, branch, workflow, status, 0, 0, _clock.GetUtcNow(), null));
    }

    // GitHub shows only the latest finished run of a workflow on a branch: an older one is never read again.
    private void forgetOlderRuns()
    {
        var latest = _runs.Where(run => !live(run)).GroupBy(run => (run.Repo, run.Workflow.File, run.Branch)).Select(group => group.Last()).ToHashSet();
        _runs.RemoveAll(run => !live(run) && !latest.Contains(run));
    }

    // A simulated repo's Actions, shaped as the real reader shapes GitHub's answer: every queued or running run,
    // newest first, then the latest finished run of each workflow on each branch (failed ones as runs, passed ones
    // summed up).
    private ActionsRepo actions(SimulatedRepo repo)
    {
        var runs = _runs.Where(run => run.Repo == repo.Name).Reverse().ToList();
        var finished = runs.Where(run => !live(run)).ToList();
        var passed = finished.Where(run => run.Status == RunStatus.Passed).ToList();
        return new ActionsRepo(
            repo.Name, repo.GitHubAccountId, "ok", null, null,
            [.. runs.Where(live).Concat(finished.Where(run => run.Status == RunStatus.Failed)).Select(shown)],
            passed.Count == 0 ? null : new ActionsPassed(passed.Count, [.. passed.Select(run => run.Branch).Distinct(StringComparer.Ordinal)]),
            [.. finished.Select(run => new FinishedRun(run.Workflow.File, run.Branch, run.Status == RunStatus.Passed, run.FinishedAt!.Value, headSha(run)))]);
    }

    // One run as the real reader reports it: no job or step while queued, a usual time only while running, and how
    // long it ran once failed. GitHub gives no failure message, so neither does this.
    private static ActionsRun shown(StartedRun run)
    {
        if (run.Status == RunStatus.Queued)
            return new ActionsRun(run.Id, run.Workflow.File, run.Branch, "queued", null, null, run.StartedAt, null, null, null);
        var job = run.Workflow.Jobs[run.Job];
        var step = new ActionsStep(job.Steps[run.Step], run.Step + 1, job.Steps.Count);
        return run.Status == RunStatus.Running
            ? new ActionsRun(run.Id, run.Workflow.File, run.Branch, "running", job.Name, step, run.StartedAt, run.Workflow.UsualSeconds, null, null)
            : new ActionsRun(run.Id, run.Workflow.File, run.Branch, "failed", job.Name, step, run.StartedAt, null, (int)Math.Max(0, (run.FinishedAt!.Value - run.StartedAt).TotalSeconds), null);
    }

    // A made-up commit for a run, the same each time it is read.
    private static string headSha(StartedRun run) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(BitConverter.GetBytes(run.Id)));

    private static bool live(StartedPipeline pipeline) => pipeline.Status is PipelineStatus.Running or PipelineStatus.Waiting;

    private static IReadOnlyList<SimulatedStage> stagesOf(StartedPipeline pipeline) => pipeline.Pipeline.Approval ? StagesWithApproval : Stages;

    // The index of the pipeline's approval stage, or -1 when it has none.
    private static int approvalOf(StartedPipeline pipeline) => stagesOf(pipeline).ToList().IndexOf(Approve);

    // The pipeline on another of its stages, from now: an approval stage holds it waiting, as AWS does.
    private StartedPipeline onStage(StartedPipeline pipeline, int stage) => pipeline with
    {
        Stage = stage,
        Status = stagesOf(pipeline)[stage].Kind == StageKind.Approval ? PipelineStatus.Waiting : PipelineStatus.Running,
        StageSince = _clock.GetUtcNow(),
    };

    // The index, in the order pipelines start, of the next one that isn't already running; null when every one is.
    private int? nextPipeline()
    {
        for (var offset = 0; offset < BoundPipelines.Count; offset++)
        {
            var index = (_pipelinesUsed + offset) % BoundPipelines.Count;
            if (!_pipelines.Any(pipeline => pipeline.Pipeline == BoundPipelines[index] && live(pipeline)))
                return index;
        }
        return null;
    }

    // A new run of the next pipeline, on its first stage. AWS shows only a pipeline's latest run: an earlier, finished
    // one is never read again.
    private void startPipeline()
    {
        var index = nextPipeline()!.Value;
        var pipeline = BoundPipelines[index];
        _pipelinesUsed = index + 1;
        _pipelines.RemoveAll(earlier => earlier.Pipeline == pipeline);
        var now = _clock.GetUtcNow();
        _pipelines.Add(new StartedPipeline(_pipelinesStarted, pipeline, PipelineStatus.Running, 0, now, now, null, null, null));
        _pipelinesStarted++;
    }

    // A simulated repo's pipelines, shaped as the real reader shapes AWS's answer: the latest run of each bound
    // pipeline that has run, in the order they are bound.
    private AwsRepo pipelines(SimulatedRepo repo, DateTimeOffset now) => new(
        repo.Name, repo.AwsAccountId!, "ok", null, null,
        [.. repo.Pipelines.SelectMany(bound => _pipelines.Where(run => run.Pipeline == bound)).Select(run => shown(run, now))]);

    // One pipeline run as the real reader reports it: how long only for the stage it is running or waiting on, no
    // stage number once it has succeeded, and a message and a stage only when it failed.
    private static PipelineRunView shown(StartedPipeline run, DateTimeOffset now)
    {
        var failed = run.Status == PipelineStatus.Failed;
        var succeeded = run.Status == PipelineStatus.Succeeded;
        var here = run.Status switch
        {
            PipelineStatus.Running => "running",
            PipelineStatus.Waiting => "waiting",
            _ => "failed",
        };
        var stages = stagesOf(run).Select((stage, index) => new PipelineStageView(
            stage.Name,
            succeeded || index < run.Stage ? "done" : index == run.Stage ? here : "notReached",
            index == run.Stage && live(run) ? (int)Math.Max(0, (now - run.StageSince).TotalSeconds) : null)).ToList();
        return new PipelineRunView(
            run.Pipeline.Name, run.Pipeline.Branch, succeeded ? "succeeded" : here,
            PipelineTitles[run.Number % PipelineTitles.Count],
            Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(BitConverter.GetBytes(run.Number)))[..7],
            run.StartedAt, run.FinishedAt, succeeded ? null : run.Stage + 1, stages, failed ? stages[run.Stage].Name : null, run.Error, run.LogLines);
    }

    // Every simulated source's read, reported through the entry points the real readers use. Called under the lock.
    private void read()
    {
        var now = _clock.GetUtcNow();
        var sources = _mode.SimulatedSources;
        var last = sources.Current();

        switch (reading(Polled.LocalGit))
        {
            case Reading.Well:
                sources.LocalGitRead(Repos.ToDictionary(repo => repo.Name, repo => localGit(repo, now), StringComparer.OrdinalIgnoreCase));
                break;
            case Reading.NotAnswering:
                sources.LocalGitFailed();
                break;
            default:
                sources.LocalGitBroken(GitProblem);
                break;
        }

        // A repo whose account is turned away keeps the runs it last read, as the real reader's does.
        var lastActions = last.GitHub?.Data.Repos;
        var github = accountReads(
            Polled.GitHub, Repos.Select(repo => repo.GitHubAccountId), _options.GitHubInterval, BreakingGitHubAccount, TokenExpired, TokenRefused, now);
        if (reading(Polled.GitHub) == Reading.NotAnswering)
            sources.GitHubFailed(last.GitHub is { } shown ? shown.Data with { Accounts = github } : null);
        else
        {
            var data = new GitHubSource(
                Repos.ToDictionary(
                    repo => repo.Name,
                    repo => github[repo.GitHubAccountId] is { Status: SourceState.Broken } account
                        ? cantRead(repo, account, lastActions?.GetValueOrDefault(repo.Name))
                        : actions(repo),
                    StringComparer.OrdinalIgnoreCase),
                github);
            if (reading(Polled.GitHub) == Reading.Broken)
                sources.GitHubBroken(NoGitHubAccount, data);
            else
                sources.GitHubRead(data);
        }

        var deploying = Repos.Where(repo => repo.AwsAccountId is not null && repo.Pipelines.Count > 0).ToList();
        var lastPipelines = last.Aws?.Data.Repos;
        var aws = accountReads(
            Polled.Aws, deploying.Select(repo => repo.AwsAccountId!), _options.AwsInterval, BreakingAwsAccount, ProfileNotFound, ProfileSignedOut, now);
        if (reading(Polled.Aws) == Reading.NotAnswering)
            sources.AwsFailed(last.Aws is { } shownAws ? shownAws.Data with { Accounts = aws } : null);
        else
        {
            var data = new AwsSource(
                deploying.ToDictionary(
                    repo => repo.Name,
                    repo => aws[repo.AwsAccountId!] is { Status: SourceState.Broken } account
                        ? new AwsRepo(repo.Name, repo.AwsAccountId!, "broken", account.Since, account.Problem, lastPipelines?.GetValueOrDefault(repo.Name)?.Pipelines ?? [])
                        : pipelines(repo, now),
                    StringComparer.OrdinalIgnoreCase),
                aws);
            if (reading(Polled.Aws) == Reading.Broken)
                sources.AwsBroken(NoAwsAccount, data);
            else
                sources.AwsRead(data);
        }
    }

    // A simulated repo whose GitHub account is turned away: broken since its account was, for its account's reason.
    private static ActionsRepo cantRead(SimulatedRepo repo, AccountRead account, ActionsRepo? last) => new(
        repo.Name, repo.GitHubAccountId, "broken", account.Since, account.Problem, last?.Runs ?? [], last?.Passed, last?.Finished ?? []);

    // One source's read with each of its accounts, reported to the account's slot as the real readers report theirs:
    // no answer while the source's reader isn't answering, turned away while the whole source is broken (for
    // `sourceProblem`) or the breaking account is (for `accountProblem`), and a good read otherwise.
    private Dictionary<string, AccountRead> accountReads(
        Polled source, IEnumerable<string> ids, TimeSpan interval, string breaking, string accountProblem, string sourceProblem, DateTimeOffset now) =>
        ids.Distinct().ToDictionary(id => id, id =>
        {
            if (!_accountSlots.TryGetValue(id, out var slot))
                _accountSlots[id] = slot = new SourceSlot<bool>(false, OpsOptions.StaleAfter(interval));
            var state = reading(source);
            if (state == Reading.NotAnswering)
                slot.Failed(now);
            else if (id == breaking && _brokenAccounts.Contains(id))
                slot.Broken(now, accountProblem);
            else if (state == Reading.Broken)
                slot.Broken(now, sourceProblem);
            else
                slot.Good(now, true);
            var view = slot.View(now)!;
            return new AccountRead(view.Status, view.Since, view.ReadAt, view.Problem);
        });

    // Every simulated repo's main clone, clean on its first deploy branch: the folders an empty board has.
    private static IEnumerable<StartedFolder> mainClones() =>
        Repos.Select(repo => new StartedFolder(repo.Name, repo.Folder, repo.DeployBranches[0], IsMain: true));

    private static bool worktreeHere(StartedFolder folder) => !folder.IsMain && !folder.Gone;

    private static bool hasWork(StartedFolder folder) => !folder.Gone && (folder.Uncommitted > 0 || folder.Unpushed > 0);

    // The index of the folder a folder event acts on: the newest worktree that is there, so it joins the newest
    // session's situation; with none, the first repo's main clone.
    private int folderInPlay() => Math.Max(0, _folders.FindLastIndex(worktreeHere));

    // A new, clean worktree beside the folder in play, on a branch of its own.
    private void addWorktree()
    {
        var beside = _folders[folderInPlay()].Repo;
        var repo = Repos.First(candidate => candidate.Name == beside);
        var name = WorktreeBranches[_worktreesAdded % WorktreeBranches.Count];
        var round = _worktreesAdded / WorktreeBranches.Count;
        var branch = round == 0 ? name : $"{name}-{round + 1}";
        _worktreesAdded++;
        _folders.Add(new StartedFolder(repo.Name, $"{repo.Folder}-{branch}", branch, IsMain: false));
    }

    // A simulated repo's folders, shaped as the real reader shapes what git answers: its main clone first, then its
    // worktrees. Its last fetch is just now until it is made old.
    private LocalGitRepo localGit(SimulatedRepo repo, DateTimeOffset now) => new(
        repo.Name, LocalGitStatus.Ok, null, null, repo.DeployBranches[0], _fetchedAt.GetValueOrDefault(repo.Name, now),
        _mergedBranches.GetValueOrDefault(repo.Name),
        [.. _folders.Where(folder => folder.Repo == repo.Name).Select(folder => shown(folder, repo))], repo.DeployBranches, Deploys: true);

    // One folder as the real reader reports it: a folder that is gone has no branch and no counts, and isn't a failure.
    // A main clone level with its deploy branch has its commits on every deploy branch; a work branch's have reached none.
    private static LocalGitFolder shown(StartedFolder folder, SimulatedRepo repo) => folder.Gone
        ? new LocalGitFolder(folder.Path, "", IsMain: false, Missing: true, 0, 0, null, null, Gone: true)
        : new LocalGitFolder(
            folder.Path, folder.Branch, folder.IsMain, Missing: false, folder.Uncommitted, folder.Unpushed, folder.Ahead, folder.Behind,
            folder.IsMain && folder.Ahead == 0 ? repo.DeployBranches : []);

    /// <summary>A polled source the simulator reads for.</summary>
    private enum Polled
    {
        /// <summary>Folders on this PC.</summary>
        LocalGit,

        /// <summary>GitHub Actions.</summary>
        GitHub,

        /// <summary>AWS pipelines.</summary>
        Aws,
    }

    /// <summary>How a polled source's simulated reader is doing.</summary>
    private enum Reading
    {
        /// <summary>Every read is a good one.</summary>
        Well,

        /// <summary>No read gets an answer: the source goes stale by the clock.</summary>
        NotAnswering,

        /// <summary>It can't read at all.</summary>
        Broken,
    }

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

    /// <summary>A simulated folder on this PC: a repo's main clone, or a worktree.</summary>
    /// <param name="Repo">Its simulated repo.</param>
    /// <param name="Path">The made-up folder.</param>
    /// <param name="Branch">The branch checked out in it.</param>
    /// <param name="IsMain">The main clone, not a worktree.</param>
    /// <param name="Gone">The folder isn't there any more: a deleted worktree.</param>
    /// <param name="Uncommitted">Files changed and not committed.</param>
    /// <param name="Unpushed">Commits on no branch of origin.</param>
    /// <param name="Ahead">Commits not on the repo's first deploy branch.</param>
    /// <param name="Behind">Commits on the repo's first deploy branch it doesn't have.</param>
    private sealed record StartedFolder(
        string Repo, string Path, string Branch, bool IsMain, bool Gone = false, int Uncommitted = 0, int Unpushed = 0, int Ahead = 0, int Behind = 0);

    /// <summary>One job of a simulated workflow.</summary>
    /// <param name="Name">The job's name.</param>
    /// <param name="Steps">Its steps' names, in order.</param>
    private sealed record SimulatedJob(string Name, IReadOnlyList<string> Steps);

    /// <summary>A simulated Actions workflow.</summary>
    /// <param name="File">Its workflow file, "ci.yml".</param>
    /// <param name="UsualSeconds">How long it usually takes.</param>
    /// <param name="Jobs">Its jobs, in the order a run goes through them.</param>
    private sealed record SimulatedWorkflow(string File, int UsualSeconds, IReadOnlyList<SimulatedJob> Jobs);

    /// <summary>Where a simulated run stands.</summary>
    private enum RunStatus
    {
        /// <summary>Waiting for a runner.</summary>
        Queued,

        /// <summary>On one of its steps.</summary>
        Running,

        /// <summary>Finished, failed at the step it was on.</summary>
        Failed,

        /// <summary>Finished, passed.</summary>
        Passed,
    }

    /// <summary>A simulated Actions run the simulator started.</summary>
    /// <param name="Id">Its run id.</param>
    /// <param name="Repo">Its simulated repo.</param>
    /// <param name="Branch">The branch it runs on.</param>
    /// <param name="Workflow">Its workflow.</param>
    /// <param name="Status">Where it stands.</param>
    /// <param name="Job">The index of the job it is on, or failed in.</param>
    /// <param name="Step">The index, in that job, of the step it is on, or failed at.</param>
    /// <param name="StartedAt">When it started, or was queued.</param>
    /// <param name="FinishedAt">When it finished; null until then.</param>
    private sealed record StartedRun(
        long Id, string Repo, string Branch, SimulatedWorkflow Workflow, RunStatus Status, int Job, int Step, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

    /// <summary>What a pipeline stage's action is.</summary>
    private enum StageKind
    {
        /// <summary>Fetches the commit.</summary>
        Source,

        /// <summary>A CodeBuild build: it has a log when it fails.</summary>
        Build,

        /// <summary>A manual approval: the pipeline waits on someone.</summary>
        Approval,
    }

    /// <summary>One stage of a simulated pipeline.</summary>
    /// <param name="Name">The stage's name.</param>
    /// <param name="Kind">What its action is.</param>
    private sealed record SimulatedStage(string Name, StageKind Kind);

    /// <summary>Where a simulated pipeline run stands.</summary>
    private enum PipelineStatus
    {
        /// <summary>On one of its stages.</summary>
        Running,

        /// <summary>Held on its approval stage.</summary>
        Waiting,

        /// <summary>Finished, failed at the stage it was on.</summary>
        Failed,

        /// <summary>Finished, every stage done.</summary>
        Succeeded,
    }

    /// <summary>A simulated pipeline's latest run.</summary>
    /// <param name="Number">Which run the simulator started, counted from 0: its commit and title come from it.</param>
    /// <param name="Pipeline">The bound pipeline it is a run of.</param>
    /// <param name="Status">Where it stands.</param>
    /// <param name="Stage">The index of the stage it is on, or failed at.</param>
    /// <param name="StartedAt">When it started.</param>
    /// <param name="StageSince">When it reached the stage it is on.</param>
    /// <param name="FinishedAt">When it finished; null until then.</param>
    /// <param name="Error">The failed action's message; null unless it failed.</param>
    /// <param name="LogLines">The failed build's last log lines; null unless a build failed.</param>
    private sealed record StartedPipeline(
        int Number, SimulatedPipeline Pipeline, PipelineStatus Status, int Stage, DateTimeOffset StartedAt, DateTimeOffset StageSince,
        DateTimeOffset? FinishedAt, string? Error, IReadOnlyList<string>? LogLines);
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
