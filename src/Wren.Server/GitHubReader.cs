using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Wren.Server;

/// <summary>A run's current step, or the step it failed at.</summary>
/// <param name="Name">The step's name.</param>
/// <param name="Number">Its number in its job.</param>
/// <param name="Total">How many steps its job has.</param>
public sealed record ActionsStep(string Name, int Number, int Total);

/// <summary>One GitHub Actions run Ops shows: queued, running, or the latest finished one on a branch that matters, failed.</summary>
/// <param name="Id">GitHub's run id.</param>
/// <param name="Workflow">Its workflow file, "ci.yml".</param>
/// <param name="Branch">The branch it runs on.</param>
/// <param name="Status">queued, running or failed.</param>
/// <param name="Job">The job it is on, or failed in; null before one starts.</param>
/// <param name="Step">The step it is on, or failed at; null when GitHub doesn't say.</param>
/// <param name="StartedAt">When it started, or was queued.</param>
/// <param name="UsualSeconds">How long its workflow usually takes: the median of its last 10 passing runs; null with none.</param>
/// <param name="RanSeconds">How long a failed run ran.</param>
/// <param name="Failure">The failure's message, when GitHub gives one; null otherwise.</param>
/// <param name="Url">The run's own page on GitHub.</param>
/// <param name="UsualRuns">How many passing runs <paramref name="UsualSeconds"/> came from; 0 with none.</param>
public sealed record ActionsRun(
    long Id, string Workflow, string Branch, string Status, string? Job, ActionsStep? Step, DateTimeOffset StartedAt, int? UsualSeconds, int? RanSeconds, string? Failure,
    string Url, int UsualRuns)
{
    /// <summary>A run's own page on GitHub.</summary>
    public static string PageOf(string repo, long id) => $"https://github.com/{repo}/actions/runs/{id}";
}

/// <summary>The latest finished run of a workflow on a branch that matters.</summary>
/// <param name="Workflow">Its workflow file.</param>
/// <param name="Branch">Its branch.</param>
/// <param name="Passed">It passed; false for a failure.</param>
/// <param name="At">When it finished.</param>
/// <param name="HeadSha">The commit it ran on.</param>
public sealed record FinishedRun(string Workflow, string Branch, bool Passed, DateTimeOffset At, string HeadSha);

/// <summary>The latest finished runs that passed, summed up in one line.</summary>
/// <param name="Count">How many.</param>
/// <param name="Branches">Their branches.</param>
public sealed record ActionsPassed(int Count, IReadOnlyList<string> Branches);

/// <summary>A watched repo's GitHub Actions, as the GitHub source last read them.</summary>
/// <param name="Repo">owner/name.</param>
/// <param name="AccountId">The GitHub account it is read with.</param>
/// <param name="Status">ok, or broken when its account or the repo can't be read.</param>
/// <param name="Since">When it went broken; null otherwise.</param>
/// <param name="Problem">Why it is broken, in a few words; null otherwise.</param>
/// <param name="Runs">Every queued or running run, then the latest failed ones on branches that matter.</param>
/// <param name="Passed">The latest finished runs that passed on branches that matter; null for none.</param>
/// <param name="Finished">The latest finished run of each workflow on each branch that matters.</param>
public sealed record ActionsRepo(
    string Repo, string AccountId, string Status, DateTimeOffset? Since, string? Problem, IReadOnlyList<ActionsRun> Runs, ActionsPassed? Passed, IReadOnlyList<FinishedRun> Finished);

/// <summary>One GitHub account as the GitHub source last read with it.</summary>
/// <param name="Status">Fresh, stale or broken.</param>
/// <param name="Since">When it entered that state.</param>
/// <param name="ReadAt">Its last good read.</param>
/// <param name="Problem">Why it is broken; null otherwise.</param>
public sealed record AccountRead(SourceState Status, DateTimeOffset Since, DateTimeOffset? ReadAt, string? Problem);

/// <summary>What the GitHub source read: each watched repo's runs, and each account's state.</summary>
/// <param name="Repos">By owner/name.</param>
/// <param name="Accounts">By account id.</param>
public sealed record GitHubSource(IReadOnlyDictionary<string, ActionsRepo> Repos, IReadOnlyDictionary<string, AccountRead> Accounts)
{
    /// <summary>Nothing read yet.</summary>
    public static GitHubSource Empty { get; } = new(new Dictionary<string, ActionsRepo>(), new Dictionary<string, AccountRead>());
}

/// <summary>
/// Reads every watched repo's GitHub Actions every <see cref="OpsOptions.GitHubInterval"/>, with its account's token,
/// and reports to <see cref="OpsSources"/>. Every read is conditional (an unchanged answer is a 304, which GitHub
/// doesn't count), and an account whose remaining rate runs low isn't read again until its count starts over.
/// A turned-away token marks only its own repos broken, and its health in Settings.
/// </summary>
public sealed class GitHubReader(
    RepoStore repos, AccountStore accounts, IGitHubCredentials credentials, SessionBoard board, OpsSources sources, TimeProvider clock, OpsOptions options,
    ILogger<GitHubReader> logger) : BackgroundService
{
    /// <summary>How many recent runs are listed per repo, newest first.</summary>
    public const int RunsPerRead = 50;

    /// <summary>The share of its hourly limit a token keeps in hand: below this, Wren waits for the count to start over.</summary>
    public const double LowRateShare = 0.1;

    /// <summary>How long a workflow's usual time is kept before it is read again.</summary>
    public static readonly TimeSpan UsualKeptFor = TimeSpan.FromHours(1);

    /// <summary>How long an account waits after GitHub says it sent too many requests at once.</summary>
    public static readonly TimeSpan SecondaryLimitWait = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };

    private readonly ConcurrentDictionary<string, RepoCache> _caches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SourceSlot<bool>> _accountSlots = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _waitUntil = new();
    private readonly ConcurrentDictionary<string, ActionsRepo> _repos = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _brokenSince = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many of GitHub's answers are kept for the next conditional read, across every watched repo.</summary>
    public int KeptAnswers => _caches.Values.Sum(cache => cache.Count);

    /// <summary>
    /// What is kept of one repo between reads. Only its account's read touches it, one read at a time; the lock is
    /// for counting from outside.
    /// </summary>
    private sealed class RepoCache
    {
        private readonly Dictionary<string, (string? ETag, string Body)> _answers = [];
        private readonly HashSet<string> _asked = [];

        /// <summary>The job and step each failed attempt failed at, by run id and attempt.</summary>
        public Dictionary<(long Id, int Attempt), (string? Job, ActionsStep? Step)> FailedSteps { get; } = [];

        /// <summary>Each workflow's usual time, and when it was read.</summary>
        public Dictionary<long, (int? Seconds, int Runs, DateTimeOffset At)> Usual { get; } = [];

        /// <summary>How many answers are kept.</summary>
        public int Count
        {
            get
            {
                lock (_answers)
                    return _answers.Count;
            }
        }

        /// <summary>A read starts: nothing asked for yet.</summary>
        public void Start() => _asked.Clear();

        /// <summary>The last answer to a request, and marks it as still wanted by this read.</summary>
        public (string? ETag, string? Body) Last(string key)
        {
            _asked.Add(key);
            return _answers.TryGetValue(key, out var last) ? last : default;
        }

        /// <summary>Keeps a new answer.</summary>
        public void Keep(string key, string? etag, string body)
        {
            lock (_answers)
                _answers[key] = (etag, body);
        }

        /// <summary>
        /// A read finished: answers it didn't want (a run that ended, another account's) and failed attempts that no
        /// longer show are dropped, so neither grows for as long as Wren runs.
        /// </summary>
        public void Trim(IReadOnlySet<(long Id, int Attempt)> failedNow)
        {
            lock (_answers)
            {
                foreach (var key in _answers.Keys.Where(key => !_asked.Contains(key)).ToList())
                    _answers.Remove(key);
            }
            foreach (var key in FailedSteps.Keys.Where(key => !failedNow.Contains(key)).ToList())
                FailedSteps.Remove(key);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.GitHubInterval);
        try
        {
            do
                await ReadOnceAsync(stoppingToken);
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }

    /// <summary>Reads every watched repo once, account by account, and reports the result.</summary>
    public async Task ReadOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var watched = repos.All();
            var groups = watched.GroupBy(repo => repo.GitHubAccountId).ToList();
            var results = await Task.WhenAll(groups.Select(group => readAccountAsync(group.Key, [.. group], cancellationToken)));

            // Repos no longer watched leave.
            foreach (var gone in _repos.Keys.Where(name => !watched.Any(repo => same(repo.FullName, name))).ToList())
                _repos.TryRemove(gone, out _);
            foreach (var gone in _caches.Keys.Where(name => !watched.Any(repo => same(repo.FullName, name))).ToList())
                _caches.TryRemove(gone, out _);
            foreach (var gone in _brokenSince.Keys.Where(name => !watched.Any(repo => same(repo.FullName, name))).ToList())
                _brokenSince.TryRemove(gone, out _);

            var now = clock.GetUtcNow();
            var accountViews = new Dictionary<string, AccountRead>();
            foreach (var group in groups)
            {
                if (!_accountSlots.TryGetValue(group.Key, out var slot))
                    continue;
                lock (slot)
                {
                    if (slot.View(now) is { } view)
                        accountViews[group.Key] = new AccountRead(view.Status, view.Since, view.ReadAt, view.Problem);
                }
            }
            var data = new GitHubSource(new Dictionary<string, ActionsRepo>(_repos, StringComparer.OrdinalIgnoreCase), accountViews);

            if (groups.Count == 0)
                sources.GitHubNotConnected();
            else if (results.Contains(AccountResult.Read))
                sources.GitHubRead(data);
            else if (results.All(result => result == AccountResult.Broken))
                sources.GitHubBroken(groups.Count == 1 ? "Its GitHub account can’t be read" : "No GitHub account can be read", data);
            else
                sources.GitHubFailed(data);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "GitHub: the read failed");
            sources.GitHubFailed(null);
        }
    }

    private enum AccountResult
    {
        Read,
        Failed,
        Broken,
    }

    private async Task<AccountResult> readAccountAsync(string accountId, IReadOnlyList<StoredRepo> watched, CancellationToken cancellationToken)
    {
        var slot = _accountSlots.GetOrAdd(accountId, _ => new SourceSlot<bool>(false, OpsOptions.StaleAfter(options.GitHubInterval)));
        var now = clock.GetUtcNow();
        if (_waitUntil.TryGetValue(accountId, out var until) && until > now)
        {
            // Its count runs low: no request until it starts over. What shows is the last read.
            lock (slot)
                slot.Failed(now);
            return AccountResult.Failed;
        }

        var client = credentials.ClientFor(accountId);
        if (client is null)
            return brokenAccount(accountId, slot, watched, "Its token can’t be read on this PC", kind: null);

        var relevant = relevantBranches(watched);
        try
        {
            foreach (var repo in watched)
            {
                try
                {
                    var read = await readRepoAsync(client, accountId, repo, relevant[repo.FullName], cancellationToken);
                    _brokenSince.TryRemove(repo.FullName, out _);
                    _repos[repo.FullName] = read;
                }
                catch (GitHubStatusException exception) when (exception.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound && !lowRate(client) && !rateLimited(exception))
                {
                    // This repo only: the token no longer sees it, or may not read its Actions.
                    _repos[repo.FullName] = brokenRepo(repo, accountId, "Its Actions can’t be read with this token");
                }
            }
        }
        catch (GitHubStatusException exception) when (exception.Status == HttpStatusCode.Unauthorized)
        {
            var stored = accounts.Find(accountId)?.GitHub;
            var expired = exception.GitHubMessage?.Contains("expired", StringComparison.OrdinalIgnoreCase) == true || stored?.ExpiresAt <= now;
            return brokenAccount(accountId, slot, watched, expired ? "Its token expired" : "Its token isn’t accepted", expired ? "expired" : "badToken");
        }
        catch (Exception exception) when (exception is GitHubStatusException or HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // No answer, or not GitHub's: waiting may fix it, and two read intervals of it make the account stale.
            logger.LogInformation("GitHub: couldn't read with account {AccountId}: {Message}", accountId, exception.Message);
            lock (slot)
                slot.Failed(now);
            backOffIfLow(accountId, client, now);
            // Too many requests at once (GitHub's secondary limit) says nothing about the count left: wait a minute.
            if (exception is GitHubStatusException status && rateLimited(status) && !(_waitUntil.TryGetValue(accountId, out var waiting) && waiting > now))
                _waitUntil[accountId] = now + SecondaryLimitWait;
            return AccountResult.Failed;
        }

        lock (slot)
            slot.Good(clock.GetUtcNow(), true);
        backOffIfLow(accountId, client, now);
        clearHealth(accountId);
        return AccountResult.Read;
    }

    private bool lowRate(GitHubClient client) => client.RateRemaining is { } left && left <= 0;

    // GitHub's secondary limit answers 403 or 429 with requests still left; only its message says it is a limit.
    private static bool rateLimited(GitHubStatusException exception) =>
        exception.Status == HttpStatusCode.TooManyRequests || exception.GitHubMessage?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true;

    // Below a tenth of its limit, the account waits until its count starts over (at most an hour).
    private void backOffIfLow(string accountId, GitHubClient client, DateTimeOffset now)
    {
        if (client.RateRemaining is not { } left)
            return;
        var limit = client.RateLimit ?? 5000;
        if (left < limit * LowRateShare)
        {
            var until = client.RateResetAt is { } reset && reset > now ? reset : now + TimeSpan.FromMinutes(5);
            _waitUntil[accountId] = until <= now + TimeSpan.FromHours(1) ? until : now + TimeSpan.FromHours(1);
            logger.LogWarning("GitHub: account {AccountId} has {Left} of {Limit} requests left; waiting until {Until}", accountId, left, limit, _waitUntil[accountId]);
        }
        else
            _waitUntil.TryRemove(accountId, out _);
    }

    private AccountResult brokenAccount(string accountId, SourceSlot<bool> slot, IReadOnlyList<StoredRepo> watched, string problem, string? kind)
    {
        var now = clock.GetUtcNow();
        lock (slot)
            slot.Broken(now, problem);
        foreach (var repo in watched)
            _repos[repo.FullName] = brokenRepo(repo, accountId, problem);
        if (kind is not null)
        {
            // Settings shows the account's health from this, as if its own check had failed.
            accounts.Update(accountId, current => current.Failure?.Kind == kind ? current : current with { CheckedAt = now, Failure = new AccountFailure(kind, now) });
        }
        return AccountResult.Broken;
    }

    // A good read proves a turned-away or unreachable token works again.
    private void clearHealth(string accountId)
    {
        if (accounts.Find(accountId)?.Failure is not { Kind: "expired" or "badToken" or "unreachable" })
            return;
        var now = clock.GetUtcNow();
        accounts.Update(accountId, current => current.Failure is { Kind: "expired" or "badToken" or "unreachable" } ? current with { CheckedAt = now, LastGoodAt = now, Failure = null } : current);
    }

    private ActionsRepo brokenRepo(StoredRepo repo, string accountId, string problem)
    {
        var since = _brokenSince.GetOrAdd(repo.FullName, _ => clock.GetUtcNow());
        var last = _repos.TryGetValue(repo.FullName, out var known) ? known : null;
        return new ActionsRepo(repo.FullName, accountId, "broken", since, problem, last?.Runs ?? [], last?.Passed, last?.Finished ?? []);
    }

    // The branches whose latest finished run shows: deploy branches, branches with a live session, and branches with
    // unpushed work on this PC.
    private Dictionary<string, HashSet<string>> relevantBranches(IReadOnlyList<StoredRepo> watched)
    {
        var sessions = board.Current().Repos;
        var local = sources.Current().LocalGit?.Data;
        var relevant = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in watched)
        {
            var branches = new HashSet<string>(repo.DeployBranchList(), StringComparer.Ordinal);
            foreach (var row in sessions.Where(row => same(row.Repo, repo.FullName)))
                branches.UnionWith(row.Sessions.Where(session => session.State != SessionState.Ended && session.Branch.Length > 0).Select(session => session.Branch));
            if (local is not null && local.TryGetValue(repo.FullName, out var git))
                branches.UnionWith(git.Folders.Where(folder => folder.Unpushed > 0 && !folder.Missing).Select(folder => folder.Branch));
            relevant[repo.FullName] = branches;
        }
        return relevant;
    }

    private async Task<ActionsRepo> readRepoAsync(GitHubClient client, string accountId, StoredRepo repo, HashSet<string> relevant, CancellationToken cancellationToken)
    {
        var cache = _caches.GetOrAdd(repo.FullName, _ => new RepoCache());
        cache.Start();
        var list = await getAsync<RunsAnswer>(client, cache, accountId, $"repos/{repo.FullName}/actions/runs?per_page={RunsPerRead}", cancellationToken);
        var all = (list?.WorkflowRuns ?? []).Where(run => run.HeadBranch is not null).OrderByDescending(run => run.CreatedAt).ToList();

        var shown = new List<ActionsRun>();
        foreach (var run in all.Where(run => run.Status != "completed"))
        {
            var queued = run.Status != "in_progress";
            (string? Job, ActionsStep? Step) at = queued ? (null, null) : currentStep(await getAsync<JobsAnswer>(client, cache, accountId, $"repos/{repo.FullName}/actions/runs/{run.Id}/jobs", cancellationToken));
            var usual = queued ? (Seconds: null, Runs: 0) : await usualAsync(client, cache, accountId, repo.FullName, run.WorkflowId, cancellationToken);
            shown.Add(new ActionsRun(
                run.Id, workflowOf(run), run.HeadBranch!, queued ? "queued" : "running", at.Job, at.Step, run.RunStartedAt ?? run.CreatedAt, usual.Seconds, null, null,
                run.HtmlUrl ?? ActionsRun.PageOf(repo.FullName, run.Id), usual.Runs));
        }

        // The latest finished run of each workflow on each branch that matters.
        var finished = all
            .Where(run => run.Status == "completed" && relevant.Contains(run.HeadBranch!) && run.Conclusion is "success" or "failure" or "timed_out" or "startup_failure")
            .GroupBy(run => (run.WorkflowId, run.HeadBranch))
            .Select(group => group.First())
            .ToList();
        var failedNow = new HashSet<(long Id, int Attempt)>();
        foreach (var run in finished.Where(run => run.Conclusion != "success"))
        {
            failedNow.Add((run.Id, run.RunAttempt));
            if (!cache.FailedSteps.TryGetValue((run.Id, run.RunAttempt), out var failedAt))
            {
                // A failed attempt doesn't change: its jobs are read once. A re-run keeps the run's id, so the attempt is part of the key.
                failedAt = failedStep(await getAsync<JobsAnswer>(client, cache, accountId, $"repos/{repo.FullName}/actions/runs/{run.Id}/jobs", cancellationToken));
                cache.FailedSteps[(run.Id, run.RunAttempt)] = failedAt;
            }
            var started = run.RunStartedAt ?? run.CreatedAt;
            shown.Add(new ActionsRun(
                run.Id, workflowOf(run), run.HeadBranch!, "failed", failedAt.Job, failedAt.Step, started, null, (int)Math.Max(0, (run.UpdatedAt - started).TotalSeconds), null,
                run.HtmlUrl ?? ActionsRun.PageOf(repo.FullName, run.Id), 0));
        }

        cache.Trim(failedNow);
        var passed = finished.Where(run => run.Conclusion == "success").ToList();
        return new ActionsRepo(
            repo.FullName, accountId, "ok", null, null, shown,
            passed.Count == 0 ? null : new ActionsPassed(passed.Count, [.. passed.Select(run => run.HeadBranch!).Distinct(StringComparer.Ordinal)]),
            [.. finished.Select(run => new FinishedRun(workflowOf(run), run.HeadBranch!, run.Conclusion == "success", run.UpdatedAt, run.HeadSha ?? ""))]);
    }

    // The median of a workflow's last 10 passing runs, and how many there were, kept for an hour.
    private async Task<(int? Seconds, int Runs)> usualAsync(GitHubClient client, RepoCache cache, string accountId, string fullName, long workflowId, CancellationToken cancellationToken)
    {
        var path = $"repos/{fullName}/actions/workflows/{workflowId}/runs?status=success&per_page=10";
        var now = clock.GetUtcNow();
        if (cache.Usual.TryGetValue(workflowId, out var kept) && now - kept.At < UsualKeptFor)
        {
            // Not asked this time, but its answer is wanted when the hour is up.
            cache.Last(answerKey(accountId, path));
            return (kept.Seconds, kept.Runs);
        }
        var answer = await getAsync<RunsAnswer>(client, cache, accountId, path, cancellationToken);
        var durations = (answer?.WorkflowRuns ?? []).Select(run => (run.UpdatedAt - (run.RunStartedAt ?? run.CreatedAt)).TotalSeconds).Where(value => value > 0).ToList();
        var seconds = Median(durations);
        cache.Usual[workflowId] = (seconds, durations.Count, now);
        return (seconds, durations.Count);
    }

    /// <summary>The median, rounded to a second; null for none.</summary>
    public static int? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
            return null;
        var middle = sorted.Count / 2;
        return (int)Math.Round(sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2);
    }

    // The job running and its step running.
    private static (string? Job, ActionsStep? Step) currentStep(JobsAnswer? jobs)
    {
        var job = jobs?.Jobs?.FirstOrDefault(candidate => candidate.Status == "in_progress");
        if (job is null)
            return (null, null);
        var steps = job.Steps ?? [];
        var step = steps.FirstOrDefault(candidate => candidate.Status == "in_progress");
        return (job.Name, step is null ? null : new ActionsStep(step.Name ?? "", step.Number, steps.Count));
    }

    // The first job that failed, and its first step that failed.
    private static (string? Job, ActionsStep? Step) failedStep(JobsAnswer? jobs)
    {
        var job = jobs?.Jobs?.FirstOrDefault(candidate => candidate.Conclusion is "failure" or "timed_out");
        if (job is null)
            return (null, null);
        var steps = job.Steps ?? [];
        var step = steps.FirstOrDefault(candidate => candidate.Conclusion is "failure" or "timed_out");
        return (job.Name, step is null ? null : new ActionsStep(step.Name ?? "", step.Number, steps.Count));
    }

    private static string workflowOf(RunAnswer run) =>
        run.Path is { Length: > 0 } path ? Path.GetFileName(path.Split('@')[0]) : run.Name ?? "workflow";

    // A conditional GET: an unchanged answer (304) is read from the last one, which costs nothing against the limit.
    private static async Task<T?> getAsync<T>(GitHubClient client, RepoCache cache, string accountId, string path, CancellationToken cancellationToken)
    {
        var key = answerKey(accountId, path);
        var last = cache.Last(key);
        var answer = await client.GetIfChangedAsync(path, last.Body is null ? null : last.ETag, cancellationToken);
        var body = answer.NotModified ? last.Body : answer.Body;
        if (!answer.NotModified && answer.Body is not null)
            cache.Keep(key, answer.ETag, answer.Body);
        return body is null ? default : JsonSerializer.Deserialize<T>(body, Json);
    }

    // An answer belongs to the account that asked: another token's ETag is never sent.
    private static string answerKey(string accountId, string path) => $"{accountId} {path}";

    private static bool same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record RunsAnswer(List<RunAnswer>? WorkflowRuns);

    private sealed record RunAnswer(
        long Id, string? Name, string? Path, long WorkflowId, string? HeadBranch, string? HeadSha, string? Status, string? Conclusion,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? RunStartedAt, int RunAttempt = 1, string? HtmlUrl = null);

    private sealed record JobsAnswer(List<JobAnswer>? Jobs);

    private sealed record JobAnswer(string? Name, string? Status, string? Conclusion, List<StepAnswer>? Steps);

    private sealed record StepAnswer(string? Name, string? Status, string? Conclusion, int Number);
}
