using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Finding each watched repo's folders on this PC (#25), through the running host. The folders are temporary git
/// repos with worktrees and known origins, under a temporary root; nothing here touches the real repos folder.
/// </summary>
public sealed class FolderTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    /// <summary>Where the host looks for repos.</summary>
    private string Root => TestRoot;

    private readonly List<string> _outside = [];

    /// <inheritdoc />
    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var folder in _outside.Append(Path.GetDirectoryName(TestRoot)!).Where(Directory.Exists))
            ForceDelete(folder);
    }

    private static void ForceDelete(string folder)
    {
        // Git marks object files read-only.
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private static void Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(folder);
        foreach (var arg in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}");
    }

    /// <summary>A clone of <paramref name="origin"/> (owner/name) at <paramref name="folder"/>, with one commit.</summary>
    private static string MakeRepo(string folder, string origin)
    {
        Directory.CreateDirectory(folder);
        Git(folder, "init", "-b", "main");
        Git(folder, "remote", "add", "origin", $"https://github.com/{origin}.git");
        Git(folder, "commit", "--allow-empty", "-m", "first");
        return folder;
    }

    private async Task WatchAsync(params string[] repos)
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        if ((await AccountsAsync()).Length == 0)
            await AddGitHubAsync(WorkToken, "GitHub · work");
        await ReadAsync("PUT", "/watched", new { repos }, HttpStatusCode.NoContent);
    }

    private async Task<JsonElement> RepoAsync(string fullName) =>
        (await SettingsAsync()).GetProperty("watched").EnumerateArray().Single(repo => repo.GetProperty("fullName").GetString() == fullName);

    private static string? PathOf(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : element.GetProperty("path").GetString();

    private static string[] WorktreePaths(JsonElement repo) =>
        [.. repo.GetProperty("worktrees").EnumerateArray().Select(PathOf).Order(StringComparer.OrdinalIgnoreCase)!];

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>A repo with two worktrees under the root is found at startup as one repo: its main clone and both worktrees.</summary>
    [Fact]
    public async Task A_repo_with_two_worktrees_is_found_at_startup_as_one_repo()
    {
        await WatchAsync("laurenshope/repo-001");
        var main = MakeRepo(Path.Combine(Root, "repo-001"), "laurenshope/repo-001");
        var first = Path.Combine(Root, "repo-001-quiet");
        var second = Path.Combine(Root, "group", "repo-001-exp");
        Directory.CreateDirectory(Path.Combine(Root, "group"));
        Git(main, "worktree", "add", first, "-b", "quiet");
        Git(main, "worktree", "add", second, "-b", "exp");

        await RestartAsync();

        var repo = await RepoAsync("laurenshope/repo-001");
        Assert.True(Same(main, PathOf(repo.GetProperty("folder"))));
        Assert.Equal("main", repo.GetProperty("folder").GetProperty("branch").GetString());
        Assert.Equal(new[] { first, second }.Order(StringComparer.OrdinalIgnoreCase).ToArray(), WorktreePaths(repo), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["exp", "quiet"], repo.GetProperty("worktrees").EnumerateArray().Select(tree => tree.GetProperty("branch").GetString()).Order());
        Assert.Contains(Root, (await SettingsAsync()).GetProperty("onThisPc").GetProperty("roots").EnumerateArray().Select(root => root.GetString()));
    }

    /// <summary>A session event from a folder outside the roots adds that folder, and a restart keeps it.</summary>
    [Fact]
    public async Task A_session_event_from_outside_the_roots_adds_its_folder_and_it_survives_a_restart()
    {
        await WatchAsync("laurenshope/repo-001");
        var outside = Path.Combine(RunningServer.NewDataFolder(), "elsewhere");
        _outside.Add(Path.GetDirectoryName(outside)!);
        MakeRepo(outside, "laurenshope/repo-001");
        var inner = Path.Combine(outside, "src");
        Directory.CreateDirectory(inner);

        // The session works in a subfolder; the folder is the repo's top.
        var payload = SessionEvents.Event("UserPromptSubmit", "s1", "laurenshope/repo-001", "main", new { cwd = inner });
        using var posted = await SessionEvents.PostAsync(Server, payload);
        Assert.Equal(HttpStatusCode.NoContent, posted.StatusCode);

        Assert.True(Same(outside, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));
        await RestartAsync();
        Assert.True(Same(outside, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));
    }

    /// <summary>A session's folder is remembered under its repo even before the repo is watched, and shows once it is.</summary>
    [Fact]
    public async Task A_session_folder_reported_before_the_repo_is_watched_shows_once_it_is_watched()
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        await AddGitHubAsync(WorkToken, "GitHub · work");
        var outside = Path.Combine(RunningServer.NewDataFolder(), "elsewhere");
        _outside.Add(Path.GetDirectoryName(outside)!);
        MakeRepo(outside, "laurenshope/repo-001");

        using var posted = await SessionEvents.PostAsync(Server, SessionEvents.Event("Stop", "s3", "laurenshope/repo-001", "main", new { cwd = outside }));
        await RestartAsync();
        await WatchAsync("laurenshope/repo-001");

        Assert.True(Same(outside, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));
    }

    /// <summary>A watched repo with no folder has none to show: Not on this PC.</summary>
    [Fact]
    public async Task A_watched_repo_with_no_folder_has_a_null_folder()
    {
        await WatchAsync("laurenshope/repo-001");

        var repo = await RepoAsync("laurenshope/repo-001");

        Assert.Equal(JsonValueKind.Null, repo.GetProperty("folder").ValueKind);
        Assert.Empty(repo.GetProperty("worktrees").EnumerateArray());
    }

    /// <summary>A cleared folder is not matched again, by a restart's scan or by looking again.</summary>
    [Fact]
    public async Task A_cleared_folder_stays_cleared_after_a_restart_and_a_rescan()
    {
        await WatchAsync("laurenshope/repo-001");
        var main = MakeRepo(Path.Combine(Root, "repo-001"), "laurenshope/repo-001");
        await ReadAsync("POST", "/folders/look-again", expected: HttpStatusCode.NoContent);
        Assert.True(Same(main, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));

        await ReadAsync("POST", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/folders/clear", new { path = main }, HttpStatusCode.NoContent);
        var cleared = await RepoAsync("laurenshope/repo-001");
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("folder").ValueKind);
        // The page says Mike cleared it, not that Wren couldn't find it.
        Assert.True(Same(main, Assert.Single(cleared.GetProperty("clearedFolders").EnumerateArray()).GetString()!));

        await RestartAsync();
        Assert.Equal(JsonValueKind.Null, (await RepoAsync("laurenshope/repo-001")).GetProperty("folder").ValueKind);
        await ReadAsync("POST", "/folders/look-again", expected: HttpStatusCode.NoContent);
        Assert.Equal(JsonValueKind.Null, (await RepoAsync("laurenshope/repo-001")).GetProperty("folder").ValueKind);
    }

    /// <summary>Clearing a folder the repo doesn't have answers not found.</summary>
    [Fact]
    public async Task Clearing_a_folder_the_repo_does_not_have_is_not_found()
    {
        await WatchAsync("laurenshope/repo-001");

        await ReadAsync("POST", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/folders/clear", new { path = Path.Combine(Root, "nope") }, HttpStatusCode.NotFound);
    }

    /// <summary>Folders whose origin isn't a watched repo are ignored, and never saved.</summary>
    [Fact]
    public async Task Folders_whose_origin_is_not_a_watched_repo_are_ignored()
    {
        await WatchAsync("laurenshope/repo-001");
        var stranger = MakeRepo(Path.Combine(Root, "stranger"), "someone/else");
        var unwatched = MakeRepo(Path.Combine(Root, "repo-003"), "laurenshope/repo-003");
        var noOrigin = Path.Combine(Root, "no-origin");
        Directory.CreateDirectory(noOrigin);
        Git(noOrigin, "init", "-b", "main");

        await RestartAsync();
        var outside = Path.Combine(RunningServer.NewDataFolder(), "elsewhere");
        _outside.Add(Path.GetDirectoryName(outside)!);
        MakeRepo(outside, "someone/else");
        using var posted = await SessionEvents.PostAsync(Server, SessionEvents.Event("Stop", "s2", "laurenshope/repo-001", "main", new { cwd = outside }));

        Assert.Equal(JsonValueKind.Null, (await RepoAsync("laurenshope/repo-001")).GetProperty("folder").ValueKind);
        var saved = File.ReadAllText(Path.Combine(DataFolder, "repos.json"));
        Assert.DoesNotContain("stranger", saved);
        Assert.DoesNotContain("repo-003", saved.Replace("laurenshope/repo-003", ""));
        Assert.DoesNotContain("no-origin", saved);
        Assert.DoesNotContain("elsewhere", saved);
        Assert.NotNull(stranger);
        Assert.NotNull(unwatched);
    }

    /// <summary>Looking again finds a folder made since startup, and watching a repo finds its folders at once.</summary>
    [Fact]
    public async Task Looking_again_and_watching_find_folders_made_since_startup()
    {
        await WatchAsync("laurenshope/repo-001");
        var first = MakeRepo(Path.Combine(Root, "repo-001"), "laurenshope/repo-001");
        var second = MakeRepo(Path.Combine(Root, "repo-002"), "laurenshope/repo-002");

        Assert.Equal(JsonValueKind.Null, (await RepoAsync("laurenshope/repo-001")).GetProperty("folder").ValueKind);
        await ReadAsync("POST", "/folders/look-again", expected: HttpStatusCode.NoContent);
        Assert.True(Same(first, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));

        await WatchAsync("laurenshope/repo-001", "laurenshope/repo-002");
        Assert.True(Same(second, PathOf((await RepoAsync("laurenshope/repo-002")).GetProperty("folder"))));
    }

    /// <summary>Finding folders writes nothing to any repo: every file under the test repos is as it was.</summary>
    [Fact]
    public async Task Finding_folders_writes_nothing_to_any_repo()
    {
        await WatchAsync("laurenshope/repo-001");
        var main = MakeRepo(Path.Combine(Root, "repo-001"), "laurenshope/repo-001");
        Git(main, "worktree", "add", Path.Combine(Root, "repo-001-quiet"), "-b", "quiet");
        var before = Snapshot();

        await RestartAsync();
        await ReadAsync("POST", "/folders/look-again", expected: HttpStatusCode.NoContent);
        await WatchAsync("laurenshope/repo-001", "laurenshope/repo-002");

        Assert.True(Same(main, PathOf((await RepoAsync("laurenshope/repo-001")).GetProperty("folder"))));
        Assert.Equal(before, Snapshot());
    }

    private string[] Snapshot() =>
    [
        .. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => $"{file}|{new FileInfo(file).Length}|{File.GetLastWriteTimeUtc(file).Ticks}"),
        .. Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal),
    ];
}
