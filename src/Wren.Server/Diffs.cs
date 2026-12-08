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
/// <param name="TooBig">An untracked file past <see cref="SessionDiffs.CountLimit"/> bytes: not counted, its lines cut.</param>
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
/// <param name="TooBig">There were more lines than that.</param>
/// <param name="Binary">A binary file: no lines.</param>
public sealed record DiffLinesView(string Path, IReadOnlyList<string> Lines, bool TooBig, bool Binary);

/// <summary>
/// Reads a session's diff in the folder its own hook events report from, with git that only reads: <c>diff-index</c>
/// against HEAD and <c>ls-files</c> for untracked files. Never the porcelain <c>git diff</c>, which rewrites the index
/// to refresh it even with optional locks off. No external diff, textconv or filter program runs (filters are off for
/// <c>diff-index</c>, see <see cref="GitRunner"/>). An untracked link shows its link text, as git would, never what it
/// points at. A repo with no commit yet has no HEAD to diff against: No diff.
/// </summary>
public sealed class SessionDiffs(IGitRunner git)
{
    /// <summary>The most files, or lines of one file, a page is sent; past it, the rest is marked too big.</summary>
    public const int LineLimit = 1500;

    /// <summary>The most bytes of one untracked file read to count its lines.</summary>
    public const long CountLimit = 8 * 1024 * 1024;

    /// <summary>What a session with no git work tree gets.</summary>
    public static readonly DiffView NoDiff = new(DiffStatus.NoDiff, [], false);

    // Bytes read to tell a binary file (a NUL among them), as git does.
    private const int BinaryProbe = 8000;

    private static readonly string[] DiffOptions = ["--no-color", "--no-ext-diff", "--no-textconv", "--no-renames"];

    /// <summary>
    /// The changed files in the work tree holding <paramref name="folder"/>. Throws <see cref="TimeoutException"/> or
    /// <see cref="GitNotFoundException"/> when git can't answer.
    /// </summary>
    public async Task<DiffView> FilesAsync(string? folder, CancellationToken cancellationToken)
    {
        if (workTreeOf(folder) is not { } top || await listAsync(top, cancellationToken) is not { } listed)
            return NoDiff;
        // Only the files a page is sent are read to be counted.
        var shown = listed.Take(LineLimit).Select(file => file.Untracked ? counted(top, file, cancellationToken) : file).ToList();
        return new DiffView(DiffStatus.Ok, shown, listed.Count > LineLimit);
    }

    /// <summary>
    /// One file's changed lines; null when the folder has no diff or <paramref name="path"/> isn't a file in its list.
    /// Throws as <see cref="FilesAsync"/> does, and <see cref="GitCommandException"/> when git fails on the file.
    /// </summary>
    public async Task<DiffLinesView?> LinesAsync(string? folder, string path, CancellationToken cancellationToken)
    {
        if (workTreeOf(folder) is not { } top || await listAsync(top, cancellationToken) is not { } listed)
            return null;
        // Only a name from the list, exactly: never a path the page made up.
        if (listed.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal)) is not { } file)
            return null;

        IReadOnlyList<string> lines;
        var cut = false;
        if (file.Untracked)
        {
            var read = readUntracked(top, file.Path, LineLimit + 1, cancellationToken);
            if (read.Binary)
                return new DiffLinesView(file.Path, [], false, true);
            lines = [.. read.Lines.Select(line => "+" + line)];
            cut = read.TooBig;
        }
        else
        {
            if (file.Binary)
                return new DiffLinesView(file.Path, [], false, true);
            var patch = await git.RunAsync(top, ["diff-index", "-p", .. DiffOptions, "HEAD", "--", file.Path], cancellationToken);
            // From the first hunk on: the header before it says nothing the list doesn't.
            lines = [.. splitLines(patch).SkipWhile(line => !line.StartsWith("@@", StringComparison.Ordinal)).Take(LineLimit + 1)];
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

    // Every changed file, sorted by path, untracked ones not yet counted; null when git says this isn't a work tree it
    // can diff (no commit yet, say).
    private async Task<List<DiffFile>?> listAsync(string top, CancellationToken cancellationToken)
    {
        string numstat;
        string untracked;
        try
        {
            numstat = await git.RunAsync(top, ["diff-index", "--numstat", "-z", .. DiffOptions, "HEAD"], cancellationToken);
            untracked = await git.RunAsync(top, ["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken);
        }
        catch (GitCommandException)
        {
            return null;
        }

        var files = new List<DiffFile>();
        // Each entry is "added\tremoved\tpath", NUL-ended; a binary file's counts are "-".
        foreach (var entry in numstat.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Split('\t', 3) is not [var added, var removed, var path])
                continue;
            var binary = added == "-" || removed == "-";
            files.Add(new DiffFile(path, binary ? 0 : int.Parse(added), binary ? 0 : int.Parse(removed), false, binary));
        }
        foreach (var path in untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            files.Add(new DiffFile(path, 0, 0, true, false));
        return [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)];
    }

    // An untracked file with its lines counted, up to CountLimit bytes.
    private static DiffFile counted(string top, DiffFile file, CancellationToken cancellationToken)
    {
        var read = readUntracked(top, file.Path, int.MaxValue, cancellationToken);
        return file with { Added = read.Binary || read.TooBig ? 0 : read.Lines.Count, Binary = read.Binary, TooBig = read.TooBig };
    }

    /// <summary>What was read of an untracked file.</summary>
    /// <param name="Lines">Its lines, at most as many as asked for.</param>
    /// <param name="Binary">Binary, unreadable, or under a linked folder: no lines.</param>
    /// <param name="TooBig">Reading stopped at <see cref="CountLimit"/> bytes.</param>
    private sealed record Untracked(List<string> Lines, bool Binary, bool TooBig);

    // Reads an untracked file's lines, as many as asked for and no more than CountLimit bytes. A link shows its link text,
    // as git records a link; a file under a linked folder isn't read, so nothing outside the work tree is.
    private static Untracked readUntracked(string top, string path, int maxLines, CancellationToken cancellationToken)
    {
        var none = new Untracked([], true, false);
        var full = Path.GetFullPath(Path.Combine(top, path));
        var root = Path.TrimEndingDirectorySeparator(top);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return none;
        try
        {
            for (var parent = Path.GetDirectoryName(full); parent is not null && parent.Length > root.Length; parent = Path.GetDirectoryName(parent))
            {
                if (new DirectoryInfo(parent).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return none;
            }
            var info = new FileInfo(full);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return info.LinkTarget is { } target ? new Untracked([target], false, false) : none;

            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var probe = new byte[BinaryProbe];
            var probed = stream.ReadAtLeast(probe, probe.Length, throwOnEndOfStream: false);
            if (Array.IndexOf(probe, (byte)0, 0, probed) >= 0)
                return none;
            stream.Position = 0;

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            while (lines.Count < maxLines && reader.ReadLine() is { } line)
            {
                lines.Add(line);
                if (lines.Count % 1000 == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                // Where the reader has got to: past the limit, it stops.
                if (stream.Position > CountLimit)
                    return new Untracked(lines, false, true);
            }
            return new Untracked(lines, false, false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return none;
        }
    }

    // A patch's lines, without the newline at the end of the last or a carriage return Windows left on any.
    private static IEnumerable<string> splitLines(string text) =>
        text.TrimEnd('\n').Split('\n').Select(line => line.TrimEnd('\r'));
}
