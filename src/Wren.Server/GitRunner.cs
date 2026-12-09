using System.ComponentModel;
using System.Diagnostics;

namespace Wren.Server;

/// <summary>A git command answered with a failure: the folder isn't a repo any more, a ref is missing.</summary>
/// <param name="exitCode">What git exited with.</param>
/// <param name="error">What git printed to stderr.</param>
public sealed class GitCommandException(int exitCode, string error) : Exception($"git exited {exitCode}: {error}")
{
    /// <summary>What git exited with.</summary>
    public int ExitCode { get; } = exitCode;
}

/// <summary>git itself couldn't be started: it isn't installed, or isn't on the PATH.</summary>
/// <param name="inner">Why it couldn't start.</param>
public sealed class GitNotFoundException(Exception inner) : Exception("git couldn't be started", inner);

/// <summary>
/// Runs git in a folder, read-only. Swappable through the builder hook for tests; the real one is <see cref="GitRunner"/>.
/// </summary>
public interface IGitRunner
{
    /// <summary>
    /// Runs one read-only git command in <paramref name="folder"/> and answers what it printed. Throws
    /// <see cref="GitCommandException"/> when git fails, <see cref="GitNotFoundException"/> when git can't start,
    /// and <see cref="TimeoutException"/> when it takes too long.
    /// </summary>
    Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken);
}

/// <summary>
/// Runs the git on the PATH, only for commands that read. Every command runs without optional locks, so even
/// <c>git status</c> doesn't refresh the index: Wren never writes to a repo, and never fetches.
/// </summary>
public sealed class GitRunner : IGitRunner
{
    /// <summary>The only git commands Wren runs; anything else is refused before git starts.</summary>
    public static readonly IReadOnlySet<string> ReadOnlyCommands = new HashSet<string>(StringComparer.Ordinal) { "status", "rev-list", "for-each-ref", "diff-index", "ls-files" };

    /// <summary>git's empty tree, which every repo knows: attributes read from it name no filter.</summary>
    public const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    /// <summary>How long one command may take before it is stopped.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        if (args.Count == 0 || !ReadOnlyCommands.Contains(args[0]))
            throw new InvalidOperationException($"Wren only runs git commands that read, not \"{(args.Count == 0 ? "" : args[0])}\".");

        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // Paths come back as git wrote them, in UTF-8.
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        // No WorkingDirectory: -C sets it for git, and a folder that is gone is then git's error, not a failed start.
        // No index refresh, no credential prompt, no fsmonitor daemon started on Mike's repos.
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        // A path Wren passes is a path, never pathspec magic such as :(glob).
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        // diff-index hashes changed work-tree files, which runs any clean or process filter .gitattributes names (git-lfs
        // writes under .git/lfs). Attributes from the empty tree name none. A git too old to know the option fails, so
        // the diff isn't read at all rather than read with filters.
        var attributes = args[0] == "diff-index" ? new[] { $"--attr-source={EmptyTree}" } : [];
        foreach (var arg in new[] { "--no-optional-locks", "-c", "core.fsmonitor=false", "-C", folder }.Concat(attributes).Concat(args))
            start.ArgumentList.Add(arg);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new GitNotFoundException(new InvalidOperationException("No process"));
        }
        catch (Win32Exception exception)
        {
            throw new GitNotFoundException(exception);
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(output, error);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException($"git {args[0]} took longer than {Timeout.TotalSeconds:0} seconds in {folder}");
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            if (process.ExitCode != 0)
                throw new GitCommandException(process.ExitCode, (await error).Trim());
            return await output;
        }
    }
}
