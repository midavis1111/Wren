using System.Net;
using System.Net.Sockets;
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
        HookRunner.DeleteFolder(_root);
    }

    /// <summary>A prompt in a git repo puts the session on the board under owner/name and its branch.</summary>
    [Theory]
    [InlineData("https://github.com/acme/widgets.git")]
    [InlineData("git@github.com:acme/widgets.git")]
    [InlineData("ssh://git@github.com/acme/widgets")]
    public async Task A_session_in_a_git_repo_shows_under_its_repo_and_branch(string origin)
    {
        var repo = await HookRunner.NewRepoAsync(_root, origin, "issue-12-hook");

        var run = await HookRunner.RunAsync(payload("hook-1", repo), _server.Port);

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
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");
        await HookRunner.GitAsync(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--allow-empty", "-m", "start");
        var worktree = Path.Combine(_root, "elsewhere", "odd-name");
        await HookRunner.GitAsync(repo, "worktree", "add", "-b", "side-work", worktree);

        var run = await HookRunner.RunAsync(payload("hook-wt", worktree), _server.Port);

        Assert.Equal(0, run.ExitCode);
        var session = await onlySessionAsync("acme/widgets");
        Assert.Equal("side-work", session.GetProperty("branch").GetString());
    }

    /// <summary>A folder that isn't a git repo sends nothing, and the script still exits successfully.</summary>
    [Fact]
    public async Task A_folder_that_is_not_a_git_repo_sends_nothing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "scratch")).FullName;

        var run = await HookRunner.RunAsync(payload("hook-none", folder), _server.Port);

        Assert.Equal(0, run.ExitCode);
        await using var stream = await BoardStream.OpenAsync(_server);
        Assert.Empty(BoardStream.Sessions(await stream.NextBoardAsync()));
    }

    /// <summary>With Wren not running, the script exits successfully within about a second.</summary>
    [Fact]
    public async Task With_wren_not_running_the_script_exits_quickly_and_successfully()
    {
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");
        var nothingListening = RunningServer.FreePort();

        var run = await HookRunner.RunAsync(payload("hook-off", repo), nothingListening);

        Assert.Equal(0, run.ExitCode);
        Assert.True(run.Elapsed < TimeSpan.FromSeconds(2), $"Took {run.Elapsed}.");
    }

    /// <summary>
    /// A Wren that takes the connection but never answers (stopped in a debugger, stuck on a lock or a slow save) costs a
    /// waiting event about a second, not its whole wait: with no status line in time, the hook prints nothing and exits
    /// 0, as with Wren off, over the one connection, never falling back to posting the event.
    /// </summary>
    [Theory]
    [InlineData("PermissionRequest")]
    [InlineData("Stop")]
    public async Task A_wren_that_never_answers_costs_the_hook_about_a_second(string hookEventName)
    {
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");
        var waiting = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "hook-hung",
            ["transcript_path"] = Path.Combine(repo, "hook-hung.jsonl"),
            ["cwd"] = repo,
            ["permission_mode"] = "default",
            ["hook_event_name"] = hookEventName,
            ["tool_name"] = "Bash",
            ["tool_input"] = new { command = "git push" },
            ["stop_hook_active"] = false,
            ["last_assistant_message"] = "Shall I push it?",
        });
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var accepted = new List<TcpClient>();
        var accepting = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    lock (accepted)
                        accepted.Add(client);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        });

        try
        {
            var run = await HookRunner.RunAsync(waiting, port, TimeSpan.FromSeconds(10));

            Assert.Equal(0, run.ExitCode);
            Assert.Equal("", run.Output);
            Assert.True(run.Elapsed < TimeSpan.FromSeconds(2.5), $"Took {run.Elapsed}.");
        }
        finally
        {
            await stop.CancelAsync();
            listener.Stop();
            await accepting;
            lock (accepted)
            {
                foreach (var client in accepted)
                    client.Dispose();
            }
        }
        lock (accepted)
            Assert.Single(accepted);
    }

    /// <summary>PreToolUse (#48) is reported like any event, without waiting on Wren, and the hook prints nothing.</summary>
    [Fact]
    public async Task A_tool_starting_is_reported_and_the_hook_prints_nothing()
    {
        var repo = await HookRunner.NewRepoAsync(_root, "https://github.com/acme/widgets.git", "main");
        var preToolUse = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "hook-pre",
            ["transcript_path"] = Path.Combine(repo, "hook-pre.jsonl"),
            ["cwd"] = repo,
            ["permission_mode"] = "default",
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = "Bash",
            ["tool_input"] = new { command = "dotnet test" },
        });

        // A tool never puts a session on the board (#60): its prompt does.
        Assert.Equal(0, (await HookRunner.RunAsync(payload("hook-pre", repo), _server.Port)).ExitCode);
        var run = await HookRunner.RunAsync(preToolUse, _server.Port);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("", run.Output);
        var session = await onlySessionAsync("acme/widgets");
        Assert.Equal("dotnet test", session.GetProperty("doing").GetProperty("target").GetString());
    }

    /// <summary>A malformed payload doesn't make the script fail.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("")]
    public async Task A_malformed_payload_does_not_fail_the_script(string stdin)
    {
        var run = await HookRunner.RunAsync(stdin, _server.Port);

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
}
