using System.Diagnostics;

namespace Wren.Server.Tests;

/// <summary>
/// Runs the real hook script (hooks/ops_hook.py) with Python the way Claude Code runs it: a payload on stdin, against
/// a port. Also makes the temporary git repos it runs in.
/// </summary>
internal static class HookRunner
{
    /// <summary>Runs the script once and waits for it to exit, failing the test if it takes longer than <paramref name="within"/>.</summary>
    public static async Task<HookRun> RunAsync(string stdin, int port, TimeSpan? within = null)
    {
        var start = new ProcessStartInfo("python")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(ScriptPath());
        start.Environment["WREN_PORT"] = port.ToString();

        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        await process.StandardInput.BaseStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(stdin));
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(15));
        await process.WaitForExitAsync(timeout.Token);
        return new HookRun(process.ExitCode, clock.Elapsed, await output, await error);
    }

    /// <summary>A new git repo under <paramref name="root"/>, on <paramref name="branch"/>, with this origin remote.</summary>
    public static async Task<string> NewRepoAsync(string root, string origin, string branch)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")[..8])).FullName;
        await GitAsync(folder, "init", "-q", "-b", branch);
        await GitAsync(folder, "remote", "add", "origin", origin);
        return folder;
    }

    /// <summary>Runs git in a folder, failing the test if it fails.</summary>
    public static async Task GitAsync(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}");
    }

    /// <summary>Deletes a folder of test repos; git marks object files read-only, which Directory.Delete refuses.</summary>
    public static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// The script in the repo, found by walking up from this source file to the solution, so it works wherever the
    /// tests are built.
    /// </summary>
    public static string ScriptPath([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        for (var folder = new FileInfo(sourceFile).Directory; folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Wren.slnx")))
                return Path.Combine(folder.FullName, "hooks", "ops_hook.py");
        }
        throw new InvalidOperationException("Couldn't find the repo root.");
    }
}

/// <summary>One run of the hook script.</summary>
/// <param name="ExitCode">What it exited with.</param>
/// <param name="Elapsed">How long it ran.</param>
/// <param name="Output">What it printed to stdout: what Claude Code reads as its decision.</param>
/// <param name="Error">What it printed to stderr.</param>
internal sealed record HookRun(int ExitCode, TimeSpan Elapsed, string Output, string Error);
