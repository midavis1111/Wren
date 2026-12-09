using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Show the diff (#47): a session's changed files and a file's lines, read with read-only git in the folder its own
/// hook events report from. Eval 12 (the page can't name a folder, a file not in the list gets 404, a non-git folder
/// gives No diff, output stops at 1,500 lines), eval 11 for the diff APIs, untracked files, and no git that writes.
/// </summary>
public sealed class DiffTests : IAsyncLifetime
{
    private const string Repo = "midavis1111/Wren";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wren-tests", Guid.NewGuid().ToString("N"));
    private readonly RunningServer _server = new();

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return _server.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        TestRepos.ForceDelete(_root);
    }

    [Fact]
    public async Task A_session_s_diff_lists_its_changed_files_with_counts_and_its_untracked_new_file()
    {
        var folder = repoWith(("report.cs", "one\ntwo\nthree\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "one\nTWO\nthree\nfour\n");
        Directory.CreateDirectory(Path.Combine(folder, "tests"));
        File.WriteAllText(Path.Combine(folder, "tests", "new.cs"), "a\nb\n");
        await sessionInAsync("s-1", folder);

        var diff = await filesAsync("s-1");

        Assert.Equal("ok", diff.GetProperty("status").GetString());
        Assert.False(diff.GetProperty("tooBig").GetBoolean());
        Assert.Equal(
            ["report.cs +2 -1 tracked", "tests/new.cs +2 -0 untracked"],
            diff.GetProperty("files").EnumerateArray().Select(describe).ToArray());
    }

    [Fact]
    public async Task A_file_s_lines_start_at_its_first_hunk_and_an_untracked_file_s_are_all_added()
    {
        var folder = repoWith(("report.cs", "one\ntwo\nthree\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "one\nTWO\nthree\n");
        File.WriteAllText(Path.Combine(folder, "new.cs"), "a\nb\n");
        // Any session id, even one with a slash in it.
        await sessionInAsync("e2e/repo-a", folder);

        var changed = await linesAsync("e2e/repo-a", "report.cs");
        var added = await linesAsync("e2e/repo-a", "new.cs");

        Assert.Equal(["@@ -1,3 +1,3 @@", " one", "-two", "+TWO", " three"], strings(changed.GetProperty("lines")));
        Assert.False(changed.GetProperty("tooBig").GetBoolean());
        Assert.Equal(["+a", "+b"], strings(added.GetProperty("lines")));
    }

    /// <summary>Eval 12: a name not in the list gets 404, whatever it points at.</summary>
    [Theory]
    [InlineData("same.cs")] // tracked, unchanged
    [InlineData("../outside.txt")]
    [InlineData("REPORT.CS")]
    [InlineData("*.cs")]
    [InlineData("")]
    public async Task A_file_not_in_the_list_gets_404(string path)
    {
        var folder = repoWith(("report.cs", "one\n"), ("same.cs", "same\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "two\n");
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "secret\n");
        await sessionInAsync("s-1", folder);

        using var response = await getAsync($"/api/ops/diff/file?session=s-1&path={Uri.EscapeDataString(path)}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Eval 12: the page names a session, never a folder; a folder it sends is ignored.</summary>
    [Fact]
    public async Task The_page_cannot_name_a_folder()
    {
        var mine = repoWith(("mine.cs", "one\n"));
        File.WriteAllText(Path.Combine(mine, "mine.cs"), "two\n");
        var other = repoWith(("other.cs", "one\n"));
        File.WriteAllText(Path.Combine(other, "other.cs"), "two\n");
        await sessionInAsync("s-1", mine);
        var query = $"folder={Uri.EscapeDataString(other)}&cwd={Uri.EscapeDataString(other)}";

        using var files = await getAsync($"/api/ops/diff?session=s-1&{query}");
        using var lines = await getAsync($"/api/ops/diff/file?session=s-1&path=other.cs&{query}");
        using var unknown = await getAsync($"/api/ops/diff?session=no-such-session&{query}");

        Assert.Equal(["mine.cs +1 -1 tracked"], (await jsonOf(files)).GetProperty("files").EnumerateArray().Select(describe).ToArray());
        Assert.Equal(HttpStatusCode.NotFound, lines.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>Eval 12: a folder that isn't a git work tree gives No diff, and has no files to read.</summary>
    [Fact]
    public async Task A_folder_that_is_not_a_git_work_tree_gives_no_diff()
    {
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(plain, "notes.txt"), "hello\n");
        await sessionInAsync("s-plain", plain);
        await sessionInAsync("s-gone", Path.Combine(_root, "not-there"));

        foreach (var session in new[] { "s-plain", "s-gone" })
        {
            var diff = await filesAsync(session);
            Assert.Equal("noDiff", diff.GetProperty("status").GetString());
            Assert.Empty(diff.GetProperty("files").EnumerateArray());
            using var lines = await getAsync($"/api/ops/diff/file?session={session}&path=notes.txt");
            Assert.Equal(HttpStatusCode.NotFound, lines.StatusCode);
        }
    }

    /// <summary>Eval 12: output stops at 1,500 lines, marked too big; so does a list of more files than that.</summary>
    [Fact]
    public async Task Output_stops_at_1500_lines_with_a_too_big_marker()
    {
        var folder = repoWith(("big.txt", "start\n"));
        File.WriteAllText(Path.Combine(folder, "big.txt"), "start\n" + string.Concat(Enumerable.Range(1, 2000).Select(index => $"line {index}\n")));
        File.WriteAllText(Path.Combine(folder, "big-new.txt"), string.Concat(Enumerable.Range(1, 2000).Select(index => $"new {index}\n")));
        var many = Path.Combine(folder, "many");
        Directory.CreateDirectory(many);
        foreach (var index in Enumerable.Range(1, 1600))
            File.WriteAllText(Path.Combine(many, $"{index:0000}.txt"), "x\n");
        await sessionInAsync("s-1", folder);

        var changed = await linesAsync("s-1", "big.txt");
        var added = await linesAsync("s-1", "big-new.txt");
        var files = await filesAsync("s-1");

        Assert.Equal(1500, changed.GetProperty("lines").GetArrayLength());
        Assert.True(changed.GetProperty("tooBig").GetBoolean());
        Assert.Equal("+line 1498", changed.GetProperty("lines")[1499].GetString());
        Assert.Equal(1500, added.GetProperty("lines").GetArrayLength());
        Assert.True(added.GetProperty("tooBig").GetBoolean());
        Assert.Equal(1500, files.GetProperty("files").GetArrayLength());
        Assert.True(files.GetProperty("tooBig").GetBoolean());
        // Its counts are whole, even when its lines are cut.
        Assert.Equal("big-new.txt +2000 -0 untracked", describe(files.GetProperty("files")[0]));
    }

    /// <summary>Eval 11 (diff): both diff APIs refuse a request from another site, or one that can't say where it came from.</summary>
    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    [InlineData("none")]
    [InlineData(null)]
    public async Task The_diff_apis_refuse_cross_origin_requests(string? site)
    {
        var folder = repoWith(("report.cs", "one\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "two\n");
        await sessionInAsync("s-1", folder);

        foreach (var path in new[] { "/api/ops/diff?session=s-1", "/api/ops/diff/file?session=s-1&path=report.cs" })
        {
            using var response = await _server.GetAsync(path, configure: request =>
            {
                if (site is not null)
                    request.Headers.Add("Sec-Fetch-Site", site);
            });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var fromOrigin = await _server.GetAsync(path, configure: request => request.Headers.Add("Origin", "https://evil.example"));
            Assert.Equal(HttpStatusCode.Forbidden, fromOrigin.StatusCode);
        }
    }

    /// <summary>
    /// No git command that writes runs: only diff-index and ls-files, and the repo, its index included, is byte for byte
    /// as it was, even with a file whose timestamps changed (which the porcelain git diff would refresh the index for).
    /// </summary>
    [Fact]
    public async Task Reading_a_diff_runs_only_git_that_reads_and_changes_nothing_in_the_repo()
    {
        var git = new RecordingGit();
        await using var server = new RunningServerScope(new RunningServer { Configure = builder => builder.Services.AddSingleton<IGitRunner>(git) });
        var folder = repoWith(("report.cs", "one\n"), ("touched.cs", "same\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "two\n");
        File.WriteAllText(Path.Combine(folder, "new.cs"), "new\n");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "touched.cs"), DateTime.UtcNow.AddMinutes(5));
        var payload = SessionEvents.Event("UserPromptSubmit", "s-1", Repo, "issue-47");
        payload["cwd"] = folder;
        using (await SessionEvents.PostAsync(server.Server, payload)) { }
        var before = snapshot(folder);

        foreach (var path in new[] { "/api/ops/diff?session=s-1", "/api/ops/diff/file?session=s-1&path=report.cs", "/api/ops/diff/file?session=s-1&path=new.cs" })
        {
            using var response = await server.Server.GetAsync(path, configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(before, snapshot(folder));
        Assert.NotEmpty(git.Commands);
        Assert.All(git.Commands, command => Assert.Contains(command[0], new[] { "rev-parse", "diff-index", "ls-files" }));
    }

    /// <summary>A repo with no commit yet has no HEAD to diff against: No diff, its untracked files or not.</summary>
    [Fact]
    public async Task A_repo_with_no_commit_yet_gives_no_diff()
    {
        var folder = Path.Combine(_root, "unborn");
        Directory.CreateDirectory(folder);
        TestRepos.Git(folder, "init", "-b", "main");
        File.WriteAllText(Path.Combine(folder, "new.cs"), "a\n");
        await sessionInAsync("s-1", folder);

        var diff = await filesAsync("s-1");

        Assert.Equal("noDiff", diff.GetProperty("status").GetString());
        Assert.Empty(diff.GetProperty("files").EnumerateArray());
    }

    /// <summary>
    /// A repo git refuses to read (here a corrupt index) is "couldn't read", never No diff: that card is what Mike checks
    /// before saying Commit it, and "nothing changed" would be a lie.
    /// </summary>
    [Fact]
    public async Task A_repo_git_refuses_is_couldn_t_read_not_no_diff()
    {
        var folder = repoWith(("report.cs", "one\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "two\n");
        File.WriteAllText(Path.Combine(folder, ".git", "index"), "not an index");
        await sessionInAsync("s-1", folder);

        using var files = await getAsync("/api/ops/diff?session=s-1");
        using var lines = await getAsync("/api/ops/diff/file?session=s-1&path=report.cs");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, files.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, lines.StatusCode);
    }

    /// <summary>A patch far past 1,500 lines is cut as git prints it: git is stopped, its whole output never held.</summary>
    [Fact]
    public async Task A_huge_patch_is_cut_while_git_prints_it_and_git_is_stopped()
    {
        var git = new RecordingGit();
        await using var server = new RunningServerScope(new RunningServer { Configure = builder => builder.Services.AddSingleton<IGitRunner>(git) });
        var folder = repoWith(("big.txt", "start\n"));
        File.WriteAllText(Path.Combine(folder, "big.txt"), "start\n" + string.Concat(Enumerable.Range(1, 200_000).Select(index => $"line {index}\n")));
        await sessionInAsync(server.Server, "s-1", folder);

        var lines = await jsonOf(await server.Server.GetAsync("/api/ops/diff/file?session=s-1&path=big.txt", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin")));

        Assert.Equal(1500, lines.GetProperty("lines").GetArrayLength());
        Assert.True(lines.GetProperty("tooBig").GetBoolean());
        var patch = Assert.Single(git.Reads, read => read.Args.Contains("-p"));
        Assert.True(patch.Result.Stopped);
        Assert.InRange(patch.Result.Records.Count, 1501, 1600);
    }

    /// <summary>
    /// The real runner reads git's output as it prints: past its byte limit it stops git with only about that much read,
    /// where reading it all and then splitting would hold every line.
    /// </summary>
    [Fact]
    public async Task The_real_runner_stops_git_at_its_byte_limit_while_it_prints()
    {
        var folder = repoWith(("big.txt", "start\n"));
        File.WriteAllText(Path.Combine(folder, "big.txt"), "start\n" + string.Concat(Enumerable.Range(1, 200_000).Select(index => $"line {index}\n")));

        var read = await new GitRunner().ReadRecordsAsync(
            folder, ["diff-index", "-p", "--no-color", "HEAD", "--", "big.txt"],
            new GitRecordOptions('\n', int.MaxValue, MaxBytes: 64 * 1024), CancellationToken.None);

        Assert.True(read.Stopped);
        Assert.InRange(read.Records.Count, 1, 20_000);
    }

    /// <summary>A changed line of 50,000 characters comes back clipped to 2,000 with "…", and the file is too big.</summary>
    [Fact]
    public async Task A_very_long_changed_line_is_clipped_and_marks_the_file_too_big()
    {
        var folder = repoWith(("wide.txt", "one\n"));
        File.WriteAllText(Path.Combine(folder, "wide.txt"), new string('x', 50_000) + "\n");
        await sessionInAsync("s-1", folder);

        var lines = await linesAsync("s-1", "wide.txt");

        var shown = strings(lines.GetProperty("lines"));
        Assert.Equal(["@@ -1 +1 @@", "-one", "+" + new string('x', 1999) + "…"], shown);
        Assert.True(lines.GetProperty("tooBig").GetBoolean());
    }

    /// <summary>An untracked file of one 50,000-character line, no newline: clipped to 2,000 with "…", and too big.</summary>
    [Fact]
    public async Task A_very_long_untracked_line_is_clipped_and_marks_the_file_too_big()
    {
        var folder = repoWith(("report.cs", "one\n"));
        File.WriteAllText(Path.Combine(folder, "wide.txt"), new string('x', 50_000));
        await sessionInAsync("s-1", folder);

        var files = await filesAsync("s-1");
        var lines = await linesAsync("s-1", "wide.txt");

        Assert.Contains("wide.txt +1 -0 untracked", files.GetProperty("files").EnumerateArray().Select(describe));
        Assert.Equal(["+" + new string('x', 2000) + "…"], strings(lines.GetProperty("lines")));
        Assert.True(lines.GetProperty("tooBig").GetBoolean());
    }

    /// <summary>
    /// Counting untracked files has a deadline: past it the list still comes back, the files not yet counted marked too
    /// big with no counts.
    /// </summary>
    [Fact]
    public async Task Untracked_files_not_counted_by_the_deadline_come_back_too_big()
    {
        await using var server = new RunningServerScope(new RunningServer { Configure = builder => builder.Configuration["Wren:Diffs:CountDeadline"] = "00:00:00.001" });
        var folder = repoWith(("report.cs", "one\n"));
        var many = Path.Combine(folder, "many");
        Directory.CreateDirectory(many);
        foreach (var index in Enumerable.Range(1, 400))
            File.WriteAllText(Path.Combine(many, $"{index:000}.txt"), "x\n");
        await sessionInAsync(server.Server, "s-1", folder);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var files = (await jsonOf(await server.Server.GetAsync("/api/ops/diff?session=s-1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"))))
            .GetProperty("files").EnumerateArray().ToList();
        clock.Stop();

        Assert.Equal(400, files.Count);
        Assert.Contains(files, file => file.GetProperty("tooBig").GetBoolean());
        Assert.All(files, file => Assert.True(
            file.GetProperty("tooBig").GetBoolean() ? file.GetProperty("added").GetInt32() == 0 : file.GetProperty("added").GetInt32() == 1));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    /// <summary>
    /// A clean filter .gitattributes names (as git-lfs is) never runs: it is a program, and git-lfs writes under .git.
    /// </summary>
    [Fact]
    public async Task A_repo_s_clean_filter_never_runs()
    {
        var folder = repoWith(("report.txt", "one\n"));
        TestRepos.Git(folder, "config", "filter.marker.clean", "touch ran-clean-filter && cat");
        File.WriteAllText(Path.Combine(folder, ".gitattributes"), "*.txt filter=marker\n");
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        await sessionInAsync("s-1", folder);

        var files = await filesAsync("s-1");
        var lines = await linesAsync("s-1", "report.txt");

        Assert.Contains("report.txt +1 -1 tracked", files.GetProperty("files").EnumerateArray().Select(describe));
        Assert.Equal(["@@ -1 +1 @@", "-one", "+two"], strings(lines.GetProperty("lines")));
        Assert.False(File.Exists(Path.Combine(folder, "ran-clean-filter")));
    }

    /// <summary>
    /// Nor does one named outside .gitattributes: in the repo's own .git/info/attributes (here through a macro, with a
    /// name -c can't spell, and required so a filter left half off would fail the diff), or in an attributes file the
    /// repo's .git/config points core.attributesFile at.
    /// </summary>
    [Theory]
    [InlineData("info/attributes")]
    [InlineData("core.attributesFile")]
    public async Task A_clean_filter_named_outside_gitattributes_never_runs(string where)
    {
        var folder = repoWith(("report.txt", "one\n"));
        TestRepos.Git(folder, "config", "filter.mark=er.clean", "touch ran-clean-filter && cat");
        TestRepos.Git(folder, "config", "filter.mark=er.process", "touch ran-clean-filter && cat");
        TestRepos.Git(folder, "config", "filter.mark=er.required", "true");
        const string Attributes = "[attr]marked filter=mark=er\n*.txt marked\n";
        if (where == "info/attributes")
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git", "info"));
            File.WriteAllText(Path.Combine(folder, ".git", "info", "attributes"), Attributes);
        }
        else
        {
            var file = Path.Combine(_root, $"attributes-{Guid.NewGuid():N}");
            File.WriteAllText(file, Attributes);
            TestRepos.Git(folder, "config", "core.attributesFile", file.Replace('\\', '/'));
        }
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        await sessionInAsync("s-1", folder);

        var files = await filesAsync("s-1");
        var lines = await linesAsync("s-1", "report.txt");

        Assert.Contains("report.txt +1 -1 tracked", files.GetProperty("files").EnumerateArray().Select(describe));
        Assert.Equal(["@@ -1 +1 @@", "-one", "+two"], strings(lines.GetProperty("lines")));
        Assert.False(File.Exists(Path.Combine(folder, "ran-clean-filter")));
    }

    /// <summary>
    /// The Local git poll's status hashes a tracked file whose stat no longer matches the index, which would run a clean
    /// filter too: none runs, wherever the attribute that names it is (.gitattributes, info/attributes or a
    /// core.attributesFile the repo's .git/config sets), and the file still counts as changed.
    /// </summary>
    [Theory]
    [InlineData(".gitattributes")]
    [InlineData("info/attributes")]
    [InlineData("core.attributesFile")]
    public async Task Status_never_runs_a_clean_filter(string where)
    {
        var folder = repoWith(("report.txt", "one\n"));
        TestRepos.Git(folder, "config", "filter.marker.clean", "touch ran-clean-filter && cat");
        TestRepos.Git(folder, "config", "filter.marker.process", "touch ran-clean-filter && cat");
        TestRepos.Git(folder, "config", "filter.marker.required", "true");
        const string Attributes = "*.txt filter=marker\n";
        switch (where)
        {
            case ".gitattributes":
                File.WriteAllText(Path.Combine(folder, ".gitattributes"), Attributes);
                break;
            case "info/attributes":
                Directory.CreateDirectory(Path.Combine(folder, ".git", "info"));
                File.WriteAllText(Path.Combine(folder, ".git", "info", "attributes"), Attributes);
                break;
            default:
                var file = Path.Combine(_root, $"attributes-{Guid.NewGuid():N}");
                File.WriteAllText(file, Attributes);
                TestRepos.Git(folder, "config", "core.attributesFile", file.Replace('\\', '/'));
                break;
        }
        // The same size, so only hashing it tells git it changed.
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "report.txt"), DateTime.UtcNow.AddMinutes(1));

        var status = await new GitRunner().RunAsync(folder, ["status", "--porcelain=v1", "-z", "--untracked-files=normal"], CancellationToken.None);

        Assert.Contains(" M report.txt", status.Split('\0'));
        Assert.False(File.Exists(Path.Combine(folder, "ran-clean-filter")));
    }

    /// <summary>
    /// Status and diff-index in a superproject would start a child git in each checked-out submodule, which reads the
    /// submodule's own git dir, wherever that is, and runs any filter named there. Wren ignores what's uncommitted inside
    /// a submodule, so no child git starts and no filter runs, whatever the layout. The same steps through plain git
    /// do run the filter, so the setup can fail.
    /// </summary>
    [Theory]
    [InlineData("absorbed")]
    [InlineData("its own .git folder")]
    public async Task Status_and_diff_never_run_a_submodule_s_clean_filter(string layout)
    {
        var sub = repoWith(("f.txt", "one\n"));
        var folder = repoWith(("readme.txt", "top\n"));
        var inner = Path.Combine(folder, "sub");
        string gitDir;
        if (layout == "absorbed")
        {
            TestRepos.Git(folder, "-c", "protocol.file.allow=always", "submodule", "add", sub.Replace('\\', '/'), "sub");
            gitDir = Path.Combine(folder, ".git", "modules", "sub");
        }
        else
        {
            TestRepos.Git(folder, "clone", "-q", sub.Replace('\\', '/'), "sub");
            TestRepos.Git(folder, "add", "sub");
            gitDir = Path.Combine(inner, ".git");
        }
        TestRepos.Git(folder, "commit", "-m", "Add the submodule");
        // The clone took the machine's core.autocrlf; without it the file on disk is the 4 bytes git has.
        TestRepos.Git(inner, "config", "core.autocrlf", "false");
        File.Delete(Path.Combine(inner, "f.txt"));
        TestRepos.Git(inner, "checkout", "--", "f.txt");
        // A clean filter only: a process filter has to speak git's protocol, so the control's plain git would fail.
        TestRepos.Git(inner, "config", "filter.marker.clean", "touch ran-clean-filter && cat");
        Directory.CreateDirectory(Path.Combine(gitDir, "info"));
        File.WriteAllText(Path.Combine(gitDir, "info", "attributes"), "*.txt filter=marker\n");
        // The same size, so only hashing it tells git it changed.
        Assert.Equal(4, new FileInfo(Path.Combine(inner, "f.txt")).Length);
        File.WriteAllText(Path.Combine(inner, "f.txt"), "two\n");
        File.SetLastWriteTimeUtc(Path.Combine(inner, "f.txt"), DateTime.UtcNow.AddMinutes(1));
        var marker = Path.Combine(inner, "ran-clean-filter");

        var git = new GitRunner();
        var status = await git.RunAsync(folder, ["status", "--porcelain=v1", "-z", "--untracked-files=normal"], CancellationToken.None);
        await git.RunAsync(folder, ["diff-index", "--numstat", "-z", "HEAD"], CancellationToken.None);

        Assert.DoesNotContain(" M sub", status.Split('\0'));
        Assert.False(File.Exists(marker));
        Assert.False(File.Exists(Path.Combine(folder, "ran-clean-filter")));
        // The control: plain git hashes the file in the submodule and runs the filter.
        TestRepos.Git(folder, "status");
        Assert.True(File.Exists(marker));
    }

    /// <summary>
    /// A filter name whose bytes aren't UTF-8 can't be passed to git exactly, so it couldn't be turned off: nothing is
    /// read, rather than a lookalike name turned off and the real one left to run.
    /// </summary>
    [Fact]
    public async Task A_filter_name_that_isn_t_utf8_is_couldn_t_read()
    {
        var folder = repoWith(("report.txt", "one\n"));
        Directory.CreateDirectory(Path.Combine(folder, ".git", "info"));
        File.WriteAllBytes(Path.Combine(folder, ".git", "info", "attributes"), [.. "*.txt filter=a"u8, 0xFF, .. "b\n"u8]);
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        await sessionInAsync("s-1", folder);

        using var files = await getAsync("/api/ops/diff?session=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, files.StatusCode);
    }

    /// <summary>A filter name holding a control character couldn't be turned off, so nothing is read.</summary>
    [Fact]
    public async Task A_filter_name_with_a_control_character_is_couldn_t_read()
    {
        var folder = repoWith(("report.txt", "one\n"));
        Directory.CreateDirectory(Path.Combine(folder, ".git", "info"));
        File.WriteAllText(Path.Combine(folder, ".git", "info", "attributes"), "*.txt filter=a\u0001b\n");
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        await sessionInAsync("s-1", folder);

        using var files = await getAsync("/api/ops/diff?session=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, files.StatusCode);
    }

    /// <summary>
    /// A .git/info/attributes Wren can't read (here a folder) can't be checked for filters, so the diff isn't read:
    /// "couldn't read", never No diff or a diff read with a filter left on.
    /// </summary>
    [Fact]
    public async Task An_unreadable_info_attributes_is_couldn_t_read()
    {
        var folder = repoWith(("report.txt", "one\n"));
        // A folder where the file should be: git skips it, Wren can't read it.
        Directory.CreateDirectory(Path.Combine(folder, ".git", "info", "attributes"));
        File.WriteAllText(Path.Combine(folder, "report.txt"), "two\n");
        await sessionInAsync("s-1", folder);

        using var files = await getAsync("/api/ops/diff?session=s-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, files.StatusCode);
    }

    /// <summary>
    /// An untracked link shows its link text, as git records a link, never the file it points at outside the work tree.
    /// Passes without checking where this PC won't let a test make a link (Windows without Developer Mode).
    /// </summary>
    [Fact]
    public async Task An_untracked_link_shows_its_link_text_never_what_it_points_at()
    {
        var folder = repoWith(("report.cs", "one\n"));
        var secret = Path.Combine(_root, "secret.txt");
        File.WriteAllText(secret, "the secret\n");
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, "notes.txt"), secret);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
        await sessionInAsync("s-1", folder);

        var lines = await linesAsync("s-1", "notes.txt");

        Assert.Equal(["+" + secret], strings(lines.GetProperty("lines")));
    }

    /// <summary>An untracked file past 8 MB isn't read whole: it is listed as too big, and its lines are cut.</summary>
    [Fact]
    public async Task An_untracked_file_past_8_MB_is_too_big_to_count()
    {
        var folder = repoWith(("report.cs", "one\n"));
        var line = new string('x', 1023) + "\n";
        File.WriteAllText(Path.Combine(folder, "huge.log"), string.Concat(Enumerable.Repeat(line, 9 * 1024)));
        await sessionInAsync("s-1", folder);

        var files = await filesAsync("s-1");
        var lines = await linesAsync("s-1", "huge.log");

        var huge = files.GetProperty("files").EnumerateArray().Single(file => file.GetProperty("path").GetString() == "huge.log");
        Assert.True(huge.GetProperty("tooBig").GetBoolean());
        Assert.Equal(0, huge.GetProperty("added").GetInt32());
        Assert.True(lines.GetProperty("tooBig").GetBoolean());
        Assert.Equal(1500, lines.GetProperty("lines").GetArrayLength());
    }

    /// <summary>The folder a session reported from is saved with the board, so its diff still reads after a restart.</summary>
    [Fact]
    public async Task A_session_s_folder_survives_a_restart()
    {
        var dataFolder = RunningServer.NewDataFolder();
        var folder = repoWith(("report.cs", "one\n"));
        File.WriteAllText(Path.Combine(folder, "report.cs"), "two\n");
        await using (var first = new RunningServerScope(new RunningServer { DataFolder = dataFolder, KeepDataFolder = true }))
        {
            var payload = SessionEvents.Event("UserPromptSubmit", "s-1", Repo, "issue-47");
            payload["cwd"] = folder;
            using (await SessionEvents.PostAsync(first.Server, payload)) { }
        }

        await using var second = new RunningServerScope(new RunningServer { DataFolder = dataFolder });
        using var response = await second.Server.GetAsync("/api/ops/diff?session=s-1", configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(["report.cs +1 -1 tracked"], (await jsonOf(response)).GetProperty("files").EnumerateArray().Select(describe).ToArray());
    }

    /// <summary>Test mode: a simulated session gets the simulated diff, with an untracked file and one too big to show, and no git runs.</summary>
    [Fact]
    public async Task A_simulated_session_gets_the_simulated_diff()
    {
        var git = new RecordingGit();
        await using var server = new RunningServerScope(new RunningServer { Configure = builder => builder.Services.AddSingleton<IGitRunner>(git) });
        using (var on = await sendAsync(server.Server, HttpMethod.Put, "/api/test/mode", new { on = true }))
            Assert.True(on.IsSuccessStatusCode);
        using (var started = await sendAsync(server.Server, HttpMethod.Post, "/api/test/events", new { id = "session-start" }))
            Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);

        var files = await jsonOf(await sendAsync(server.Server, HttpMethod.Get, "/api/ops/diff?session=sim-0001"));
        var listed = files.GetProperty("files").EnumerateArray().Select(describe).ToArray();
        var big = await jsonOf(await sendAsync(server.Server, HttpMethod.Get, "/api/ops/diff/file?session=sim-0001&path=tests%2FFixtures%2Flow-stock-sample.json"));
        var small = await jsonOf(await sendAsync(server.Server, HttpMethod.Get, "/api/ops/diff/file?session=sim-0001&path=web%2Fsrc%2FAdminDashboard.tsx"));
        using var missing = await sendAsync(server.Server, HttpMethod.Get, "/api/ops/diff/file?session=sim-0001&path=nope.cs");

        Assert.Equal("ok", files.GetProperty("status").GetString());
        Assert.Equal(
            ["src/Reports/LowStockReport.cs +6 -3 tracked", "src/Reports/LowStockReportQuery.cs +4 -0 untracked", "tests/Fixtures/low-stock-sample.json +1902 -0 untracked", "web/src/AdminDashboard.tsx +3 -1 tracked"],
            listed);
        Assert.Equal(1500, big.GetProperty("lines").GetArrayLength());
        Assert.True(big.GetProperty("tooBig").GetBoolean());
        Assert.Equal("@@ -40,6 +40,8 @@ export function AdminDashboard() {", small.GetProperty("lines")[0].GetString());
        Assert.False(small.GetProperty("tooBig").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(git.Commands);
    }

    private static async Task<HttpResponseMessage> sendAsync(RunningServer server, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{server.Port}{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (body is not null)
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return await server.SendAsync(request);
    }

    // Every file under the folder, .git included, with its bytes' hash and write time.
    private static string[] snapshot(string folder) =>
    [
        .. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => $"{file}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))}|{File.GetLastWriteTimeUtc(file).Ticks}"),
    ];

    /// <summary>The real git, recording each command it is asked to run.</summary>
    private sealed class RecordingGit : IGitRunner
    {
        private readonly GitRunner _git = new();

        public System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<string>> Commands { get; } = new();

        /// <summary>Each streamed read, with what came back.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<(IReadOnlyList<string> Args, GitRecords Result)> Reads { get; } = new();

        public Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken)
        {
            Commands.Enqueue(args);
            return _git.RunAsync(folder, args, cancellationToken);
        }

        public async Task<GitRecords> ReadRecordsAsync(string folder, IReadOnlyList<string> args, GitRecordOptions options, CancellationToken cancellationToken)
        {
            Commands.Enqueue(args);
            var result = await _git.ReadRecordsAsync(folder, args, options, cancellationToken);
            Reads.Enqueue((args, result));
            return result;
        }
    }

    /// <summary>Starts a second host for one test and stops it after.</summary>
    private sealed class RunningServerScope : IAsyncDisposable
    {
        public RunningServerScope(RunningServer server)
        {
            Server = server;
            server.InitializeAsync().GetAwaiter().GetResult();
        }

        public RunningServer Server { get; }

        public ValueTask DisposeAsync() => new(Server.DisposeAsync());
    }

    // A git repo in its own folder with one commit of these files.
    private string repoWith(params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        TestRepos.Git(folder, "init", "-b", "main");
        TestRepos.Git(folder, "config", "core.autocrlf", "false");
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllText(Path.Combine(folder, path), text);
        }
        TestRepos.Git(folder, "add", "-A");
        TestRepos.Git(folder, "commit", "--allow-empty", "-m", "first");
        return folder;
    }

    // A session on the board whose hook events report from this folder.
    private Task sessionInAsync(string sessionId, string cwd) => sessionInAsync(_server, sessionId, cwd);

    private static async Task sessionInAsync(RunningServer server, string sessionId, string cwd)
    {
        var payload = SessionEvents.Event("UserPromptSubmit", sessionId, Repo, "issue-47", new { prompt = "Build it" });
        payload["cwd"] = cwd;
        using var response = await SessionEvents.PostAsync(server, payload);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static string describe(JsonElement file) =>
        $"{file.GetProperty("path").GetString()} +{file.GetProperty("added").GetInt32()} -{file.GetProperty("removed").GetInt32()} "
        + (file.GetProperty("untracked").GetBoolean() ? "untracked" : "tracked");

    private static string[] strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString()!)];

    private async Task<JsonElement> filesAsync(string sessionId)
    {
        using var response = await getAsync($"/api/ops/diff?session={Uri.EscapeDataString(sessionId)}");
        return await jsonOf(response);
    }

    private async Task<JsonElement> linesAsync(string sessionId, string path)
    {
        using var response = await getAsync($"/api/ops/diff/file?session={Uri.EscapeDataString(sessionId)}&path={Uri.EscapeDataString(path)}");
        return await jsonOf(response);
    }

    private static async Task<JsonElement> jsonOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    // A GET as Wren's own page sends it.
    private Task<HttpResponseMessage> getAsync(string path) =>
        _server.GetAsync(path, configure: request => request.Headers.Add("Sec-Fetch-Site", "same-origin"));
}
