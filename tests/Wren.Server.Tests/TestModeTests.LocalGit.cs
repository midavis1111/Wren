using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode, local git states (#39): each folder event in the catalog, fired through the test API and read back as a
/// page would read it, from the board stream's sources.
/// </summary>
public sealed partial class TestModeTests
{
    private const string FirstRepo = "laurens-hope/laurens-hope-site";

    private static readonly string[] FolderEvents =
    [
        "git-uncommitted", "git-unpushed", "git-ahead", "git-behind", "git-fetch-old", "git-worktree-added", "git-worktree-missing",
        "git-branch-merged", "git-clean",
    ];

    /// <summary>Every folder event is in the catalog under Local git, in Ops, each with its label.</summary>
    [Fact]
    public async Task The_catalog_lists_every_folder_event_under_local_git()
    {
        var server = await startAsync();

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var localGit = Assert.Single(ops.GetProperty("groups").EnumerateArray(), group => group.GetProperty("name").GetString() == "Local git");

        Assert.Equal(FolderEvents, localGit.GetProperty("events").EnumerateArray().Select(entry => entry.GetProperty("id").GetString()));
        Assert.All(localGit.GetProperty("events").EnumerateArray(), entry => Assert.False(string.IsNullOrEmpty(entry.GetProperty("label").GetString())));
    }

    /// <summary>
    /// On an empty board a folder event lands on the first simulated repo's main clone: it gets uncommitted files, more
    /// with each press, every other folder stays clean, and the Local git source is fresh.
    /// </summary>
    [Fact]
    public async Task A_simulated_folder_gets_uncommitted_files()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-uncommitted"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var (repo, folder) = Assert.Single(foldersIn(localGit), entry => entry.Folder.GetProperty("uncommitted").GetInt32() > 0);
        Assert.Equal(FirstRepo, repo);
        Assert.True(folder.GetProperty("isMain").GetBoolean());
        Assert.False(folder.GetProperty("missing").GetBoolean());
        Assert.Equal(0, folder.GetProperty("unpushed").GetInt32());
        Assert.Equal("ok", localGit.GetProperty("data").GetProperty(FirstRepo).GetProperty("status").GetString());
        var first = folder.GetProperty("uncommitted").GetInt32();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-uncommitted"));

        var again = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => entry.Folder.GetProperty("uncommitted").GetInt32() > 0).Folder;
        Assert.True(again.GetProperty("uncommitted").GetInt32() > first);
    }

    /// <summary>
    /// With a simulated session, a folder event lands on the session's worktree: the folder on the session's repo and
    /// branch, which is how Ops shows the session in it.
    /// </summary>
    [Fact]
    public async Task A_folder_event_lands_on_the_newest_sessions_worktree_which_shows_that_session()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        await using var stream = await BoardStream.OpenAsync(server);
        var row = Assert.Single((await stream.BoardWhereAsync(board => BoardStream.Sessions(board).Count == 1)).GetProperty("repos").EnumerateArray());
        var session = Assert.Single(row.GetProperty("sessions").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-uncommitted"));

        var (repo, folder) = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => entry.Folder.GetProperty("uncommitted").GetInt32() > 0);
        Assert.Equal(row.GetProperty("repo").GetString(), repo);
        Assert.Equal(session.GetProperty("branch").GetString(), folder.GetProperty("branch").GetString());
        Assert.False(folder.GetProperty("isMain").GetBoolean());
        Assert.False(folder.GetProperty("missing").GetBoolean());
    }

    /// <summary>Unpushed commits are on no branch of origin, so they are ahead of the deploy branch too.</summary>
    [Fact]
    public async Task A_simulated_folder_gets_unpushed_commits()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-unpushed"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var folder = Assert.Single(foldersIn(localGit), entry => entry.Folder.GetProperty("unpushed").GetInt32() > 0).Folder;
        Assert.Equal(folder.GetProperty("unpushed").GetInt32(), folder.GetProperty("ahead").GetInt32());
        Assert.Equal(0, folder.GetProperty("behind").GetInt32());
        Assert.Equal(0, folder.GetProperty("uncommitted").GetInt32());
        // Its commits are on no deploy branch yet.
        Assert.Empty(folder.GetProperty("mergedInto").EnumerateArray());
    }

    /// <summary>A folder goes ahead of, and behind, the repo's first deploy branch, with nothing unpushed.</summary>
    [Fact]
    public async Task A_simulated_folder_goes_ahead_of_and_behind_its_deploy_branch()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-ahead"));

        var ahead = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => entry.Folder.GetProperty("ahead").GetInt32() > 0);
        Assert.Equal(0, ahead.Folder.GetProperty("behind").GetInt32());
        Assert.Equal(0, ahead.Folder.GetProperty("unpushed").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-behind"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var (repo, both) = Assert.Single(foldersIn(localGit), entry => entry.Folder.GetProperty("behind").GetInt32() > 0);
        Assert.Equal(ahead.Folder.GetProperty("ahead").GetInt32(), both.GetProperty("ahead").GetInt32());
        // Counted against the simulated repo's own first deploy branch.
        var against = localGit.GetProperty("data").GetProperty(repo).GetProperty("against").GetString();
        Assert.Equal(Simulator.Repos.Single(simulated => simulated.Name == repo).DeployBranches[0], against);
    }

    /// <summary>
    /// A repo's last fetch becomes days old, and stays at that moment through later reads, so "as of your last fetch,
    /// N ago" counts up as it does on a real repo. The other repos' fetches stay recent.
    /// </summary>
    [Fact]
    public async Task A_simulated_repos_last_fetch_becomes_old()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        var before = lastFetches(await simulatedLocalGitAsync(server));
        Assert.All(before.Values, at => Assert.True(DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(1)));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-fetch-old"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var after = lastFetches(localGit);
        var old = Assert.Single(after, fetch => DateTimeOffset.UtcNow - fetch.Value > TimeSpan.FromDays(1));
        Assert.Equal(FirstRepo, old.Key);

        // Another read: the fetch is no newer.
        await fireAsync(server, "git-uncommitted");
        Assert.Equal(old.Value, lastFetches(await simulatedLocalGitAsync(server))[FirstRepo]);
    }

    /// <summary>
    /// A worktree is added: another folder on the repo, clean, on a branch of its own. Each press adds another, and
    /// the folder events then act on the newest.
    /// </summary>
    [Fact]
    public async Task A_simulated_worktree_is_added_and_events_act_on_the_newest()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        var before = foldersIn(await simulatedLocalGitAsync(server));
        Assert.All(before, entry => Assert.True(entry.Folder.GetProperty("isMain").GetBoolean()));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-worktree-added"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var (repo, added) = Assert.Single(foldersIn(localGit), entry => !entry.Folder.GetProperty("isMain").GetBoolean());
        Assert.Equal(FirstRepo, repo);
        Assert.False(added.GetProperty("missing").GetBoolean());
        Assert.False(string.IsNullOrEmpty(added.GetProperty("branch").GetString()));
        Assert.Equal(0, added.GetProperty("uncommitted").GetInt32());
        Assert.Equal(0, added.GetProperty("unpushed").GetInt32());
        // The main clone still comes first.
        Assert.True(localGit.GetProperty("data").GetProperty(repo).GetProperty("folders")[0].GetProperty("isMain").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-worktree-added"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-uncommitted"));

        var worktrees = foldersIn(await simulatedLocalGitAsync(server)).Where(entry => !entry.Folder.GetProperty("isMain").GetBoolean()).ToList();
        Assert.Equal(2, worktrees.Count);
        Assert.Equal(2, worktrees.Select(entry => entry.Folder.GetProperty("path").GetString()).Distinct().Count());
        Assert.Equal(2, worktrees.Select(entry => entry.Folder.GetProperty("branch").GetString()).Distinct().Count());
        Assert.Equal(0, worktrees[0].Folder.GetProperty("uncommitted").GetInt32());
        Assert.True(worktrees[1].Folder.GetProperty("uncommitted").GetInt32() > 0);
    }

    /// <summary>
    /// A worktree's folder goes missing: its row is gone, as the real reader reports a deleted worktree, and that is
    /// not a failure. The repo still reads ok and the source is fresh.
    /// </summary>
    [Fact]
    public async Task A_simulated_worktrees_folder_goes_missing_without_breaking_its_repo()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "git-worktree-added");
        await fireAsync(server, "git-uncommitted");
        var path = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => !entry.Folder.GetProperty("isMain").GetBoolean()).Folder.GetProperty("path").GetString();

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-worktree-missing"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var (repo, gone) = Assert.Single(foldersIn(localGit), entry => entry.Folder.GetProperty("path").GetString() == path);
        Assert.True(gone.GetProperty("gone").GetBoolean());
        Assert.True(gone.GetProperty("missing").GetBoolean());
        Assert.Equal("", gone.GetProperty("branch").GetString());
        Assert.Equal(0, gone.GetProperty("uncommitted").GetInt32());
        Assert.Equal(JsonValueKind.Null, gone.GetProperty("ahead").ValueKind);
        var read = localGit.GetProperty("data").GetProperty(repo);
        Assert.Equal("ok", read.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("problem").ValueKind);

        // No worktree is left on this PC to go missing, and the folder events fall back to the main clone.
        var entry = eventOf(await stateAsync(server), "git-worktree-missing");
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(entry.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "git-worktree-missing"));
        await fireAsync(server, "git-unpushed");
        Assert.True(Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), folder => folder.Folder.GetProperty("unpushed").GetInt32() > 0).Folder.GetProperty("isMain").GetBoolean());
    }

    /// <summary>A session's worktree can go missing too; the session starting there again puts the folder back.</summary>
    [Fact]
    public async Task A_sessions_worktree_goes_missing_and_a_session_starting_there_puts_it_back()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        var worktree = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => !entry.Folder.GetProperty("isMain").GetBoolean()).Folder;

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-worktree-missing"));
        Assert.True(Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => !entry.Folder.GetProperty("isMain").GetBoolean()).Folder.GetProperty("gone").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start-same-branch"));

        var back = Assert.Single(foldersIn(await simulatedLocalGitAsync(server)), entry => !entry.Folder.GetProperty("isMain").GetBoolean()).Folder;
        Assert.False(back.GetProperty("gone").GetBoolean());
        Assert.Equal(worktree.GetProperty("path").GetString(), back.GetProperty("path").GetString());
        Assert.Equal(worktree.GetProperty("branch").GetString(), back.GetProperty("branch").GetString());
    }

    /// <summary>A branch becomes merged: one more on the repo's count of branches that could be cleaned up.</summary>
    [Fact]
    public async Task A_simulated_branch_becomes_merged_and_could_be_cleaned_up()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        Assert.All(mergedBranches(await simulatedLocalGitAsync(server)).Values, count => Assert.Equal(0, count));

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-branch-merged"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        var merged = Assert.Single(mergedBranches(localGit), entry => entry.Value > 0);
        Assert.Equal(FirstRepo, merged.Key);
        Assert.Equal(1, merged.Value);

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-branch-merged"));
        Assert.Equal(2, mergedBranches(await simulatedLocalGitAsync(server))[FirstRepo]);
    }

    /// <summary>
    /// Everything in a folder is committed and pushed: nothing uncommitted or unpushed is left in it. With no work in
    /// any folder there is nothing to commit, and the event is unavailable.
    /// </summary>
    [Fact]
    public async Task Everything_in_a_simulated_folder_is_committed_and_pushed()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        var none = eventOf(await stateAsync(server), "git-clean");
        Assert.False(none.GetProperty("available").GetBoolean());
        Assert.False(string.IsNullOrEmpty(none.GetProperty("unavailable").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "git-clean"));
        await fireAsync(server, "git-uncommitted");
        await fireAsync(server, "git-unpushed");
        Assert.True(eventOf(await stateAsync(server), "git-clean").GetProperty("available").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "git-clean"));

        var localGit = await simulatedLocalGitAsync(server);
        Assert.Equal("fresh", localGit.GetProperty("status").GetString());
        Assert.All(foldersIn(localGit), entry =>
        {
            Assert.Equal(0, entry.Folder.GetProperty("uncommitted").GetInt32());
            Assert.Equal(0, entry.Folder.GetProperty("unpushed").GetInt32());
            // The main clone pushed to its own deploy branch: it is level with it again.
            Assert.Equal(0, entry.Folder.GetProperty("ahead").GetInt32());
        });
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "git-clean"));
    }

    /// <summary>Reset puts every simulated folder back: main clones only, clean, fetched just now, nothing merged.</summary>
    [Fact]
    public async Task Reset_clears_the_simulated_folders()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var id in new[] { "git-worktree-added", "git-uncommitted", "git-unpushed", "git-behind", "git-fetch-old", "git-branch-merged", "git-worktree-missing", "git-uncommitted" })
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));

        using var reset = await sendAsync(server, HttpMethod.Post, $"{TestPath}/reset");

        var localGit = await simulatedLocalGitAsync(server);
        var folders = foldersIn(localGit);
        Assert.Equal(Simulator.Repos.Count, folders.Count);
        Assert.All(folders, entry =>
        {
            Assert.True(entry.Folder.GetProperty("isMain").GetBoolean());
            Assert.Equal(0, entry.Folder.GetProperty("uncommitted").GetInt32());
            Assert.Equal(0, entry.Folder.GetProperty("unpushed").GetInt32());
            Assert.Equal(0, entry.Folder.GetProperty("ahead").GetInt32());
            Assert.Equal(0, entry.Folder.GetProperty("behind").GetInt32());
        });
        Assert.All(lastFetches(localGit).Values, at => Assert.True(DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(1)));
        Assert.All(mergedBranches(localGit).Values, count => Assert.Equal(0, count));
    }

    /// <summary>No git command runs for a simulated repo: every folder event is fired, and git is never asked anything.</summary>
    [Fact]
    public async Task Simulated_folders_start_no_git_process()
    {
        var git = new RecordingGit();
        var server = new RunningServer
        {
            DataFolder = _dataFolder,
            KeepDataFolder = true,
            Configure = builder =>
            {
                builder.Configuration["Wren:Ops:LocalGitInterval"] = "00:00:00.1";
                builder.Services.AddSingleton<IGitRunner>(git);
            },
        };
        await server.InitializeAsync();
        _servers.Add(server);

        await setModeAsync(server, true);
        await fireAsync(server, "session-start");
        foreach (var id in new[] { "git-uncommitted", "git-unpushed", "git-ahead", "git-behind", "git-fetch-old", "git-worktree-added", "git-branch-merged", "git-clean", "git-worktree-missing" })
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
        // Long enough for the real reader to have read several times over.
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.Empty(git.Commands);
    }

    /// <summary>A git that only records what it is asked: any command at all fails the test that uses it.</summary>
    private sealed class RecordingGit : IGitRunner
    {
        /// <summary>Every command asked for, with its folder.</summary>
        public ConcurrentQueue<string> Commands { get; } = new();

        /// <inheritdoc />
        public Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken)
        {
            Commands.Enqueue($"{folder}: {string.Join(' ', args)}");
            return Task.FromResult("");
        }
    }

    // The simulated Local git source as a page connecting now would get it. Test mode must be on.
    private static async Task<JsonElement> simulatedLocalGitAsync(RunningServer server)
    {
        await using var stream = await BoardStream.OpenAsync(server);
        Assert.True(await nextModeAsync(stream));
        return (await stream.SourcesWhereAsync(view => view.GetProperty("localGit").ValueKind == JsonValueKind.Object)).GetProperty("localGit");
    }

    // Every folder the Local git source shows, with its repo.
    private static IReadOnlyList<(string Repo, JsonElement Folder)> foldersIn(JsonElement localGit) =>
        localGit.GetProperty("data").EnumerateObject()
            .SelectMany(repo => repo.Value.GetProperty("folders").EnumerateArray().Select(folder => (repo.Name, folder)))
            .ToList();

    private static Dictionary<string, DateTimeOffset> lastFetches(JsonElement localGit) =>
        localGit.GetProperty("data").EnumerateObject().ToDictionary(repo => repo.Name, repo => repo.Value.GetProperty("lastFetchAt").GetDateTimeOffset());

    private static Dictionary<string, int> mergedBranches(JsonElement localGit) =>
        localGit.GetProperty("data").EnumerateObject().ToDictionary(repo => repo.Name, repo => repo.Value.GetProperty("mergedBranches").GetInt32());
}
