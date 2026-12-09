using System.Text;
using System.Text.Json.Serialization;

namespace Wren.Server;

/// <summary>Whether a session's diff could be read.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiffStatus>))]
public enum DiffStatus
{
    /// <summary>Read: its files, perhaps none.</summary>
    [JsonStringEnumMemberName("ok")]
    Ok,

    /// <summary>Its folder isn't a git work tree (or no hook event said where it works): there is no diff to show.</summary>
    [JsonStringEnumMemberName("noDiff")]
    NoDiff,
}

/// <summary>One changed file in a session's diff.</summary>
/// <param name="Path">The path from the top of the work tree, with forward slashes, as git writes it.</param>
/// <param name="Added">Lines added; 0 for a binary file, and for one too big to count.</param>
/// <param name="Removed">Lines removed; 0 for a binary file.</param>
/// <param name="Untracked">A new file git isn't tracking yet.</param>
/// <param name="Binary">A binary file, or one Wren won't read (under a linked folder): no lines to show.</param>
/// <param name="TooBig">
/// An untracked file past <see cref="SessionDiffs.CountLimit"/> bytes, or not counted before the counting deadline: no
/// counts.
/// </param>
public sealed record DiffFile(string Path, int Added, int Removed, bool Untracked, bool Binary, bool TooBig = false);

/// <summary>A session's changed files: against HEAD and untracked, sorted by path.</summary>
/// <param name="Status">Read, or no diff.</param>
/// <param name="Files">The first <see cref="SessionDiffs.LineLimit"/> files.</param>
/// <param name="TooBig">There were more files than that.</param>
public sealed record DiffView(DiffStatus Status, IReadOnlyList<DiffFile> Files, bool TooBig);

/// <summary>
/// One file's changed lines, from its first hunk header on, each as git writes it ("@@", "+", "-" or " "). None for a
/// change with no hunk (its mode, or a submodule's commit).
/// </summary>
/// <param name="Path">The file, as the list names it.</param>
/// <param name="Lines">The first <see cref="SessionDiffs.LineLimit"/> lines.</param>
/// <param name="TooBig">There were more lines than that, or a line past <see cref="SessionDiffs.MaxLineChars"/> characters was clipped.</param>
/// <param name="Binary">A binary file: no lines.</param>
public sealed record DiffLinesView(string Path, IReadOnlyList<string> Lines, bool TooBig, bool Binary);

/// <summary>
/// Reads a session's diff in the folder its own hook events report from, with git that only reads: <c>diff-index</c>
/// against HEAD and <c>ls-files</c> for untracked files. Never the porcelain <c>git diff</c>, which rewrites the index
/// to refresh it even with optional locks off. No external diff, textconv or filter program runs (filters are off for
/// <c>diff-index</c>, see <see cref="GitRunner"/>). An untracked link shows its link text, as git would, never what it
/// points at. A repo with no commit yet has no HEAD to diff against: No diff. Any other git failure (dubious ownership, a
/// corrupt index) is thrown, so the page says it couldn't read rather than "nothing changed". git's output is read as it
/// prints, and git is stopped at the limits.
/// </summary>
public sealed class SessionDiffs(IGitRunner git, IConfiguration configuration)
{
    /// <summary>The most files, or lines of one file, a page is sent; past it, the rest is marked too big.</summary>
    public const int LineLimit = 1500;

    /// <summary>The most characters of one line a page is sent; a longer line is clipped, and its file marked too big.</summary>
    public const int MaxLineChars = 2000;

    /// <summary>The most bytes of one untracked file read to count its lines.</summary>
    public const long CountLimit = 8 * 1024 * 1024;

    /// <summary>
    /// How long counting a list's untracked files may take, unless <c>Wren:Diffs:CountDeadline</c> says otherwise; files
    /// not counted by then are marked too big.
    /// </summary>
    public static readonly TimeSpan DefaultCountDeadline = TimeSpan.FromSeconds(10);

    /// <summary>What a session with no git work tree gets.</summary>
    public static readonly DiffView NoDiff = new(DiffStatus.NoDiff, [], false);

    // Bytes read to tell a binary file (a NUL among them), as git does.
    private const int BinaryProbe = 8000;

    // Lines a patch may have before its first hunk ("diff --git", mode lines, "index", "---", "+++"), read past the limit.
    private const int PatchHeaderLines = 16;

    private const int BufferSize = 64 * 1024;

    private static readonly string[] DiffOptions = ["--no-color", "--no-ext-diff", "--no-textconv", "--no-renames"];

    private readonly TimeSpan _countDeadline = configuration.GetValue("Wren:Diffs:CountDeadline", DefaultCountDeadline);

    /// <summary>
    /// The changed files in the work tree holding <paramref name="folder"/>. Throws <see cref="TimeoutException"/>,
    /// <see cref="GitNotFoundException"/> or <see cref="GitCommandException"/> when git can't answer.
    /// </summary>
    public async Task<DiffView> FilesAsync(string? folder, CancellationToken cancellationToken)
    {
        if (workTreeOf(folder) is not { } top || await listAsync(top, cancellationToken) is not { } listed)
            return NoDiff;
        // Only the files a page is sent are read to be counted.
        var shown = await countedAsync(top, listed.Files.Take(LineLimit), cancellationToken);
        return new DiffView(DiffStatus.Ok, shown, listed.Files.Count > LineLimit || listed.Cut);
    }

    /// <summary>
    /// One file's changed lines; null when the folder has no diff or <paramref name="path"/> isn't a file in its list.
    /// Throws as <see cref="FilesAsync"/> does.
    /// </summary>
    public async Task<DiffLinesView?> LinesAsync(string? folder, string path, CancellationToken cancellationToken)
    {
        if (workTreeOf(folder) is not { } top || await listAsync(top, cancellationToken) is not { } listed)
            return null;
        // Only a name from the list, exactly: never a path the page made up.
        if (listed.Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal)) is not { } file)
            return null;

        IReadOnlyList<string> lines;
        bool cut;
        if (file.Untracked)
        {
            var read = await readUntrackedAsync(top, file.Path, LineLimit + 1, cancellationToken);
            if (read.Binary)
                return new DiffLinesView(file.Path, [], false, true);
            lines = [.. read.Lines.Select(line => "+" + line)];
            cut = read.TooBig;
        }
        else
        {
            if (file.Binary)
                return new DiffLinesView(file.Path, [], false, true);
            var patch = await git.ReadRecordsAsync(
                top, ["diff-index", "-p", .. DiffOptions, "HEAD", "--", file.Path],
                new GitRecordOptions('\n', LineLimit + 1 + PatchHeaderLines, MaxLineChars), cancellationToken);
            // From the first hunk on: the header before it says nothing the list doesn't.
            lines = [.. patch.Records.SkipWhile(line => !line.StartsWith("@@", StringComparison.Ordinal)).Take(LineLimit + 1)];
            cut = patch.Stopped || patch.Clipped;
        }

        var tooBig = cut || lines.Count > LineLimit;
        return new DiffLinesView(file.Path, tooBig ? [.. lines.Take(LineLimit)] : lines, tooBig, false);
    }

    // The top of the git work tree holding the folder, or null when there is none.
    private static string? workTreeOf(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return null;
        return GitFolders.TopOf(folder) is { } top && GitFolders.Inspect(top) is not null ? top : null;
    }


    /// <summary>A session's changed files as git listed them.</summary>
    /// <param name="Files">Sorted by path, untracked ones not yet counted; at least the first <see cref="LineLimit"/> + 1 there are.</param>
    /// <param name="Cut">git was stopped before it listed them all.</param>
    private sealed record Listed(List<DiffFile> Files, bool Cut);

    // Every changed file, sorted by path, untracked ones not yet counted; null when there is no commit yet to diff
    // against. Any other failure is git's, thrown: never read as "nothing changed". Each list is read only as far as
    // the page needs: both come sorted, so their first LineLimit + 1 hold the first LineLimit + 1 of the two together.
    private async Task<Listed?> listAsync(string top, CancellationToken cancellationToken)
    {
        try
        {
            await git.RunAsync(top, ["rev-parse", "--verify", "-q", "HEAD"], cancellationToken);
        }
        catch (GitCommandException exception) when (exception.ExitCode == 1)
        {
            // --verify -q exits 1, saying nothing, only when HEAD names no commit.
            return null;
        }

        var options = new GitRecordOptions('\0', LineLimit + 1);
        var numstat = await git.ReadRecordsAsync(top, ["diff-index", "--numstat", "-z", .. DiffOptions, "HEAD"], options, cancellationToken);
        var untracked = await git.ReadRecordsAsync(top, ["ls-files", "--others", "--exclude-standard", "-z"], options, cancellationToken);

        var files = new List<DiffFile>();
        // Each entry is "added\tremoved\tpath", NUL-ended; a binary file's counts are "-".
        foreach (var entry in numstat.Records)
        {
            if (entry.Split('\t', 3) is not [var added, var removed, var path])
                continue;
            var binary = added == "-" || removed == "-";
            files.Add(new DiffFile(path, binary ? 0 : int.Parse(added), binary ? 0 : int.Parse(removed), false, binary));
        }
        foreach (var path in untracked.Records.Where(path => path.Length > 0))
            files.Add(new DiffFile(path, 0, 0, true, false));
        return new Listed([.. files.OrderBy(file => file.Path, StringComparer.Ordinal)], numstat.Stopped || untracked.Stopped);
    }

    // The files with their untracked ones counted, within the counting deadline: one not counted by then is marked too
    // big, with no counts, so a folder of many or slow files can't hold the request.
    private async Task<List<DiffFile>> countedAsync(string top, IEnumerable<DiffFile> files, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_countDeadline);
        var shown = new List<DiffFile>();
        foreach (var file in files)
        {
            if (!file.Untracked)
            {
                shown.Add(file);
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                shown.Add(deadline.IsCancellationRequested ? file with { TooBig = true } : await countOneAsync(top, file, deadline.Token));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                shown.Add(file with { TooBig = true });
            }
        }
        return shown;
    }

    // An untracked file with its lines counted, up to CountLimit bytes: newlines counted in a buffer, no line held.
    private static async Task<DiffFile> countOneAsync(string top, DiffFile file, CancellationToken cancellationToken)
    {
        var unread = file with { Binary = true };
        switch (openUntracked(top, file.Path))
        {
            case { LinkText: not null }:
                return file with { Added = 1 };
            case { Stream: { } stream }:
                await using (stream)
                {
                    try
                    {
                        var buffer = new byte[BufferSize];
                        long total = 0;
                        var lines = 0;
                        var last = (byte)'\n';
                        int read;
                        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            var chunk = buffer.AsSpan(0, read);
                            if (total < BinaryProbe && chunk[..(int)Math.Min(read, BinaryProbe - total)].Contains((byte)0))
                                return unread;
                            total += read;
                            if (total > CountLimit)
                                return file with { TooBig = true };
                            lines += chunk.Count((byte)'\n');
                            last = chunk[^1];
                        }
                        // A last line with no newline is a line, as git counts it.
                        return file with { Added = last == (byte)'\n' ? lines : lines + 1 };
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        return unread;
                    }
                }
            default:
                return unread;
        }
    }

    /// <summary>What was read of an untracked file.</summary>
    /// <param name="Lines">Its lines, at most as many as asked for, each at most <see cref="MaxLineChars"/> plus the clip mark.</param>
    /// <param name="Binary">Binary, unreadable, or under a linked folder: no lines.</param>
    /// <param name="TooBig">Reading stopped at <see cref="CountLimit"/> bytes, or a line was clipped.</param>
    private sealed record Untracked(IReadOnlyList<string> Lines, bool Binary, bool TooBig);

    // Reads an untracked file's lines, as many as asked for and no more than CountLimit bytes, a line no longer than
    // MaxLineChars however long it runs.
    private static async Task<Untracked> readUntrackedAsync(string top, string path, int maxLines, CancellationToken cancellationToken)
    {
        var none = new Untracked([], true, false);
        switch (openUntracked(top, path))
        {
            case { LinkText: { } target }:
                return new Untracked([target], false, false);
            case { Stream: { } stream }:
                await using (stream)
                {
                    try
                    {
                        var probe = new byte[BinaryProbe];
                        var probed = await stream.ReadAtLeastAsync(probe, probe.Length, throwOnEndOfStream: false, cancellationToken);
                        if (Array.IndexOf(probe, (byte)0, 0, probed) >= 0)
                            return none;
                        stream.Position = 0;

                        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, BufferSize);
                        var lines = new GitRecordReader(new GitRecordOptions('\n', maxLines, MaxLineChars));
                        var buffer = new char[BufferSize];
                        int read;
                        while ((read = await reader.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            if (!lines.Add(buffer.AsSpan(0, read)))
                                break;
                            // Where the reader has got to: past the limit, it stops.
                            if (stream.Position > CountLimit)
                                return new Untracked(lines.Records, false, true);
                        }
                        lines.Finish();
                        return new Untracked(lines.Records, false, lines.Clipped);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        return none;
                    }
                }
            default:
                return none;
        }
    }

    /// <summary>An untracked file opened to read, or its link text.</summary>
    private sealed record Opened(FileStream? Stream, string? LinkText);

    // Opens an untracked file, or answers its link text, as git records a link; null when it isn't read: outside the
    // work tree, under a linked folder (so nothing outside the work tree is read), or unreadable.
    private static Opened? openUntracked(string top, string path)
    {
        var full = Path.GetFullPath(Path.Combine(top, path));
        var root = Path.TrimEndingDirectorySeparator(top);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            for (var parent = Path.GetDirectoryName(full); parent is not null && parent.Length > root.Length; parent = Path.GetDirectoryName(parent))
            {
                if (new DirectoryInfo(parent).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return null;
            }
            var info = new FileInfo(full);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return info.LinkTarget is { } target ? new Opened(null, target) : null;
            return new Opened(new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan), null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
