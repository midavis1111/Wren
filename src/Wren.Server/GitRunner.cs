using System.ComponentModel;
using System.Diagnostics;
using System.Text;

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

/// <summary>How a streamed git command's output is split, and where reading it stops.</summary>
/// <param name="Separator">What ends a record: <c>'\n'</c> for lines (a carriage return before it is dropped), <c>'\0'</c> for <c>-z</c> output.</param>
/// <param name="MaxRecords">Reading stops, and git is stopped, once this many records are read.</param>
/// <param name="MaxChars">A record longer than this is clipped to it, with <see cref="GitRecordReader.Clip"/> after.</param>
/// <param name="MaxBytes">Reading stops, and git is stopped, once more than this many bytes are read.</param>
public sealed record GitRecordOptions(char Separator, int MaxRecords, int MaxChars = int.MaxValue, long MaxBytes = GitRecordOptions.DefaultMaxBytes)
{
    /// <summary>The most output read from one streamed command unless asked otherwise.</summary>
    public const long DefaultMaxBytes = 4 * 1024 * 1024;
}

/// <summary>What a streamed git command printed, as far as it was read.</summary>
/// <param name="Records">Its records, at most <see cref="GitRecordOptions.MaxRecords"/>, each at most <see cref="GitRecordOptions.MaxChars"/> plus the clip mark.</param>
/// <param name="Stopped">Reading stopped at a limit (git was stopped), so there may have been more.</param>
/// <param name="Clipped">At least one record was clipped.</param>
public sealed record GitRecords(IReadOnlyList<string> Records, bool Stopped, bool Clipped);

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

    /// <summary>
    /// Runs one read-only git command and reads what it prints record by record, stopping it at the limits in
    /// <paramref name="options"/>. Throws as <see cref="RunAsync"/> does, except that a git stopped at a limit isn't a
    /// failure. A runner that can't stream (a test's fake) reads the whole output and splits it.
    /// </summary>
    async Task<GitRecords> ReadRecordsAsync(string folder, IReadOnlyList<string> args, GitRecordOptions options, CancellationToken cancellationToken)
    {
        var reader = new GitRecordReader(options);
        var stopped = !reader.Add(await RunAsync(folder, args, cancellationToken));
        if (!stopped)
            reader.Finish();
        return new GitRecords(reader.Records, stopped, reader.Clipped);
    }
}

/// <summary>
/// Splits text, fed in pieces, into records: lines or NUL-ended entries. Holds at most the records asked for, each at most
/// the characters asked for, so a huge output or one endless line costs no more than that.
/// </summary>
public sealed class GitRecordReader(GitRecordOptions options)
{
    /// <summary>What ends a clipped record.</summary>
    public const string Clip = "…";

    private readonly StringBuilder _current = new();
    // One character past the limit is kept, so a carriage return before a newline doesn't count against it.
    private readonly int _keep = options.MaxChars == int.MaxValue ? int.MaxValue : options.MaxChars + 1;
    private bool _dropped;

    /// <summary>The records so far.</summary>
    public List<string> Records { get; } = [];

    /// <summary>A record was clipped.</summary>
    public bool Clipped { get; private set; }

    /// <summary>As many records as asked for: nothing more is taken.</summary>
    public bool Full => Records.Count >= options.MaxRecords;

    /// <summary>Takes the next piece of text; false once <see cref="Full"/>, when the caller should stop reading.</summary>
    public bool Add(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty && !Full)
        {
            var end = text.IndexOf(options.Separator);
            append(end < 0 ? text : text[..end]);
            if (end < 0)
                break;
            endRecord();
            text = text[(end + 1)..];
        }
        return !Full;
    }

    /// <summary>Ends the last record when the text didn't end with a separator.</summary>
    public void Finish()
    {
        if ((_current.Length > 0 || _dropped) && !Full)
            endRecord();
    }

    private void append(ReadOnlySpan<char> piece)
    {
        var room = _keep - _current.Length;
        if (piece.Length > room)
        {
            _current.Append(piece[..room]);
            _dropped = true;
        }
        else
            _current.Append(piece);
    }

    private void endRecord()
    {
        if (options.Separator == '\n' && _current.Length > 0 && _current[^1] == '\r' && !_dropped)
            _current.Length--;
        if (_dropped || _current.Length > options.MaxChars)
        {
            _current.Length = options.MaxChars;
            _current.Append(Clip);
            Clipped = true;
        }
        Records.Add(_current.ToString());
        _current.Clear();
        _dropped = false;
    }
}

/// <summary>
/// Runs the git on the PATH, only for commands that read. Every command runs without optional locks, so even
/// <c>git status</c> doesn't refresh the index: Wren never writes to a repo, and never fetches.
/// </summary>
public sealed class GitRunner : IGitRunner
{
    /// <summary>The only git commands Wren runs; anything else is refused before git starts.</summary>
    public static readonly IReadOnlySet<string> ReadOnlyCommands = new HashSet<string>(StringComparer.Ordinal) { "status", "rev-list", "rev-parse", "for-each-ref", "diff-index", "ls-files" };

    /// <summary>git's empty tree, which every repo knows: attributes read from it name no filter.</summary>
    public const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    /// <summary>How long one command may take before it is stopped.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task<string> RunAsync(string folder, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        using var process = start(folder, args);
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
            kill(process);
            throw new TimeoutException($"git {args[0]} took longer than {Timeout.TotalSeconds:0} seconds in {folder}");
        }
        catch (OperationCanceledException)
        {
            kill(process);
            throw;
        }

        if (process.ExitCode != 0)
            throw new GitCommandException(process.ExitCode, (await error).Trim());
        return await output;
    }

    /// <inheritdoc />
    public async Task<GitRecords> ReadRecordsAsync(string folder, IReadOnlyList<string> args, GitRecordOptions options, CancellationToken cancellationToken)
    {
        using var process = start(folder, args);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        // A read waiting on a git that prints nothing may not see the token: stopping git closes the pipe, so it returns.
        // It runs on a timer thread, where anything thrown would end Wren: nothing is.
        using var stopOnTimeout = timeout.Token.Register(() =>
        {
            try
            {
                kill(process);
            }
            catch (Exception)
            {
                // A git that won't die is left to the read's own end; the timeout still reports.
            }
        });
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        var reader = new GitRecordReader(options);
        var stopped = false;
        try
        {
            // Bytes, decoded as they come: StandardOutput's reader would read ahead with no limit of its own.
            var stream = process.StandardOutput.BaseStream;
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[64 * 1024];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(bytes, timeout.Token)) > 0)
            {
                total += read;
                var count = decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
                if (!reader.Add(chars.AsSpan(0, count)) || total > options.MaxBytes)
                {
                    stopped = true;
                    break;
                }
            }

            if (stopped)
                kill(process);
            else
            {
                reader.Add(chars.AsSpan(0, decoder.GetChars([], 0, 0, chars, 0, flush: true)));
                reader.Finish();
            }
            await process.WaitForExitAsync(timeout.Token);
            await error;
            // A git stopped by the timeout or the caller ends its output as if it had finished: it is still a timeout
            // or a cancel, never git's own answer.
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            kill(process);
            throw new TimeoutException($"git {args[0]} took longer than {Timeout.TotalSeconds:0} seconds in {folder}");
        }
        catch (OperationCanceledException)
        {
            kill(process);
            throw;
        }

        // A git stopped at a limit exits with whatever killing it gave: that isn't git failing.
        if (!stopped && process.ExitCode != 0)
            throw new GitCommandException(process.ExitCode, (await error).Trim());
        return new GitRecords(reader.Records, stopped, reader.Clipped);
    }

    // Starts git for a read-only command, or refuses one that isn't.
    private static Process start(string folder, IReadOnlyList<string> args)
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
            StandardOutputEncoding = Encoding.UTF8,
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

        try
        {
            return Process.Start(start) ?? throw new GitNotFoundException(new InvalidOperationException("No process"));
        }
        catch (Win32Exception exception)
        {
            throw new GitNotFoundException(exception);
        }
    }

    // Stops git and anything it started; one that has already exited is left be.
    private static void kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }
}
