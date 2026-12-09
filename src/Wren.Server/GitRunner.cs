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

    // The commands that read the work tree's files, and so would run a filter an attribute names (see withoutFilters).
    private static readonly HashSet<string> WorkTreeCommands = new(StringComparer.Ordinal) { "status", "diff-index", "ls-files" };

    // The commands that would start a child git in each checked-out submodule to see what's uncommitted there.
    private static readonly HashSet<string> SubmoduleCommands = new(StringComparer.Ordinal) { "status", "diff-index" };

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
        // No GIT_ variable Wren's own environment holds reaches git: none points it at another repo, index or config,
        // turns on a trace file it would write, or swaps its programs. Git reads the folder it is given, with the config
        // the folder and Mike's files set, and only the variables set below.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);
        // No index refresh, no credential prompt, no fsmonitor daemon started on Mike's repos, no fetch of a missing
        // object from a partial clone's remote.
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        // A path Wren passes is a path, never pathspec magic such as :(glob).
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        var attributes = WorkTreeCommands.Contains(args[0]) ? withoutFilters(folder, start) : [];
        // No child git in a submodule, which would read its own git dir's filters (see withoutFilters).
        var command = SubmoduleCommands.Contains(args[0]) ? new[] { args[0], "--ignore-submodules=dirty" } : [args[0]];
        foreach (var arg in new[] { "--no-optional-locks", "-c", "core.fsmonitor=false", "-C", folder }.Concat(attributes).Concat(command).Concat(args.Skip(1)))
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

    // diff-index hashes changed work-tree files, and status hashes any whose stat no longer matches the index (a touched
    // file, an edit to the same size), on every Local git poll; either runs any clean or process filter an attribute
    // names: a program, and git-lfs writes under .git/lfs. ls-files gets the same, to be safe. So no filter runs:
    // - .gitattributes (work tree, index and tree) is read from the empty tree instead, which names none. A git too old
    //   to know --attr-source fails, so the diff isn't read at all rather than read with filters.
    // - core.attributesFile (global, or set in the repo's own .git/config) names no file, and GIT_ATTR_NOSYSTEM drops the
    //   system attributes file.
    // - <common git dir>/info/attributes, which git always reads, is read here: every filter it names (on a pattern's
    //   line or a macro's) is set to run nothing and not be required. Through GIT_CONFIG_KEY_n, not -c, as -c can't
    //   spell a name with "=" in it. A file that can't be read, or names a filter that can't be passed to git exactly
    //   (a control character, or bytes that aren't UTF-8), can't be checked, so the command fails as git failing would.
    // - A submodule's own git dir, wherever it is (absorbed, its own .git folder, a worktree's, gitdir: elsewhere): status
    //   and diff-index get --ignore-submodules=dirty, so they never start the child git in a submodule that would read
    //   it. A submodule's moved commit still shows; what's uncommitted inside one doesn't.
    // Known limit: dropping .gitattributes also drops its -text, eol, working-tree-encoding and LFS rules, so a file
    // they cover can show a wrong diff (line endings, encoding, an LFS pointer against the real file), and a touched one
    // can count as changed in status.
    // Strict: a byte that isn't UTF-8 throws rather than turning into U+FFFD, a name git would never look up.
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Adds every filter an attributes file names to filters; a file that isn't there names none.
    private static void readFilters(string file, ISet<string> filters)
    {
        try
        {
            if (!File.Exists(file) && !Directory.Exists(file))
                return;
            foreach (var line in File.ReadLines(file, StrictUtf8))
            {
                foreach (var word in line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!word.StartsWith("filter=", StringComparison.Ordinal) || word.Length == "filter=".Length)
                        continue;
                    var filter = word["filter=".Length..];
                    // A control character (NUL above all) can't reach git intact in an environment value, so the filter
                    // it names couldn't be turned off: read nothing rather than risk it.
                    if (filter.Any(char.IsControl))
                        throw new GitCommandException(-1, $"Wren couldn't turn off a filter {file} names, as its name holds a control character.");
                    filters.Add(filter);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new GitCommandException(-1, $"Wren couldn't read {file} to check it for filters: {exception.Message}");
        }
    }

    private static string[] withoutFilters(string folder, ProcessStartInfo start)
    {
        var filters = new SortedSet<string>(StringComparer.Ordinal);
        if (GitFolders.TopOf(folder) is { } top)
        {
            if (GitFolders.Inspect(top) is not { CommonDir: { } common })
                throw new GitCommandException(-1, $"Wren couldn't read the git folder of {top} to check it for filters.");
            readFilters(Path.Combine(common, "info", "attributes"), filters);
        }

        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        var count = 0;
        foreach (var filter in filters)
        {
            foreach (var (key, value) in new[] { ("clean", ""), ("smudge", ""), ("process", ""), ("required", "false") })
            {
                start.Environment[$"GIT_CONFIG_KEY_{count}"] = $"filter.{filter}.{key}";
                start.Environment[$"GIT_CONFIG_VALUE_{count}"] = value;
                count++;
            }
        }
        if (count > 0)
            start.Environment["GIT_CONFIG_COUNT"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return [$"--attr-source={EmptyTree}", "-c", "core.attributesFile="];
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
