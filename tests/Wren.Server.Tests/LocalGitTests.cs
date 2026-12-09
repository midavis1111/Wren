using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;

namespace Wren.Server.Tests;

/// <summary>
/// The Local git source (#30), through the running host and its board stream: temporary repos with worktrees and a
/// fake origin, read every few hundred milliseconds here (every 10 seconds for real).
/// </summary>
public sealed class LocalGitTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string Repo = "laurenshope/repo-001";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    private readonly TestRepos _repos;
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);
    private readonly SwitchableGit _git = new();

    /// <summary>The repos live under the folder the host looks in.</summary>
    public LocalGitTests() => _repos = new TestRepos(TestRoot);

    /// <inheritdoc />
    protected override void ConfigureHost(WebApplicationBuilder builder)
    {
        builder.Configuration["Wren:Ops:LocalGitInterval"] = "00:00:00.2";
        builder.Configuration["Wren:Ops:SourceCheckInterval"] = "00:00:00.2";
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton<IGitRunner>(_git);
    }

    /// <summary>The real git, until the test makes every command fail as if git had hung.</summary>
    private sealed class SwitchableGit : IGitRunner
    {
        private readonly GitRunner _real = new();

        /// <summary>True makes every command time out.</summary>
        public volatile bool Fail;

        /// <summary>True makes git answer every command with an error, as it does for a folder it won't trust.</summary>
        public volatile bool Refuse;

        /// <summary>Every command run, to check none of them writes.</summary>
        public ConcurrentQueue<string> Commands { get; } = new();

        /// <inheritdoc />
        public Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken)
        {
            Commands.Enqueue(string.Join(' ', args));
            if (Refuse)
                throw new GitCommandException(128, "fatal: detected dubious ownership in repository");
            return Fail ? throw new TimeoutException("git hung") : _real.RunAsync(folder, args, cancellationToken);
        }
    }

    /// <inheritdoc />
    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _repos.Dispose();
        TestRepos.ForceDelete(Path.GetDirectoryName(TestRoot)!);
    }

    private async Task WatchAsync(params string[] repos)
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        if ((await AccountsAsync()).Length == 0)
            await AddGitHubAsync(WorkToken, "GitHub · work");
        await ReadAsync("PUT", "/watched", new { repos }, HttpStatusCode.NoContent);
    }

    private static JsonElement? RepoIn(JsonElement sources, string repo) =>
        sources.GetProperty("localGit") is { ValueKind: JsonValueKind.Object } localGit
        && localGit.GetProperty("data").TryGetProperty(repo, out var found) ? found : null;

    private static JsonElement FolderOn(JsonElement repo, string branch) =>
        repo.GetProperty("folders").EnumerateArray().Single(folder => folder.GetProperty("branch").GetString() == branch);

    /// <summary>A repo with an uncommitted file, an unpushed commit and a worktree shows those counts on the stream.</summary>
    [Fact]
    public async Task A_repo_with_local_work_shows_its_counts_per_folder()
    {
        var main = _repos.Clone(Repo, "repo-001");
        var worktree = Path.Combine(TestRoot, "repo-001-issue-7");
        TestRepos.Git(main, "commit", "--allow-empty", "-m", "not pushed");
        TestRepos.Git(main, "worktree", "add", worktree, "-b", "issue-7");
        File.WriteAllText(Path.Combine(main, "notes.txt"), "work");
        await WatchAsync(Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } repo && repo.GetProperty("folders").GetArrayLength() == 2);

        Assert.Equal("fresh", sources.GetProperty("localGit").GetProperty("status").GetString());
        var repo = RepoIn(sources, Repo)!.Value;
        Assert.Equal("ok", repo.GetProperty("status").GetString());
        Assert.Equal("main", repo.GetProperty("against").GetString());

        var onMain = FolderOn(repo, "main");
        Assert.True(onMain.GetProperty("isMain").GetBoolean());
        Assert.Equal(1, onMain.GetProperty("uncommitted").GetInt32());
        Assert.Equal(1, onMain.GetProperty("unpushed").GetInt32());
        Assert.Equal(1, onMain.GetProperty("ahead").GetInt32());
        Assert.Equal(0, onMain.GetProperty("behind").GetInt32());

        var onIssue = FolderOn(repo, "issue-7");
        Assert.False(onIssue.GetProperty("isMain").GetBoolean());
        Assert.Equal(0, onIssue.GetProperty("uncommitted").GetInt32());
        // Its branch was cut from the unpushed commit, so that commit is unpushed here too.
        Assert.Equal(1, onIssue.GetProperty("unpushed").GetInt32());
    }

    /// <summary>
    /// For the path of work (#33): a work folder lists the deploy branches its commits are already on, as last
    /// fetched, and the repo carries its deploy branches in order and whether it deploys at all.
    /// </summary>
    [Fact]
    public async Task A_work_folder_lists_the_deploy_branches_its_commits_are_on()
    {
        var main = _repos.Clone(Repo, "repo-001", "staging");
        var worktree = Path.Combine(TestRoot, "repo-001-issue-7");
        TestRepos.Git(main, "worktree", "add", worktree, "-b", "issue-7");
        TestRepos.Git(worktree, "commit", "--allow-empty", "-m", "the work");
        // Merged into staging (pushed there), not yet into main, then fetched.
        TestRepos.Git(worktree, "push", "origin", "issue-7", "issue-7:staging");
        TestRepos.Git(main, "fetch", "origin");
        await WatchAsync(Repo);
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/branches", new { branches = new[] { "staging", "main" } }, HttpStatusCode.NoContent);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found
            && found.GetProperty("deployBranches").GetArrayLength() == 2 && found.GetProperty("folders").GetArrayLength() == 2), Repo)!.Value;

        Assert.Equal(["staging", "main"], repo.GetProperty("deployBranches").EnumerateArray().Select(branch => branch.GetString()));
        Assert.False(repo.GetProperty("deploys").GetBoolean());
        Assert.Equal(["staging"], FolderOn(repo, "issue-7").GetProperty("mergedInto").EnumerateArray().Select(branch => branch.GetString()));
        // A deploy branch's own folder is on itself, and on any deploy branch it is level with.
        Assert.Equal(["staging", "main"], FolderOn(repo, "main").GetProperty("mergedInto").EnumerateArray().Select(branch => branch.GetString()));
    }

    /// <summary>
    /// A repo Mike removed every deploy branch from has none here either, as in Settings and the other sources: no
    /// path steps, with its counts still against main.
    /// </summary>
    [Fact]
    public async Task A_repo_with_no_deploy_branches_has_none_and_still_counts_against_main()
    {
        var main = _repos.Clone(Repo, "repo-001");
        TestRepos.Git(main, "commit", "--allow-empty", "-m", "not pushed");
        await WatchAsync(Repo);
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/branches", new { branches = Array.Empty<string>() }, HttpStatusCode.NoContent);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found
            && found.GetProperty("deployBranches").GetArrayLength() == 0 && found.GetProperty("folders").GetArrayLength() == 1), Repo)!.Value;

        Assert.Equal("ok", repo.GetProperty("status").GetString());
        Assert.Equal("main", repo.GetProperty("against").GetString());
        Assert.Equal(1, FolderOn(repo, "main").GetProperty("ahead").GetInt32());
        Assert.Equal(0, FolderOn(repo, "main").GetProperty("mergedInto").GetArrayLength());
        Assert.Equal(0, repo.GetProperty("mergedBranches").GetInt32());
    }

    /// <summary>Ahead and behind count against origin as last fetched, and the fetch time is FETCH_HEAD's.</summary>
    [Fact]
    public async Task Ahead_and_behind_use_the_last_fetched_branch_and_report_the_fetch_time()
    {
        var main = _repos.Clone(Repo, "repo-001");
        // Someone else pushes to origin's main from another clone: not fetched here yet, so not behind.
        var other = Path.Combine(TestRoot, "..", "other-clone");
        TestRepos.Git(TestRoot, "clone", TestRepos.Git(main, "remote", "get-url", "origin").Trim(), other);
        TestRepos.Git(other, "commit", "--allow-empty", "-m", "theirs");
        TestRepos.Git(other, "push", "origin", "main");
        await WatchAsync(Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var before = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null), Repo)!.Value;
        Assert.Equal(0, FolderOn(before, "main").GetProperty("behind").GetInt32());
        var fetchHead = Path.Combine(main, ".git", "FETCH_HEAD");
        Assert.Equal(File.GetLastWriteTimeUtc(fetchHead), before.GetProperty("lastFetchAt").GetDateTimeOffset().UtcDateTime);

        // Mike fetches: now it's one behind, as of the new fetch.
        File.SetLastWriteTimeUtc(fetchHead, DateTime.UtcNow.AddMinutes(-20));
        TestRepos.Git(main, "fetch", "origin");
        var after = RepoIn(await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } repo && FolderOn(repo, "main").GetProperty("behind").GetInt32() == 1), Repo)!.Value;
        Assert.Equal(File.GetLastWriteTimeUtc(fetchHead), after.GetProperty("lastFetchAt").GetDateTimeOffset().UtcDateTime);
        TestRepos.ForceDelete(other);
    }

    /// <summary>A fetch run inside a worktree writes the worktree's own FETCH_HEAD: the fetch time is the newest of them.</summary>
    [Fact]
    public async Task A_fetch_run_in_a_worktree_counts_as_the_last_fetch()
    {
        var main = _repos.Clone(Repo, "repo-001");
        var worktree = Path.Combine(TestRoot, "repo-001-issue-7");
        TestRepos.Git(main, "worktree", "add", worktree, "-b", "issue-7");
        TestRepos.Git(main, "fetch", "origin");
        File.SetLastWriteTimeUtc(Path.Combine(main, ".git", "FETCH_HEAD"), DateTime.UtcNow.AddMinutes(-20));
        TestRepos.Git(worktree, "fetch", "origin");
        var fetchHead = Path.Combine(main, ".git", "worktrees", "repo-001-issue-7", "FETCH_HEAD");
        Assert.True(File.Exists(fetchHead));
        await WatchAsync(Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } found && found.GetProperty("folders").GetArrayLength() == 2), Repo)!.Value;

        Assert.Equal(File.GetLastWriteTimeUtc(fetchHead), repo.GetProperty("lastFetchAt").GetDateTimeOffset().UtcDateTime);
    }

    /// <summary>git answering with an error for every folder is a read: the repo shows broken, and the source stays fresh.</summary>
    [Fact]
    public async Task A_git_error_on_every_folder_shows_the_repo_broken_not_the_source_stale()
    {
        _repos.Clone(Repo, "repo-001");
        _git.Refuse = true;
        await WatchAsync(Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null);

        Assert.Equal("fresh", sources.GetProperty("localGit").GetProperty("status").GetString());
        var repo = RepoIn(sources, Repo)!.Value;
        Assert.Equal("broken", repo.GetProperty("status").GetString());
        Assert.Contains("read", repo.GetProperty("problem").GetString());
    }

    /// <summary>A folder that is gone is git's error for that folder, not "git couldn't be started".</summary>
    [Fact]
    public async Task A_folder_that_is_gone_is_a_git_error_not_a_missing_git()
    {
        var gone = Path.Combine(TestRoot, "never-there");

        await Assert.ThrowsAsync<GitCommandException>(() => new GitRunner().RunAsync(gone, ["status"], CancellationToken.None));
    }

    /// <summary>Wren runs only reading commands, never a fetch, and every file in the test repos is as it was.</summary>
    [Fact]
    public async Task Reading_never_fetches_and_leaves_the_repos_unchanged()
    {
        var main = _repos.Clone(Repo, "repo-001", "staging");
        TestRepos.Git(main, "worktree", "add", Path.Combine(TestRoot, "repo-001-issue-7"), "-b", "issue-7");
        File.WriteAllText(Path.Combine(main, "notes.txt"), "work");
        await WatchAsync(Repo);
        var before = _repos.Snapshot();

        await using var stream = await BoardStream.OpenAsync(Server);
        for (var reads = 0; reads < 4; reads++)
            await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } repo && repo.GetProperty("folders").GetArrayLength() == 2);

        Assert.Equal(before, _repos.Snapshot());
        Assert.NotEmpty(_git.Commands);
        Assert.All(_git.Commands, command => Assert.Contains(command.Split(' ')[0], GitRunner.ReadOnlyCommands));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitRunner().RunAsync(main, ["fetch", "origin"], CancellationToken.None));
    }

    /// <summary>The commands Wren may run are exactly these reading ones: adding any other has to change this test.</summary>
    [Fact]
    public void Only_these_reading_commands_are_allowed()
    {
        Assert.Equal(
            ["diff-index", "for-each-ref", "ls-files", "rev-list", "rev-parse", "status"],
            GitRunner.ReadOnlyCommands.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>A folder that disappears (a deleted worktree) is normal: its row says it is gone, and nothing is broken.</summary>
    [Fact]
    public async Task A_folder_that_disappears_is_gone_not_broken()
    {
        var gone = _repos.Clone(Repo, "repo-001");
        _repos.Clone("laurenshope/repo-002", "repo-002");
        await WatchAsync(Repo, "laurenshope/repo-002");
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } repo && repo.GetProperty("folders").GetArrayLength() == 1);

        await deleteWhileReadAsync(gone);

        var sources = await stream.SourcesWhereAsync(candidate =>
            RepoIn(candidate, Repo) is { } repo && repo.GetProperty("folders").EnumerateArray().Any(folder => folder.GetProperty("gone").GetBoolean()));
        var repo = RepoIn(sources, Repo)!.Value;
        Assert.Equal("ok", repo.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, repo.GetProperty("problem").ValueKind);
        var folder = Assert.Single(repo.GetProperty("folders").EnumerateArray());
        Assert.Equal(gone, folder.GetProperty("path").GetString());
        Assert.True(folder.GetProperty("missing").GetBoolean());
        Assert.Equal("ok", RepoIn(sources, "laurenshope/repo-002")!.Value.GetProperty("status").GetString());
        Assert.Equal("fresh", sources.GetProperty("localGit").GetProperty("status").GetString());
    }

    /// <summary>A folder that is still there but is no git folder any more can't be read: only its repo is broken.</summary>
    [Fact]
    public async Task A_folder_that_is_no_longer_a_git_folder_breaks_only_its_repo()
    {
        var emptied = _repos.Clone(Repo, "repo-001");
        _repos.Clone("laurenshope/repo-002", "repo-002");
        await WatchAsync(Repo, "laurenshope/repo-002");
        await using var stream = await BoardStream.OpenAsync(Server);
        await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } repo && repo.GetProperty("folders").GetArrayLength() == 1);

        await deleteWhileReadAsync(emptied);
        Directory.CreateDirectory(emptied);

        var sources = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is { } repo && repo.GetProperty("status").GetString() == "broken");
        var broken = RepoIn(sources, Repo)!.Value;
        Assert.Contains(emptied, broken.GetProperty("problem").GetString());
        Assert.True(broken.GetProperty("since").ValueKind == JsonValueKind.String);
        Assert.False(Assert.Single(broken.GetProperty("folders").EnumerateArray()).GetProperty("gone").GetBoolean());
        Assert.Equal("ok", RepoIn(sources, "laurenshope/repo-002")!.Value.GetProperty("status").GetString());
        Assert.Equal("fresh", sources.GetProperty("localGit").GetProperty("status").GetString());
    }

    /// <summary>A watched repo with no folder on this PC says so, with no git state.</summary>
    [Fact]
    public async Task A_watched_repo_with_no_folder_is_not_on_this_pc()
    {
        await WatchAsync(Repo);

        await using var stream = await BoardStream.OpenAsync(Server);
        var repo = RepoIn(await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null), Repo)!.Value;

        Assert.Equal("notOnPc", repo.GetProperty("status").GetString());
        Assert.Empty(repo.GetProperty("folders").EnumerateArray());
    }

    /// <summary>
    /// Two read intervals with no good read make the source stale, by the server's clock; the next good read makes it
    /// fresh. Read every 200 ms here, so stale after 400 ms of the test's clock.
    /// </summary>
    [Fact]
    public async Task The_source_goes_stale_after_two_read_intervals_without_a_good_read_and_comes_back_fresh()
    {
        _repos.Clone(Repo, "repo-001");
        await WatchAsync(Repo);
        await using var stream = await BoardStream.OpenAsync(Server);
        var fresh = await stream.SourcesWhereAsync(candidate => RepoIn(candidate, Repo) is not null);
        Assert.Equal("fresh", fresh.GetProperty("localGit").GetProperty("status").GetString());
        var readAt = fresh.GetProperty("localGit").GetProperty("readAt").GetDateTimeOffset();

        _git.Fail = true;
        _clock.Advance(TimeSpan.FromMilliseconds(350));
        await Task.Delay(500);
        Assert.Equal("fresh", (await stream.NextEventAsync("sources", TimeSpan.FromSeconds(5))).GetProperty("localGit").GetProperty("status").GetString());

        _clock.Advance(TimeSpan.FromMilliseconds(100));
        var stale = await stream.SourcesWhereAsync(candidate => candidate.GetProperty("localGit").GetProperty("status").GetString() == "stale");
        var localGit = stale.GetProperty("localGit");
        // What it shows is the last good read, and says when that was.
        Assert.Equal(readAt, localGit.GetProperty("readAt").GetDateTimeOffset());
        Assert.NotNull(RepoIn(stale, Repo));

        _git.Fail = false;
        await stream.SourcesWhereAsync(candidate => candidate.GetProperty("localGit").GetProperty("status").GetString() == "fresh");
    }

    // The reader may have git running in the folder: Windows won't delete it until that ends.
    private static async Task deleteWhileReadAsync(string folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                TestRepos.ForceDelete(folder);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 50)
            {
                await Task.Delay(100);
            }
        }
    }
}
