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
/// <param name="Beanstalk">The Elastic Beanstalk environment its Deploy stage deploys to (#62); null when it deploys another way.</param>
public sealed record SimulatedPipeline(string Name, string Branch, bool Approval = false, SimulatedBeanstalk? Beanstalk = null);

/// <summary>A simulated Elastic Beanstalk environment a pipeline deploys to.</summary>
/// <param name="Environment">Its name, "LaurensHope-Production-2025".</param>
/// <param name="Servers">How many servers it serves with: 1 deploys in four steps, more in five.</param>
public sealed record SimulatedBeanstalk(string Environment, int Servers);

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

/// <summary>One scenario as the Test page lists it: scripted steps that play on the server's clock.</summary>
/// <param name="Id">What the page sends to start it.</param>
/// <param name="Label">The words on its button.</param>
/// <param name="About">What it shows, in a line.</param>
public sealed record ScenarioView(string Id, string Label, string About);

/// <summary>The scenario that is playing, and how far along it is.</summary>
/// <param name="Id">Its id in the catalog.</param>
/// <param name="Label">Its name.</param>
/// <param name="Step">How many of its steps have played.</param>
/// <param name="Steps">How many steps it has.</param>
public sealed record PlayingView(string Id, string Label, int Step, int Steps);

/// <summary>One area's simulations. An area with none yet (Work) is listed with no scenarios and no groups.</summary>
/// <param name="Id">The area's id, as the front end's registry names it.</param>
/// <param name="Name">The area's name.</param>
/// <param name="Scenarios">Its scenarios, in the order they were registered.</param>
/// <param name="Groups">Its groups, by source.</param>
public sealed record SimulationAreaView(string Id, string Name, IReadOnlyList<ScenarioView> Scenarios, IReadOnlyList<SimulationGroupView> Groups);

/// <summary>What the Test page reads: the mode, the catalog of what the server can simulate, and the scenario playing.</summary>
/// <param name="TestMode">True while test mode is on.</param>
/// <param name="Areas">Every area, each with its simulations.</param>
/// <param name="Playing">The scenario that is playing; null when none is.</param>
public sealed record TestStateView(bool TestMode, IReadOnlyList<SimulationAreaView> Areas, PlayingView? Playing);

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
/// simulation picks its own target on the simulated board as it stands. A scenario is scripted steps of the same
/// simulations, played on the server's clock, one scenario at a time.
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

    /// <summary>The group for a branch moving along its path of work, through every source.</summary>
    public const string PathGroup = "Path of work";

    /// <summary>The group for a simulated walk from Workbench (#49), one event per stage.</summary>
    public const string WalksGroup = "Walks";

    /// <summary>The group for simulated Beanstalk deploys inside a pipeline's Deploy stage (#62): every state Design drew.</summary>
    public const string BeanstalkGroup = "Beanstalk deploys";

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
            [
                new("laurens-hope-site-deploy-master", "master", Beanstalk: new("Laurenshope-Staging-2025", 1)),
                new("laurens-hope-site-deploy-production", "production", Approval: true, Beanstalk: new("LaurensHope-Production-2025", 3)),
            ],
            @"C:\Users\mike\source\repos\laurens-hope-site"),
        new("laurens-hope/laurens-hope-inventory", "sim-gh-work", "sim-aws-work", ["master", "staging", "production"],
            [
                new("laurens-hope-inventory-admin-deploy-staging", "staging", Beanstalk: new("LaurensHope-Inventory-Core-Staging", 1)),
                new(FirstPipeline, "production", Approval: true, Beanstalk: new("LaurensHope-Production-Admin-2025", 3)),
            ],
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

    private const string LongCommandDescription = "Run the low-stock report tests";

    // A one-line command, for a permission ask that fits anywhere.
    private const string ShortCommand = "git status";

    private const string TaskListTool = "mcp__ccd_turn__update_plan";
    private const string NoneWorking = "No simulated session is Working";
    private const string NoneRunning = "No simulated run is running";
    private const string NoQuestion = "No simulated session is asking a question";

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

    private const string NoBranch = "No simulated branch is on this PC";
    private const string PathEnded = "The simulated branch is at the end of its path";

    // The workflow that runs on a branch when it is pushed, and on a deploy branch with no pipeline when work is merged there.
    private static readonly SimulatedWorkflow Ci = Workflows[0];

    // Busy afternoon's second branch on a repo: a session of its own, beside the sample's.
    private static readonly (string Branch, string Prompt) SiteSecond = ("issue-325", "Show the engraving preview on the product page");
    private static readonly (string Branch, string Prompt) MorningWordSecond = ("issue-61", "Add the weekly summary email");

    // What a simulated session says when its turn ends on a commit or a merge question.
    private const string CommitQuestion = "That’s built and the tests pass.\n\nShall I commit it?";
    private const string MergeQuestion = "The branch is reviewed and CI is green.\n\nMerge it into main?";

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

    // The repos a run has been simulated on: they have workflows from then on, whatever became of the run.
    private readonly HashSet<string> _withWorkflows = new(StringComparer.Ordinal);
    private int _started;

    // Simulated sessions whose glance the Test page made can't-read (#74).
    private readonly HashSet<string> _unreadableGlances = new(StringComparer.Ordinal);
    private int _samplesUsed;
    private int _runsStarted;
    private int _workflowsUsed;
    private readonly List<StartedPipeline> _pipelines = [];
    private int _pipelinesStarted;
    private int _pipelinesUsed;

    // True while Wren may not read Beanstalk: the deploys' progress is dropped, and nothing else changes (#71).
    private bool _beanstalkDenied;

    // Every simulated folder: each repo's main clone first, then worktrees in the order they came (a session's when it
    // starts, or one added by its own event).
    private readonly List<StartedFolder> _folders = [.. mainClones()];
    private readonly Dictionary<string, DateTimeOffset> _fetchedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _mergedBranches = new(StringComparer.Ordinal);
    private int _worktreesAdded;

    // The scenario that is playing, when it started by the server's clock, and how many of its steps have played.
    private readonly List<Scenario> _scenarios = [];
    private Scenario? _playing;
    private DateTimeOffset _playingSince;
    private int _played;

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
            view => view.State is SessionState.YourTurn or SessionState.NeedsYou, goWorking);
        registerSession("session-your-turn", "A session goes Your turn", NoneWorking, working, goYourTurn);
        registerSession("session-needs-you", "A session Needs you in the terminal (long command, no Ask on Ops)", NoneWorking, working, needYou);
        registerSession("session-asks", "A session asks to run a command (Allow / Deny on Ops)", NoneWorking, working,
            session => ask(session, LongCommand, LongCommandDescription));
        registerSession("session-asks-short", "A session asks to run a short command (git status)", NoneWorking, working,
            session => ask(session, ShortCommand, "Show the working tree status"));
        registerSession("session-asks-question", "A session asks Mike a question (AskUserQuestion: answered in the session)", NoneWorking, working,
            session => askTool(session, AskKeys.UserQuestionTool, json(UserQuestionSample)));
        registerQuestion("session-question-commit", "A session asks: commit it? (Commit it on Ops)", CommitQuestion);
        registerQuestion("session-question-merge", "A session asks: merge it? (Merge / Not yet)", MergeQuestion);
        registerQuestion("session-question-push", "A session asks: push it? (Push / Not yet)", "Committed on the branch.\n\nWant me to push it?");
        registerQuestion("session-question-other", "A session asks something else (Yes / Not yet)", "The low-stock report is on the dashboard.\n\nShould I add a CSV export too?");
        register("session-question-released", "A session’s question is answered in the session", OpsArea, SessionsGroup,
            () => openQuestion() is null ? NoQuestion : null,
            () => apply(openQuestion()!.Value.Session, "UserPromptSubmit", hookEvent => hookEvent with { Prompt = "Yes, go ahead." }));
        register("session-question-times-out", "A session’s question times out (Answer in the session)", OpsArea, SessionsGroup,
            () => openQuestion() is null ? NoQuestion : null,
            () => _mode.SimulatedBoard.CloseAsk(openQuestion()!.Value.AskId, AskState.TimedOut));
        registerSession("session-fails", "A session’s turn fails (rate limit)", NoneWorking, working,
            session => apply(session, "StopFailure", hookEvent => hookEvent with
            {
                Error = "rate_limit",
                LastAssistantMessage = "Rate limit reached. The turn stopped before it finished; try again in a few minutes.",
            }));
        registerSession("session-tasks", "A session’s task list appears", "No Working simulated session needs a task list",
            view => working(view) && (view.Tasks is null || view.Tasks.All(step => step.Status == TaskLists.Completed)),
            newTaskList);
        registerSession("session-task-advance", "A session’s task list advances a step", "No Working simulated session has a step left",
            view => working(view) && view.Tasks is not null && view.Tasks.Any(step => step.Status != TaskLists.Completed),
            session => taskList(session, new { advance = true }));
        registerSession("subagent-start", "A subagent starts", NoneWorking, working,
            session => apply(session, "SubagentStart", hookEvent => hookEvent with { AgentId = "sim-agent" }));
        registerSession("subagent-stop", "A subagent stops", "No simulated session has a subagent running",
            view => view.Subagents > 0,
            session => apply(session, "SubagentStop", hookEvent => hookEvent with { AgentId = "sim-agent" }));
        registerSession("session-tool", "A session runs a tool (what it is doing now, on the Edge)", NoneWorking, working, session =>
        {
            var (tool, input) = ToolSamples[_toolsUsed % ToolSamples.Count];
            _toolsUsed++;
            startTool(session, tool, input(session), TimeSpan.Zero);
        });
        registerSession("session-glance-unreadable", "A session’s glance can’t read its transcript", "No simulated session to break",
            view => !_unreadableGlances.Contains(view.Id), session => _unreadableGlances.Add(session.Id));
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
                Deploy = pipeline.Deploy is { } deploy ? deploy with { Failed = true, FinishedAt = _clock.GetUtcNow() } : null,
            });
        registerPipeline("pipeline-succeeds", "A pipeline succeeds", NonePipelineRunning, live, succeed);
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

        // Beanstalk deploys (#62, #73): one event per state on Design's board 3, each setting the site's deploy there
        // outright, so a walk can shoot it; then a playback a step at a time, and the reads that change the line.
        registerDeploy("deploy-test-server", "A Beanstalk deploy launches its test server (step 1, 0 of 3)", SiteProduction,
            ran: 12, deployed: 2, since: 2, new SimDeploy(1, 0, 0));
        registerDeploy("deploy-remaining-servers", "A Beanstalk deploy launches the remaining servers (step 2, 1 of 3 healthy)", SiteProduction,
            ran: 27, deployed: 25, since: 6, new SimDeploy(2, 1, 0));
        registerDeploy("deploy-switching-over", "A Beanstalk deploy switches over (step 3)", SiteProduction,
            ran: 39, deployed: 37, since: 1, new SimDeploy(3, 3, 0));
        registerDeploy("deploy-live", "A Beanstalk deploy is live and cleaning up (step 4, 2 of 3 old shut down)", SiteProduction,
            ran: 43, deployed: 41, since: 2, new SimDeploy(4, 3, 2));
        register("deploy-completes", "A Beanstalk deploy completes (took 46 min)", OpsArea, BeanstalkGroup, () => null,
            () => completedDeploy(SiteProduction, ran: 55, took: 46));
        register("deploy-fails", "A Beanstalk deploy fails on its test server (old servers still live)", OpsArea, BeanstalkGroup, () => null,
            () => failedDeploy(SiteProduction, ran: 20, deployed: 18));
        registerDeploy("deploy-single-server", "A single-server Beanstalk deploy, staging (step 1 of 4, 1 of 1)", SiteStaging,
            ran: 24, deployed: 22, since: 22, new SimDeploy(1, 1, 0));
        register("deploy-next-step", "A Beanstalk deploy moves on (a server, or its next step)", OpsArea, BeanstalkGroup,
            () => _pipelines.Any(deploying) ? null : "No simulated Beanstalk deploy is running", () =>
            {
                var index = _pipelines.FindLastIndex(deploying);
                _pipelines[index] = nextDeployStep(_pipelines[index]);
            });
        register("deploy-no-finish-time", "Beanstalk deploys have too few past deploys (no finish time)", OpsArea, BeanstalkGroup,
            () => _pipelines.Any(run => run.Deploy is { NoHistory: false }) ? null : "No simulated Beanstalk deploy shows a finish time",
            () => everyDeploy(deploy => deploy with { NoHistory = true }));
        register("deploy-finish-time", "Beanstalk deploys have enough past deploys (finish time back)", OpsArea, BeanstalkGroup,
            () => _pipelines.Any(run => run.Deploy is { NoHistory: true }) ? null : "Every simulated Beanstalk deploy shows its finish time",
            () => everyDeploy(deploy => deploy with { NoHistory = false }));
        register("beanstalk-denied", "Wren may not read Beanstalk (no progress line, nothing else changes)", OpsArea, BeanstalkGroup,
            () => _beanstalkDenied ? "Beanstalk is already denied" : null, () => _beanstalkDenied = true);
        register("beanstalk-allowed", "Wren may read Beanstalk again", OpsArea, BeanstalkGroup,
            () => _beanstalkDenied ? null : "Beanstalk can be read", () => _beanstalkDenied = false);

        registerFolder("git-uncommitted", "A folder gets uncommitted files",
            folder => folder with { Uncommitted = folder.Uncommitted + UncommittedFiles });
        // A commit on no branch of origin isn't on its deploy branch either: it is ahead as well. New commits have
        // reached no deploy branch, wherever the branch's earlier ones got to.
        registerFolder("git-unpushed", "A folder gets unpushed commits",
            folder => folder with { Unpushed = folder.Unpushed + UnpushedCommits, Ahead = folder.Ahead + UnpushedCommits, Reached = 0 });
        registerFolder("git-ahead", "A folder goes ahead of its deploy branch", folder => folder with { Ahead = folder.Ahead + CommitsAhead, Reached = 0 });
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
            () => _mode.SweepSimulated(LivenessReport.Unreadable));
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
                _mode.SweepSimulated(LivenessReport.Off);
            });
        registerSource(Polled.LocalGit, "local-git", "Local git");
        registerSource(Polled.GitHub, "github", "GitHub");
        registerSource(Polled.Aws, "aws", "AWS");
        registerAccount("github", "GitHub", BreakingGitHubAccount, "A GitHub account breaks (token expired)");
        registerAccount("aws", "AWS", BreakingAwsAccount, "An AWS account breaks (profile not found)");

        // The path of work: the newest branch on this PC moves one step, through Local git, GitHub and AWS together.
        register("path-advances", "A branch moves one step along its path", OpsArea, PathGroup,
            () => !_folders.Any(worktreeHere) ? NoBranch : nextPathStep() is null ? PathEnded : null,
            () => nextPathStep()!());

        registerScenario("busy-afternoon", "Busy afternoon", "Four repos, one of them quiet, with seven sessions, runs and pipelines, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, busyAfternoon));
        registerScenario("quiet-morning", "Quiet morning", "Nothing running and no sessions; the last runs finished a while ago.",
            new ScenarioStep(TimeSpan.Zero, quietMorning));
        registerScenario("deploy-to-live", "Deploy from branch to live", "One branch travels its repo’s whole path, over a minute and a half.",
            [
                step(0, "session-start", "session-working", "git-unpushed"),
                step(10, "session-your-turn", "path-advances"),
                .. Enumerable.Range(2, 8).Select(press => step(press * 10, "path-advances")),
            ]);
        registerScenario("bad-day", "Bad day", "A failed run, a failed deploy, one source gone stale and one account broken, over half a minute.",
            new ScenarioStep(TimeSpan.Zero, badDayStarts),
            step(5, "source-local-git-stale"),
            step(10, "run-advances", "run-fails"),
            step(20, "pipeline-advances", "build-fails"),
            step(30, "account-github-breaks"));
        registerScenario("edge-working", "Edge: working",
            "Four repos with sessions running tools, Morning Word’s three workflows, a slow end-to-end run and a deploy, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, edgeWorking));
        registerScenario("edge-failed-and-waiting", "Edge: failed and waiting",
            "The site’s end-to-end run failed and the inventory’s production deploy waits on its approval, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, edgeFailedAndWaiting));
        // Walks (#49): one simulated walk, moved a stage at a time through the same board call Workbench's events reach.
        register("walk-walking", "A walk takes shots (Taking shots, n of m)", OpsArea, WalksGroup,
            () => _walk is { Stage: WalkStage.Walking } walking && walking.Shots.Done >= walking.Shots.Of ? "Every shot of the round is taken"
                : _walk is { Stage: WalkStage.Review or WalkStage.Decide } ? "The simulated walk is with Design or waiting on you" : null,
            takeShots);
        registerWalk("walk-review", "Design reviews the shots (n of m pass)", "No simulated walk has shots to review",
            walk => walk.Stage == WalkStage.Walking,
            walk => walk with { Stage = WalkStage.Review, Counts = walk.Round == 1 ? FirstReview : CleanReview, Shots = new(ShotsInRound, ShotsInRound) });
        registerWalk("walk-decide", "Design asks you to decide (You decide, amber)", "No simulated walk is with Design",
            walk => walk.Stage == WalkStage.Review,
            walk => walk with { Stage = WalkStage.Decide, Decisions = WalkDecisions });
        registerWalk("walk-fixing", "Code fixes what Design found (Code is fixing n)", "No simulated walk is with Design or waiting on you",
            walk => walk.Stage is WalkStage.Review or WalkStage.Decide,
            walk => walk with { Stage = WalkStage.Fixing, Decisions = [] });
        registerWalk("walk-signed-off", "Design signs the walk off", "No simulated walk is going",
            walk => walk.Stage != WalkStage.SignedOff,
            walk => walk with { Stage = WalkStage.SignedOff, Decisions = [] });
        registerScenario("new-ask-while-two-wait", "A new ask while two wait",
            "Morning Word Needs you and Wren asks to commit; three seconds later a merge question pops up on Morning Word.",
            new ScenarioStep(TimeSpan.Zero, twoWait),
            new ScenarioStep(TimeSpan.FromSeconds(3), newAskArrives));
        registerScenario("walk-round", "A full walk round",
            "Shots, Design’s review, your decisions and Code’s fixes, then a second round to sign-off, over 24 seconds.",
            step(0, "walk-walking"), step(3, "walk-walking"), step(6, "walk-walking"), step(9, "walk-review"), step(12, "walk-decide"),
            step(15, "walk-fixing"), step(18, "walk-walking"), step(21, "walk-review"), step(24, "walk-signed-off"));
        registerScenario("beanstalk-deploy", "A Beanstalk deploy, start to finish",
            "The site’s production deploy: its test server, the other two, the switch, the old servers shut down, complete, over half a minute.",
            [step(0, "deploy-test-server"), .. Enumerable.Range(1, 10).Select(press => step(press * 3, "deploy-next-step"))]);
        registerScenario("deploys-busy", "Deploys: a busy afternoon",
            "Production at step 2 with 1 of 3 up, staging on its one new server, and the admin deploy failed on its test server, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, deploysBusy));
        registerScenario("deploys-later", "Deploys: later on",
            "Production live and cleaning up, staging finished, and the admin deploy with no finish time, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, deploysLater));
        registerScenario("deploys-every-state", "Deploys: the other states",
            "Production’s test server, staging switching over, the inventory’s staging with no finish time, and the admin deploy complete, loaded at once.",
            new ScenarioStep(TimeSpan.Zero, deploysEveryState));
    }

    // The site's production and staging pipelines, and the inventory's: the deploys Design drew.
    private static SimulatedPipeline SiteProduction => Repos[0].Pipelines[1];
    private static SimulatedPipeline SiteStaging => Repos[0].Pipelines[0];
    private static SimulatedPipeline InventoryStaging => Repos[1].Pipelines[0];
    private static SimulatedPipeline InventoryProduction => Repos[1].Pipelines[1];

    // Deploys: a busy afternoon (Design's boards 1 and 4).
    private void deploysBusy()
    {
        deployAt(SiteStaging, ran: 24, deployed: 22, since: 22, new SimDeploy(1, 1, 0));
        deployAt(SiteProduction, ran: 27, deployed: 25, since: 6, new SimDeploy(2, 1, 0));
        failedDeploy(InventoryProduction, ran: 20, deployed: 18);
    }

    // Deploys: later on (boards 2 and 5).
    private void deploysLater()
    {
        completedDeploy(SiteStaging, ran: 33, took: 29);
        deployAt(SiteProduction, ran: 43, deployed: 41, since: 2, new SimDeploy(4, 3, 2));
        deployAt(InventoryProduction, ran: 31, deployed: 28, since: 8, new SimDeploy(2, 1, 0, NoHistory: true));
    }

    // Deploys: the states the afternoons leave out (boards 3 and 6).
    private void deploysEveryState()
    {
        deployAt(SiteStaging, ran: 28, deployed: 26, since: 1, new SimDeploy(3, 1, 0));
        deployAt(SiteProduction, ran: 12, deployed: 2, since: 2, new SimDeploy(1, 0, 0));
        deployAt(InventoryStaging, ran: 9, deployed: 7, since: 7, new SimDeploy(1, 0, 0, NoHistory: true));
        completedDeploy(InventoryProduction, ran: 55, took: 46);
    }

    // A deploy event that sets one pipeline's deploy outright.
    private void registerDeploy(string id, string label, SimulatedPipeline pipeline, int ran, int deployed, int since, SimDeploy deploy) =>
        register(id, label, OpsArea, BeanstalkGroup, () => null, () => deployAt(pipeline, ran, deployed, since, deploy));

    // A new run of the pipeline, on its Beanstalk Deploy stage: it has run `ran` minutes, its deploy `deployed`, the step
    // it is on `since`. Its earlier run goes, as AWS shows only the latest.
    private void deployAt(SimulatedPipeline pipeline, int ran, int deployed, int since, SimDeploy deploy, DateTimeOffset? at = null)
    {
        var now = at ?? _clock.GetUtcNow();
        runPipeline(pipeline);
        var run = _pipelines[^1];
        _pipelines[^1] = run with
        {
            Stage = stagesOf(run).Count - 1,
            StartedAt = now - TimeSpan.FromMinutes(ran),
            StageSince = now - TimeSpan.FromMinutes(deployed),
            Deploy = deploy with { StartedAt = now - TimeSpan.FromMinutes(deployed), StepSince = now - TimeSpan.FromMinutes(since) },
        };
    }

    // The pipeline's deploy, failed on its test server with Beanstalk's own error, as the admin deploy did on 2026-11-24.
    private void failedDeploy(SimulatedPipeline pipeline, int ran, int deployed)
    {
        var now = _clock.GetUtcNow();
        deployAt(pipeline, ran, deployed, deployed, new SimDeploy(1, 0, 0), now);
        _pipelines[^1] = _pipelines[^1] with
        {
            Status = PipelineStatus.Failed,
            FinishedAt = now,
            Error = "Deployment failed. Terminating new instances and temporary Auto Scaling group.",
            Deploy = _pipelines[^1].Deploy! with { Failed = true, FinishedAt = now },
        };
    }

    // The pipeline's deploy, complete after `took` minutes, its run after `ran`.
    private void completedDeploy(SimulatedPipeline pipeline, int ran, int took)
    {
        var now = _clock.GetUtcNow();
        deployAt(pipeline, ran, took, 0, new SimDeploy(4, pipeline.Beanstalk!.Servers, pipeline.Beanstalk.Servers), now);
        _pipelines[^1] = succeed(_pipelines[^1], now);
    }

    // A pipeline succeeds; its Beanstalk deploy, if it has one, completes with it.
    private StartedPipeline succeed(StartedPipeline pipeline) => succeed(pipeline, _clock.GetUtcNow());

    private StartedPipeline succeed(StartedPipeline pipeline, DateTimeOffset now)
    {
        var servers = pipeline.Pipeline.Beanstalk?.Servers ?? 0;
        return pipeline with
        {
            Status = PipelineStatus.Succeeded,
            FinishedAt = now,
            Deploy = pipeline.Deploy is { } deploy ? deploy with { Step = 5, Healthy = servers, ShutDown = servers, StepSince = now, FinishedAt = now } : null,
        };
    }

    private static bool deploying(StartedPipeline pipeline) => live(pipeline) && pipeline.Deploy is { Failed: false, Step: < 5 };

    // A deploy moves on by one server or one step: the test server comes up, then the rest one at a time (a single server
    // has no rest), the switch, the old servers shut down one at a time, and complete, the pipeline with it.
    private StartedPipeline nextDeployStep(StartedPipeline pipeline)
    {
        var deploy = pipeline.Deploy!;
        var servers = pipeline.Pipeline.Beanstalk!.Servers;
        var moved = deploy with { StepSince = _clock.GetUtcNow() };
        var next = deploy switch
        {
            { Step: 1, Healthy: < 1 } => deploy with { Healthy = 1 },
            { Step: 1 } => moved with { Step = servers == 1 ? 3 : 2 },
            { Step: 2 } when deploy.Healthy < servers => deploy with { Healthy = deploy.Healthy + 1 },
            { Step: 2 } => moved with { Step = 3 },
            { Step: 3 } => moved with { Step = 4, ShutDown = 0 },
            { Step: 4 } when deploy.ShutDown < servers => deploy with { ShutDown = deploy.ShutDown + 1 },
            _ => null,
        };
        return next is null ? succeed(pipeline) : pipeline with { Deploy = next };
    }

    // Every simulated deploy changed alike: their history, for the finish time.
    private void everyDeploy(Func<SimDeploy, SimDeploy> change)
    {
        for (var index = 0; index < _pipelines.Count; index++)
        {
            if (_pipelines[index].Deploy is { } deploy)
                _pipelines[index] = _pipelines[index] with { Deploy = change(deploy) };
        }
    }

    // A new ask while two wait, its first step: Morning Word asks to run Bash, and Wren asks to commit.
    private void twoWait()
    {
        var (morningWord, wren) = (Repos[2], Repos[3]);
        var needing = start(morningWord.Name, SessionSamples[2].Branch, SessionSamples[2].Prompt);
        goWorking(needing);
        ask(needing, LongCommand, LongCommandDescription);
        var committing = start(wren.Name, SessionSamples[3].Branch, SessionSamples[3].Prompt);
        goWorking(committing);
        question(committing, CommitQuestion);
    }

    // Its second step: a merge question on Morning Word, stacked behind the Needs you.
    private void newAskArrives()
    {
        var merging = start(Repos[2].Name, MorningWordSecond.Branch, MorningWordSecond.Prompt);
        goWorking(merging);
        question(merging, MergeQuestion);
    }

    /// <summary>The mode, and the catalog with what can apply right now.</summary>
    public TestStateView State()
    {
        lock (_lock)
        {
            var areas = Areas.Select(area => new SimulationAreaView(
                area.Id, area.Name,
                [.. _scenarios.Where(scenario => scenario.Area == area.Id).Select(scenario => new ScenarioView(scenario.Id, scenario.Label, scenario.About))],
                _catalog
                    .Where(simulation => simulation.Area == area.Id)
                    .GroupBy(simulation => simulation.Group)
                    .Select(group => new SimulationGroupView(group.Key, group.Select(view).ToList()))
                    .ToList())).ToList();
            var playing = _playing is { } scenario ? new PlayingView(scenario.Id, scenario.Label, _played, scenario.Steps.Count) : null;
            return new TestStateView(_mode.On, areas, playing);
        }
    }

    /// <summary>
    /// Turns test mode on or off. Turning it on reads the simulated sources first, so pages get them fresh; turning
    /// it off stops a playing scenario.
    /// </summary>
    public void SetMode(bool on)
    {
        lock (_lock)
        {
            if (on)
                read();
            else
                _playing = null;
            _mode.Set(on);
        }
    }

    /// <summary>
    /// Starts a scenario by id: the simulated board is cleared first, and a scenario already playing stops. Steps due
    /// at once play now; the rest play as the server's clock reaches them. Refused while test mode is off.
    /// </summary>
    public FireResult Play(string id)
    {
        lock (_lock)
        {
            var scenario = _scenarios.FirstOrDefault(candidate => candidate.Id == id);
            if (scenario is null)
                return FireResult.Unknown;
            if (!_mode.On)
                return FireResult.Off;
            clear();
            _playing = scenario;
            _playingSince = _clock.GetUtcNow();
            _played = 0;
            playDue();
            read();
            return FireResult.Fired;
        }
    }

    /// <summary>Stops the playing scenario, leaving the simulated board as it stands. Nothing playing is fine.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_playing is null)
                return;
            _playing = null;
            // Tells every open page, so each Test page reads that nothing is playing.
            if (_mode.On)
                read();
        }
    }

    /// <summary>Plays the steps of the playing scenario that the server's clock has reached.</summary>
    public void PlayDue()
    {
        lock (_lock)
        {
            if (_mode.On && playDue())
                read();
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

    /// <summary>Whether the Test page made this simulated session's glance can't-read (#74).</summary>
    public bool GlanceUnreadable(string sessionId)
    {
        lock (_lock)
            return _unreadableGlances.Contains(sessionId);
    }

    /// <summary>
    /// Clears the simulated board and sources to empty, as when test mode was first turned on, and stops a playing
    /// scenario.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _playing = null;
            clear();
            if (_mode.On)
                read();
        }
    }

    /// <summary>
    /// The simulated readers' turn: reports every simulated source's read, as the real readers do on their timers, so
    /// a simulated source stays fresh by the same clock a real one does. A playing scenario's due steps play first.
    /// </summary>
    public void Read()
    {
        lock (_lock)
        {
            if (!_mode.On)
                return;
            playDue();
            read();
        }
    }

    // Everything simulated back to empty. Called under the lock; the caller reads afterwards.
    private void clear()
    {
        _sessions.Clear();
        _unreadableGlances.Clear();
        _runs.Clear();
        _withWorkflows.Clear();
        _started = 0;
        _samplesUsed = 0;
        _runsStarted = 0;
        _workflowsUsed = 0;
        _pipelines.Clear();
        _pipelinesStarted = 0;
        _pipelinesUsed = 0;
        _beanstalkDenied = false;
        _folders.Clear();
        _folders.AddRange(mainClones());
        _fetchedAt.Clear();
        _mergedBranches.Clear();
        _worktreesAdded = 0;
        _toolsUsed = 0;
        _walk = null;
        _reading.Clear();
        _accountSlots.Clear();
        _brokenAccounts.Clear();
        _mode.SimulatedBoard.Clear();
        // The cleared board's process check reads its files again, so the timed sweeps don't make it degraded.
        _mode.SweepSimulated(LivenessReport.Off);
        _mode.SimulatedSources.Clear();
    }

    // Plays every step of the playing scenario that is due by the server's clock, and ends the scenario after its
    // last. Answers whether any step played. Called under the lock.
    private bool playDue()
    {
        var played = false;
        while (_playing is { } scenario)
        {
            if (_played == scenario.Steps.Count)
            {
                _playing = null;
                break;
            }
            var next = scenario.Steps[_played];
            if (_clock.GetUtcNow() - _playingSince < next.At)
                break;
            _played++;
            next.Play();
            played = true;
        }
        return played;
    }

    private void registerScenario(string id, string label, string about, params ScenarioStep[] steps) =>
        _scenarios.Add(new Scenario(id, label, about, OpsArea, steps));

    // A scenario step that fires catalog simulations in order, `seconds` after the scenario starts. One that can't
    // apply is skipped: the board may have been changed by hand since the scenario started.
    private ScenarioStep step(int seconds, params string[] ids) => new(TimeSpan.FromSeconds(seconds), () =>
    {
        foreach (var id in ids)
            fireIfItApplies(id);
    });

    private void fireIfItApplies(string id)
    {
        var simulation = _catalog.First(candidate => candidate.Id == id);
        if (simulation.CantApply() is null)
            simulation.Fire();
    }

    // Busy afternoon, loaded at once: a coordinator and two side sessions on one Lauren's Hope branch with CI running
    // and production waiting on approval, two more branches in play on each of two other repos, and one repo quiet.
    private void busyAfternoon()
    {
        var (site, inventory, morningWord) = (Repos[0], Repos[1], Repos[2]);
        var now = _clock.GetUtcNow();

        var coordinator = start(inventory.Name, SessionSamples[0].Branch, SessionSamples[0].Prompt);
        goWorking(coordinator);
        newTaskList(coordinator);
        taskList(coordinator, new { advance = true });
        taskList(coordinator, new { advance = true });
        apply(coordinator, "SubagentStart", hookEvent => hookEvent with { AgentId = "sim-agent" });
        var needing = start(inventory.Name, coordinator.Branch, SidePrompts[0]);
        goWorking(needing);
        needYou(needing);
        var reviewing = start(inventory.Name, coordinator.Branch, SidePrompts[1]);
        goWorking(reviewing);
        goYourTurn(reviewing);

        goWorking(start(site.Name, SessionSamples[1].Branch, SessionSamples[1].Prompt));
        var siteSecond = start(site.Name, SiteSecond.Branch, SiteSecond.Prompt);
        goWorking(siteSecond);
        goYourTurn(siteSecond);

        goWorking(start(morningWord.Name, SessionSamples[2].Branch, SessionSamples[2].Prompt));
        var morningWordSecond = start(morningWord.Name, MorningWordSecond.Branch, MorningWordSecond.Prompt);
        goWorking(morningWordSecond);
        goYourTurn(morningWordSecond);

        changeFolder(coordinator, folder => folder with { Uncommitted = UncommittedFiles });
        changeFolder(siteSecond, folder => folder with { Unpushed = UnpushedCommits, Ahead = UnpushedCommits });

        // CI running on the coordinator's branch, a failed end-to-end run on the site, and a pass on Morning Word.
        addRun(Ci, RunStatus.Running, inventory.Name, coordinator.Branch);
        _runs[^1] = _runs[^1] with { Job = 1, StartedAt = now - TimeSpan.FromSeconds(100) };
        addRun(Workflows[1], RunStatus.Failed, site.Name, SessionSamples[1].Branch);
        _runs[^1] = _runs[^1] with { Step = 2, StartedAt = now - TimeSpan.FromMinutes(9), FinishedAt = now - TimeSpan.FromMinutes(4) };
        addRun(Ci, RunStatus.Passed, morningWord.Name, SessionSamples[2].Branch);
        _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(24), FinishedAt = now - TimeSpan.FromMinutes(20) };

        // Staging deployed an hour ago, production holds for its approval, and Morning Word is deploying.
        runPipeline(inventory.Pipelines[0]);
        _pipelines[^1] = _pipelines[^1] with
        {
            Status = PipelineStatus.Succeeded, Stage = Stages.Count - 1, StartedAt = now - TimeSpan.FromMinutes(68), FinishedAt = now - TimeSpan.FromMinutes(60),
        };
        runPipeline(inventory.Pipelines[1]);
        _pipelines[^1] = onStage(_pipelines[^1], approvalOf(_pipelines[^1])) with { StartedAt = now - TimeSpan.FromMinutes(18), StageSince = now - TimeSpan.FromMinutes(12) };
        runPipeline(morningWord.Pipelines[0]);
        _pipelines[^1] = onStage(_pipelines[^1], 2) with { StartedAt = now - TimeSpan.FromMinutes(3), StageSince = now - TimeSpan.FromSeconds(50) };
    }

    // Quiet morning: nothing running anywhere, and runs that finished a while ago, for the Edge's "Last finished"
    // (#48, board 1). None finished in the last 10 minutes, so none gets a line of its own.
    private void quietMorning()
    {
        var now = _clock.GetUtcNow();
        (SimulatedWorkflow Workflow, RunStatus Status, SimulatedRepo Repo, string Branch, int MinutesAgo)[] finished =
        [
            (Ci, RunStatus.Passed, Repos[2], Repos[2].DeployBranches[0], 34),
            (Workflows[1], RunStatus.Passed, Repos[0], Repos[0].DeployBranches[0], 52),
            (Ci, RunStatus.Passed, Repos[1], Repos[1].DeployBranches[0], 75),
            (Ci, RunStatus.Passed, Repos[3], Repos[3].DeployBranches[0], 140),
        ];
        foreach (var (workflow, status, repo, branch, minutesAgo) in finished)
        {
            addRun(workflow, status, repo.Name, branch);
            _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(minutesAgo + 5), FinishedAt = now - TimeSpan.FromMinutes(minutesAgo) };
        }
    }

    // Edge: working (#48, board 2): four repos with sessions doing things, and runs one line each. Morning Word runs
    // three workflows at once (one queued, one passed two minutes ago); the site's end-to-end run is slow, at 18 min
    // against its usual 6.
    private void edgeWorking()
    {
        var (site, inventory, morningWord, wren) = (Repos[0], Repos[1], Repos[2], Repos[3]);
        var now = _clock.GetUtcNow();

        var testing = start(inventory.Name, SessionSamples[0].Branch, SessionSamples[0].Prompt);
        goWorking(testing);
        startTool(testing, "Bash", new { command = "dotnet test LaurensHope.Inventory.slnx", description = "Run the tests" }, TimeSpan.FromMinutes(3));
        var planning = start(inventory.Name, "issue-150", "Add the reorder button to the low-stock report");
        goWorking(planning);
        newTaskList(planning);
        taskList(planning, new { advance = true });
        apply(planning, "SubagentStart", hookEvent => hookEvent with { AgentId = "sim-agent" });
        // A tool ran and finished: between tools it reads Thinking.
        startTool(planning, "Grep", new { pattern = "LowStock" }, TimeSpan.Zero);
        apply(planning, "PostToolUse", hookEvent => hookEvent with { ToolName = "Grep", ToolInput = json(new { pattern = "LowStock" }) });

        var editing = start(site.Name, SessionSamples[1].Branch, SessionSamples[1].Prompt);
        goWorking(editing);
        startTool(editing, "Edit", new { file_path = $@"{worktreeOf(editing)}\Checkout\GiftCard.cs", old_string = "a", new_string = "b" }, TimeSpan.FromMinutes(1));

        var reading = start(morningWord.Name, SessionSamples[2].Branch, SessionSamples[2].Prompt);
        goWorking(reading);
        startTool(reading, "Read", new { file_path = $@"{worktreeOf(reading)}\src\ReadingPlan.ts" }, TimeSpan.FromSeconds(20));

        var building = start(wren.Name, SessionSamples[3].Branch, SessionSamples[3].Prompt);
        goWorking(building);
        startTool(building, "Bash", new { command = "npm run build --prefix web" }, TimeSpan.FromMinutes(2));

        addRun(Ci, RunStatus.Running, inventory.Name, testing.Branch);
        _runs[^1] = _runs[^1] with { Job = 1, StartedAt = now - TimeSpan.FromMinutes(2) };
        addRun(Workflows[1], RunStatus.Running, site.Name, editing.Branch);
        _runs[^1] = _runs[^1] with { Step = 2, StartedAt = now - TimeSpan.FromMinutes(18) };
        addRun(Ci, RunStatus.Running, morningWord.Name, reading.Branch);
        _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(1) };
        addRun(Workflows[1], RunStatus.Queued, morningWord.Name, reading.Branch);
        _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(1) };
        addRun(Workflows[2], RunStatus.Passed, morningWord.Name, reading.Branch);
        _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(9), FinishedAt = now - TimeSpan.FromMinutes(2) };

        runPipeline(site.Pipelines[0]);
        _pipelines[^1] = onStage(_pipelines[^1], 1) with { StartedAt = now - TimeSpan.FromMinutes(4), StageSince = now - TimeSpan.FromMinutes(2) };
    }

    // Edge: failed and waiting (#48, board 7): the site's end-to-end run failed after 4 minutes, and the inventory's
    // production deploy has waited 38 minutes on its approval. Each line opens its page; nothing approves.
    private void edgeFailedAndWaiting()
    {
        var (site, inventory) = (Repos[0], Repos[1]);
        var now = _clock.GetUtcNow();

        var fixing = start(site.Name, SessionSamples[1].Branch, SessionSamples[1].Prompt);
        goWorking(fixing);
        startTool(fixing, "Read", new { file_path = $@"{worktreeOf(fixing)}\Checkout\GiftCard.cs" }, TimeSpan.FromMinutes(1));
        var reporting = start(inventory.Name, SessionSamples[0].Branch, SessionSamples[0].Prompt);
        goWorking(reporting);
        startTool(reporting, "Edit", new { file_path = $@"{worktreeOf(reporting)}\Reports\LowStockReport.cs", old_string = "a", new_string = "b" }, TimeSpan.FromMinutes(2));

        addRun(Workflows[1], RunStatus.Failed, site.Name, fixing.Branch);
        _runs[^1] = _runs[^1] with { Step = 2, StartedAt = now - TimeSpan.FromMinutes(9), FinishedAt = now - TimeSpan.FromMinutes(5) };
        addRun(Ci, RunStatus.Running, inventory.Name, reporting.Branch);
        _runs[^1] = _runs[^1] with { StartedAt = now - TimeSpan.FromMinutes(2) };

        runPipeline(inventory.Pipelines[1]);
        _pipelines[^1] = onStage(_pipelines[^1], approvalOf(_pipelines[^1])) with { StartedAt = now - TimeSpan.FromMinutes(46), StageSince = now - TimeSpan.FromMinutes(38) };
    }

    // A tool starting on a session's own thread, `ago` before now: the hook's PreToolUse, which the Edge reads as what
    // the session is doing now.
    private void startTool(StartedSession session, string tool, object input, TimeSpan ago)
    {
        _mode.SimulatedBoard.Apply(
            new SessionEvent(session.Id, "PreToolUse", session.Repo, session.Branch, ToolName: tool, ToolInput: json(input), Cwd: worktreeOf(session)),
            _clock.GetUtcNow() - ago);
    }

    // The tools "A session runs a tool" goes round, as Edge boards show them.
    private static readonly IReadOnlyList<(string Tool, Func<StartedSession, object> Input)> ToolSamples =
    [
        ("Bash", _ => new { command = "dotnet test", description = "Run the tests" }),
        ("Edit", session => new { file_path = $@"{worktreeOf(session)}\Reports\LowStockReport.cs", old_string = "a", new_string = "b" }),
        ("Read", session => new { file_path = $@"{worktreeOf(session)}\Checkout\GiftCard.cs" }),
        ("Grep", _ => new { pattern = "LowStock" }),
    ];
    private int _toolsUsed;

    // The simulated walk (#49): on Wren's repo, for this issue, one phase. Null until one starts.
    private const string WalkPhase = "Edge layout";
    private const int WalkIssue = 49;
    private const int ShotsInRound = 12;
    private const int ShotsPerPress = 4;
    private static readonly WalkCounts NoCounts = new(0, 0, 0, 0);
    private static readonly WalkCounts FirstReview = new(9, 1, 1, 1);
    private static readonly WalkCounts CleanReview = new(ShotsInRound, 0, 0, 0);
    private static readonly IReadOnlyList<string> WalkDecisions = ["The empty Edge: keep the check mark, or show the last finished run only?"];
    private WalkView? _walk;

    // A walk's repo: Wren's own, which never deploys.
    private static string WalkRepo => Repos[3].Name;

    // Taking shots: more of this round's, the next round's after Code has fixed, or a new walk.
    private void takeShots()
    {
        var round = _walk switch
        {
            null or { Stage: WalkStage.SignedOff } => 1,
            { Stage: WalkStage.Fixing } fixing => fixing.Round + 1,
            var walking => walking.Round,
        };
        var done = _walk is { Stage: WalkStage.Walking } taking ? Math.Min(taking.Shots.Done + ShotsPerPress, ShotsInRound) : ShotsPerPress;
        applyWalk(new WalkView(WalkIssue, WalkPhase, round, WalkStage.Walking, NoCounts, [], new WalkShots(done, ShotsInRound), default));
    }

    // Sends the walk as Workbench would, through the board call its events reach, at the server's clock: never at the same
    // moment as the walk's last event, which the board would take for one already seen.
    private void applyWalk(WalkView walk)
    {
        var now = _clock.GetUtcNow();
        var at = _walk is { } last && now <= last.At ? last.At.AddTicks(1) : now;
        _walk = walk with { At = at };
        _mode.SimulatedBoard.ApplyWalk(new WalkEvent(WalkRepo, _walk));
    }

    private void registerWalk(string id, string label, string unavailable, Func<WalkView, bool> applies, Func<WalkView, WalkView> change) =>
        register(id, label, OpsArea, WalksGroup, () => _walk is { } walk && applies(walk) ? null : unavailable, () => applyWalk(change(_walk!)));

    // Bad day's first step: a session Working on each of three repos, with CI running and a deploy under way on
    // Morning Word, whose accounts stay live through what follows.
    private void badDayStarts()
    {
        foreach (var _ in Enumerable.Range(0, 3))
        {
            startSession();
            goWorking(_sessions[^1]);
        }
        addRun(Ci, RunStatus.Running, _sessions[^1].Repo, _sessions[^1].Branch);
        runPipeline(Repos.First(repo => repo.Name == _sessions[^1].Repo).Pipelines[0]);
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

    private void goWorking(StartedSession session) =>
        apply(session, "UserPromptSubmit", hookEvent => hookEvent with { Prompt = session.Prompt });

    private void goYourTurn(StartedSession session) => apply(session, "Stop", hookEvent => hookEvent with
    {
        LastAssistantMessage = "That’s built and the tests pass. Have a look, and say the word when you want it committed.",
    });

    // The hook's PermissionRequest only, as when it is answered in the terminal: the row goes Needs you, and no Ask is held.
    private void needYou(StartedSession session) =>
        apply(session, "PermissionRequest", hookEvent => hookEvent with { ToolName = "Bash", ToolInput = json(new { command = LongCommand }) });

    // A PermissionRequest held as an Ask through the entry point the asks endpoint uses. Nobody waits on its decision:
    // answering it from Ops is what there is to see. With no page open it isn't held, as for a real one.
    private void ask(StartedSession session, string command, string description) => askTool(session, "Bash", json(new { command, description }));

    private void askTool(StartedSession session, string tool, JsonElement input)
    {
        var hookEvent = new SessionEvent(session.Id, "PermissionRequest", session.Repo, session.Branch, Cwd: worktreeOf(session))
        {
            ToolName = tool,
            ToolInput = input,
        };
        _mode.SimulatedBoard.OpenAsk(hookEvent);
    }

    // Two questions, as Claude asks them: a long first one, so a card folds it, then one more.
    private static readonly object UserQuestionSample = new
    {
        questions = new object[]
        {
            new
            {
                question = "The low-stock report can go on the dashboard as its own panel, or as a column on the inventory table that is already there. Which should it be?",
                header = "Report placement",
                multiSelect = false,
                options = new object[]
                {
                    new { label = "Own panel", description = "A new panel above the table" },
                    new { label = "Table column", description = "A column on the existing table" },
                    new { label = "Both", description = "The panel, and the column too" },
                },
            },
            new
            {
                question = "Should it email the buyer when stock runs low?",
                header = "Email",
                multiSelect = false,
                options = new object[] { new { label = "Yes" }, new { label = "No" } },
            },
        },
    };

    // A Working session's turn ends on a question: a Stop through the entry point the asks endpoint uses, held as a
    // question Ask with the buttons its words give. Nobody waits on its answer; with no page open it isn't held.
    private void registerQuestion(string id, string label, string message) =>
        registerSession(id, label, NoneWorking, working, session => question(session, message));

    private void question(StartedSession session, string message) => _mode.SimulatedBoard.OpenQuestion(
        new SessionEvent(session.Id, "Stop", session.Repo, session.Branch, LastAssistantMessage: message, Cwd: worktreeOf(session), StopHookActive: false));

    // The newest open question on the simulated board, and the simulated session asking it; null when none is.
    private (StartedSession Session, string AskId)? openQuestion()
    {
        var question = _mode.SimulatedBoard.Current().Repos.SelectMany(row => row.Asks)
            .Where(ask => ask is { Kind: AskKind.Question, State: AskState.Open })
            .OrderBy(ask => ask.OpenedAt)
            .LastOrDefault(ask => _sessions.Any(session => session.Id == ask.SessionId));
        return question is null ? null : (_sessions.First(session => session.Id == question.SessionId), question.Id);
    }

    private void newTaskList(StartedSession session) =>
        taskList(session, new { items = TaskSample.Select((content, index) => new { content, status = index == 0 ? TaskLists.InProgress : TaskLists.Pending }) });

    private StartedSession start(string repo, string branch, string prompt)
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
        return session;
    }

    // Changes the folder a session works in.
    private void changeFolder(StartedSession session, Func<StartedFolder, StartedFolder> change)
    {
        var index = _folders.FindIndex(folder => folder.Path == worktreeOf(session));
        _folders[index] = change(_folders[index]);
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
        addRun(workflow, status, repo, branch);
    }

    // A new run on a repo's branch, on its first job's first step; one added already finished ends now.
    private void addRun(SimulatedWorkflow workflow, RunStatus status, string repo, string branch)
    {
        var now = _clock.GetUtcNow();
        _runsStarted++;
        _withWorkflows.Add(repo);
        _runs.Add(new StartedRun(1000 + _runsStarted, repo, branch, workflow, status, 0, 0, now, status is RunStatus.Failed or RunStatus.Passed ? now : null));
    }

    // A simulated repo deploys when a pipeline is bound to it or it has workflows, as the real reader has it: here,
    // once any run of it has been simulated.
    private bool deploys(SimulatedRepo repo) => repo.Pipelines.Count > 0 || _withWorkflows.Contains(repo.Name);

    // The newest queued or running run on a repo's branch, or null.
    private StartedRun? liveRun(string repo, string branch) => _runs.LastOrDefault(run => live(run) && run.Repo == repo && run.Branch == branch);

    private void pass(StartedRun run)
    {
        _runs[_runs.IndexOf(run)] = run with { Status = RunStatus.Passed, FinishedAt = _clock.GetUtcNow() };
        forgetOlderRuns();
    }

    // The next step along its path for the newest branch on this PC, or null when it has none left (or there is no
    // such branch). In order: its work is committed and pushed, and its own CI run starts; that run passes; then for
    // each of its repo's deploy branches in turn, it is merged there and pushed, which starts what runs there (the
    // bound pipeline, else a CI run), and that finishes, a pipeline with an approval holding on it first. A repo
    // that never deploys ends at pushed. Whatever is found already running on the way is moved along, not restarted.
    private Action? nextPathStep()
    {
        var index = _folders.FindLastIndex(worktreeHere);
        if (index < 0)
            return null;
        var folder = _folders[index];
        var repo = Repos.First(candidate => candidate.Name == folder.Repo);

        if (folder.Uncommitted > 0 || folder.Unpushed > 0 || (folder.Reached == 0 && folder.Ahead == 0))
        {
            return () =>
            {
                _folders[index] = folder with { Uncommitted = 0, Unpushed = 0, Reached = 0, Ahead = folder.Ahead > 0 ? folder.Ahead : CommitsAhead };
                if (deploys(repo) && liveRun(repo.Name, folder.Branch) is null)
                    addRun(Ci, RunStatus.Running, repo.Name, folder.Branch);
            };
        }
        if (!deploys(repo))
            return null;
        if (liveRun(repo.Name, folder.Branch) is { } own)
            return () => pass(own);

        if (folder.Reached > 0)
        {
            var reached = repo.DeployBranches[folder.Reached - 1];
            var deploying = _pipelines.FindLastIndex(run => live(run) && run.Pipeline.Branch == reached && repo.Pipelines.Contains(run.Pipeline));
            if (deploying >= 0)
            {
                var run = _pipelines[deploying];
                return () => _pipelines[deploying] = run.Status == PipelineStatus.Running && approvalOf(run) > run.Stage
                    ? onStage(run, approvalOf(run))
                    : run with { Status = PipelineStatus.Succeeded, FinishedAt = _clock.GetUtcNow() };
            }
            if (liveRun(repo.Name, reached) is { } building)
                return () => pass(building);
        }
        if (folder.Reached == repo.DeployBranches.Count)
            return null;

        return () =>
        {
            var target = repo.DeployBranches[folder.Reached];
            // Merged into the first deploy branch, it is level with what ahead is counted against.
            _folders[index] = folder with { Reached = folder.Reached + 1, Ahead = 0 };
            if (repo.Pipelines.FirstOrDefault(bound => bound.Branch == target) is { } pipeline)
            {
                if (!_pipelines.Any(run => run.Pipeline == pipeline && live(run)))
                    runPipeline(pipeline);
            }
            else if (liveRun(repo.Name, target) is null)
                addRun(Ci, RunStatus.Running, repo.Name, target);
        };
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

    // How many passing runs a simulated workflow's usual time comes from: a full history, as the real reader reads.
    private const int UsualRuns = 10;

    // The region the simulated AWS account reads in, for the pipelines' console pages.
    private const string Region = "us-west-2";

    // One run as the real reader reports it: no job or step while queued, a usual time only while running, and how
    // long it ran once failed. GitHub gives no failure message, so neither does this.
    private static ActionsRun shown(StartedRun run)
    {
        if (run.Status == RunStatus.Queued)
            return new ActionsRun(run.Id, run.Workflow.File, run.Branch, "queued", null, null, run.StartedAt, null, null, null, ActionsRun.PageOf(run.Repo, run.Id), 0);
        var job = run.Workflow.Jobs[run.Job];
        var step = new ActionsStep(job.Steps[run.Step], run.Step + 1, job.Steps.Count);
        return run.Status == RunStatus.Running
            ? new ActionsRun(
                run.Id, run.Workflow.File, run.Branch, "running", job.Name, step, run.StartedAt, run.Workflow.UsualSeconds, null, null, ActionsRun.PageOf(run.Repo, run.Id), UsualRuns)
            : new ActionsRun(
                run.Id, run.Workflow.File, run.Branch, "failed", job.Name, step, run.StartedAt, null, (int)Math.Max(0, (run.FinishedAt!.Value - run.StartedAt).TotalSeconds), null,
                ActionsRun.PageOf(run.Repo, run.Id), 0);
    }

    // A made-up commit for a run, the same each time it is read.
    private static string headSha(StartedRun run) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(BitConverter.GetBytes(run.Id)));

    private static bool live(StartedPipeline pipeline) => pipeline.Status is PipelineStatus.Running or PipelineStatus.Waiting;

    private static IReadOnlyList<SimulatedStage> stagesOf(StartedPipeline pipeline) => pipeline.Pipeline.Approval ? StagesWithApproval : Stages;

    // The index of the pipeline's approval stage, or -1 when it has none.
    private static int approvalOf(StartedPipeline pipeline) => stagesOf(pipeline).ToList().IndexOf(Approve);

    // The pipeline on another of its stages, from now: an approval stage holds it waiting, as AWS does. Reaching its
    // Deploy stage starts its Beanstalk deploy, if it has one.
    private StartedPipeline onStage(StartedPipeline pipeline, int stage)
    {
        var now = _clock.GetUtcNow();
        var deploys = pipeline.Pipeline.Beanstalk is not null && stage == stagesOf(pipeline).Count - 1;
        return pipeline with
        {
            Stage = stage,
            Status = stagesOf(pipeline)[stage].Kind == StageKind.Approval ? PipelineStatus.Waiting : PipelineStatus.Running,
            StageSince = now,
            Deploy = deploys ? pipeline.Deploy ?? new SimDeploy(1, 0, 0, StartedAt: now, StepSince: now) : pipeline.Deploy,
        };
    }

    // Each step's typical length in minutes, as a five-step deploy counts them (production's, 2026-12-10), and a single
    // server's (staging's, 2026-12-11), which has no step 2: the simulated finish time comes from them.
    private static readonly double[] StepMinutes = [19, 17, 2, 8];
    private static readonly double[] SingleStepMinutes = [25, 0, 2, 2];
    private static readonly string[] StepNames = ["Test server", "Remaining servers", "Switching over", "Live and cleaning up", "Complete"];
    private static readonly string[] SingleStepNames = ["New server", "Switching over", "Live and cleaning up", "Complete"];

    // Beanstalk's own words when the admin deploy failed on its test server, 2026-11-24.
    private const string DeployError = "[Instance: i-07eb6135f243f75e5] Command failed on instance. An unexpected error has occurred [ErrorCode: 0000000001].";

    // A simulated deploy as the real reader reports it; none while Beanstalk is denied, as a denied read drops it.
    private BeanstalkDeployView? deployView(StartedPipeline run, DateTimeOffset now)
    {
        if (_beanstalkDenied || run.Pipeline.Beanstalk is not { } environment || run.Deploy is not { } deploy)
            return null;
        var single = environment.Servers == 1;
        var step = single && deploy.Step > 1 ? deploy.Step - 1 : deploy.Step;
        DateTimeOffset? finishAt = null;
        if (!deploy.Failed && deploy.Step < 5 && !deploy.NoHistory)
        {
            var minutes = single ? SingleStepMinutes : StepMinutes;
            var left = Math.Max(0, minutes[deploy.Step - 1] - (now - deploy.StepSince).TotalMinutes) + minutes.Skip(deploy.Step).Sum();
            finishAt = now + TimeSpan.FromMinutes(left);
        }
        return new BeanstalkDeployView(
            environment.Environment, step, (single ? SingleStepNames : StepNames)[step - 1], single ? 4 : 5,
            deploy.Healthy, environment.Servers, deploy.Step >= 4 ? deploy.ShutDown : null, finishAt,
            deploy.Failed, deploy.Failed ? DeployError : null, deploy.StartedAt, deploy.FinishedAt);
    }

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

    // A new run of the next pipeline.
    private void startPipeline()
    {
        var index = nextPipeline()!.Value;
        _pipelinesUsed = index + 1;
        runPipeline(BoundPipelines[index]);
    }

    // A new run of a pipeline, on its first stage. AWS shows only a pipeline's latest run: an earlier one is never
    // read again.
    private void runPipeline(SimulatedPipeline pipeline)
    {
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
    private PipelineRunView shown(StartedPipeline run, DateTimeOffset now)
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
            run.StartedAt, run.FinishedAt, succeeded ? null : run.Stage + 1, stages, failed ? stages[run.Stage].Name : null, run.Error, run.LogLines,
            PipelineRunView.PageOf(run.Pipeline.Name, Region), deployView(run, now));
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
        [.. _folders.Where(folder => folder.Repo == repo.Name).Select(folder => shown(folder, repo))], repo.DeployBranches, deploys(repo));

    // One folder as the real reader reports it: a folder that is gone has no branch and no counts, and isn't a failure.
    // A main clone level with its deploy branch has its commits on every deploy branch; a work branch's are on the
    // deploy branches it has reached along its path.
    private static LocalGitFolder shown(StartedFolder folder, SimulatedRepo repo) => folder.Gone
        ? new LocalGitFolder(folder.Path, "", IsMain: false, Missing: true, 0, 0, null, null, Gone: true)
        : new LocalGitFolder(
            folder.Path, folder.Branch, folder.IsMain, Missing: false, folder.Uncommitted, folder.Unpushed, folder.Ahead, folder.Behind,
            folder.IsMain ? (folder.Ahead == 0 ? repo.DeployBranches : []) : [.. repo.DeployBranches.Take(folder.Reached)]);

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
    /// <param name="Reached">How many of the repo's deploy branches, in order, a work branch's commits are on.</param>
    private sealed record StartedFolder(
        string Repo, string Path, string Branch, bool IsMain, bool Gone = false, int Uncommitted = 0, int Unpushed = 0, int Ahead = 0, int Behind = 0,
        int Reached = 0);

    /// <summary>One registered scenario.</summary>
    /// <param name="Id">What the page sends to start it.</param>
    /// <param name="Label">The words on its button.</param>
    /// <param name="About">What it shows, in a line.</param>
    /// <param name="Area">The area it belongs to.</param>
    /// <param name="Steps">Its steps, in the order they play.</param>
    private sealed record Scenario(string Id, string Label, string About, string Area, IReadOnlyList<ScenarioStep> Steps);

    /// <summary>One step of a scenario.</summary>
    /// <param name="At">How long after the scenario starts it plays, by the server's clock.</param>
    /// <param name="Play">Applies it to the simulated set.</param>
    private sealed record ScenarioStep(TimeSpan At, Action Play);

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
    /// <param name="Deploy">Its Beanstalk deploy, from when its Deploy stage started; null before, or with no Beanstalk.</param>
    private sealed record StartedPipeline(
        int Number, SimulatedPipeline Pipeline, PipelineStatus Status, int Stage, DateTimeOffset StartedAt, DateTimeOffset StageSince,
        DateTimeOffset? FinishedAt, string? Error, IReadOnlyList<string>? LogLines, SimDeploy? Deploy = null);

    /// <summary>A simulated Beanstalk deploy (#62).</summary>
    /// <param name="Step">Its step as a five-step deploy counts them, 1 to 5; a single server skips 2.</param>
    /// <param name="Healthy">New servers up.</param>
    /// <param name="ShutDown">Old servers shut down, from step 4.</param>
    /// <param name="NoHistory">True when its environment has too few past deploys for a finish time.</param>
    /// <param name="Failed">True when it failed, at <paramref name="Step"/>.</param>
    /// <param name="StartedAt">When the update started.</param>
    /// <param name="StepSince">When it reached its step.</param>
    /// <param name="FinishedAt">When it completed or failed.</param>
    private sealed record SimDeploy(
        int Step, int Healthy, int ShutDown, bool NoHistory = false, bool Failed = false,
        DateTimeOffset StartedAt = default, DateTimeOffset StepSince = default, DateTimeOffset? FinishedAt = null);
}

/// <summary>
/// The simulated sources' reader: while test mode is on, reports their reads every
/// <see cref="OpsOptions.SourceCheckInterval"/>, well inside every source's own interval, so they stay fresh. It is
/// also what plays a scenario: at least once a second it plays the steps the server's clock has reached.
/// </summary>
public sealed class SimulatedReader(Simulator simulator, OpsOptions options) : BackgroundService
{
    // A scenario's step plays within this long of its time.
    private static readonly TimeSpan ScenarioTick = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tick = options.SourceCheckInterval < ScenarioTick ? options.SourceCheckInterval : ScenarioTick;
        var ticksPerRead = Math.Max(1, (int)Math.Round(options.SourceCheckInterval / tick));
        using var timer = new PeriodicTimer(tick);
        try
        {
            for (var ticks = 1; await timer.WaitForNextTickAsync(stoppingToken); ticks++)
            {
                if (ticks % ticksPerRead == 0)
                    simulator.Read();
                else
                    simulator.PlayDue();
            }
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }
}
