using System.Diagnostics;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// The real hook script (hooks/ops_hook.py), run with Python the way Claude Code runs it: a payload on stdin, in
/// a temporary git repo with a known origin remote, against the running host.
/// </summary>
public sealed class HookScriptTests : IAsyncLifetime
{
    private readonly RunningServer _server = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wren-hook-tests", Guid.NewGuid().ToString("N"));

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        await _server.InitializeAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        deleteFolder(_root);
    }

    /// <summary>A prompt in a git repo puts the session on the board under owner/name and its branch.</summary>
    [Theory]
    [InlineData("https://github.com/acme/widgets.git")]
    [InlineData("git@github.com:acme/widgets.git")]
    [InlineData("ssh://git@github.com/acme/widgets")]
    public async Task A_session_in_a_git_repo_shows_under_its_repo_and_branch(string origin)
    {
        var repo = await newRepoAsync(origin, "issue-12-hook");

        var run = await runHookAsync(payload("hook-1", repo), _server.Port);

        Assert.Equal(0, run.ExitCode);
        var session = await onlySessionAsync("acme/widgets");
        Assert.Equal("hook-1", session.GetProperty("id").GetString());
        Assert.Equal("issue-12-hook", session.GetProperty("branch").GetString());
        Assert.Equal(12, session.GetProperty("issue").GetInt32());
        Assert.Equal("working", session.GetProperty("state").GetString());
    }

    /// <summary>A session in a worktree, wherever it lives and whatever it's called, lands under the same repo.</summary>
    [Fact]
    public async Task A_session_in_a_worktree_lands_under_the_same_repo()
    {
        var repo = await newRepoAsync("https://github.com/acme/widgets.git", "main");
        await gitAsync(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-m", "start");
        var worktree = Path.Combine(_root, "elsewhere", "odd-name");
        await gitAsync(repo, "worktree", "add", "-b", "side-work", worktree);

        var run = await runHookAsync(payload("hook-wt", worktree), _server.Port);

        Assert.Equal(0, run.ExitCode);
        var session = await onlySessionAsync("acme/widgets");
        Assert.Equal("side-work", session.GetProperty("branch").GetString());
    }

    /// <summary>A folder that isn't a git repo sends nothing, and the script still exits successfully.</summary>
    [Fact]
    public async Task A_folder_that_is_not_a_git_repo_sends_nothing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "scratch")).FullName;

        var run = await runHookAsync(payload("hook-none", folder), _server.Port);

        Assert.Equal(0, run.ExitCode);
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>With Wren not running, the script exits successfully within about a second.</summary>
    [Fact]
    public async Task With_wren_not_running_the_script_exits_quickly_and_successfully()
    {
        var repo = await newRepoAsync("https://github.com/acme/widgets.git", "main");
        var nothingListening = RunningServer.FreePort();

        var run = await runHookAsync(payload("hook-off", repo), nothingListening);

        Assert.Equal(0, run.ExitCode);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
    }

    /// <summary>A malformed payload doesn't make the script fail.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("")]
    public async Task A_malformed_payload_does_not_fail_the_script(string stdin)
    {
        var run = await runHookAsync(stdin, _server.Port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Error);
    }

    private static string payload(string sessionId, string cwd) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["session_id"] = sessionId,
        ["transcript_path"] = Path.Combine(cwd, $"{sessionId}.jsonl"),
        ["cwd"] = cwd,
        ["permission_mode"] = "default",
        ["hook_event_name"] = "UserPromptSubmit",
        ["prompt"] = "Implement issue 12 — with a dash",
    });

    private async Task<JsonElement> onlySessionAsync(string repo)
    {
        await using var stream = await BoardStream.OpenAsync(_server);
        var row = Assert.Single((await stream.NextBoardAsync()).GetProperty("repos").EnumerateArray());
        Assert.Equal(repo, row.GetProperty("repo").GetString());
        return Assert.Single(row.GetProperty("sessions").EnumerateArray());
    }

    private async Task<string> newRepoAsync(string origin, string branch)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N")[..8])).FullName;
        await gitAsync(folder, "init", "-q", "-b", branch);
        await gitAsync(folder, "remote", "add", "origin", origin);
        return folder;
    }

    private static async Task gitAsync(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}");
    }

    private static async Task<HookRun> runHookAsync(string stdin, int port)
    {
        var start = new ProcessStartInfo("python")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(scriptPath());
        start.Environment["WREN_PORT"] = port.ToString();

        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        await process.StandardInput.BaseStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(stdin));
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await process.WaitForExitAsync(timeout.Token);
        return new HookRun(process.ExitCode, clock.Elapsed, await error);
    }

    // The script in the repo, found by walking up from this source file to the solution, so it works wherever
    // the tests are built.
    private static string scriptPath([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        for (var folder = new FileInfo(sourceFile).Directory; folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Wren.slnx")))
                return Path.Combine(folder.FullName, "hooks", "ops_hook.py");
        }
        throw new InvalidOperationException("Couldn't find the repo root.");
    }

    // Git marks object files read-only, which Directory.Delete refuses.
    private static void deleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private sealed record HookRun(int ExitCode, TimeSpan Elapsed, string Error);
}
