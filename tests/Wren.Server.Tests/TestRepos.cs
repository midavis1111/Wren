using System.Diagnostics;

namespace Wren.Server.Tests;

/// <summary>
/// Temporary git repos for the tests: clones of a bare "origin" that lives beside them, so pushes and fetches work
/// on this PC alone. The origin's address ends in owner/name, so Wren matches the clone to that watched repo.
/// </summary>
internal sealed class TestRepos : IDisposable
{
    /// <summary>Where the clones go: the folder the host looks in for repos.</summary>
    public string Root { get; }

    private readonly string _remotes;

    /// <summary>Clones go under <paramref name="root"/>; their origins go in a folder beside it.</summary>
    public TestRepos(string root)
    {
        Root = root;
        _remotes = Path.Combine(Path.GetDirectoryName(root)!, "remotes");
        Directory.CreateDirectory(Root);
    }

    /// <summary>Runs git in a folder, failing the test when it fails; answers what it printed.</summary>
    public static string Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(folder);
        foreach (var arg in new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "init.defaultBranch=main" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error.Result}");
        return output;
    }

    /// <summary>
    /// A bare origin for owner/name with <paramref name="branches"/> on it (each at the first commit), and a clone
    /// of it at <paramref name="name"/> under the root, fetched, on main.
    /// </summary>
    public string Clone(string fullName, string name, params string[] branches)
    {
        var origin = Path.Combine(_remotes, fullName.Replace('/', Path.DirectorySeparatorChar) + ".git");
        Directory.CreateDirectory(origin);
        Git(origin, "init", "--bare", "-b", "main");

        var folder = Path.Combine(Root, name);
        Directory.CreateDirectory(folder);
        Git(folder, "init", "-b", "main");
        Git(folder, "remote", "add", "origin", new Uri(origin).AbsoluteUri);
        Git(folder, "commit", "--allow-empty", "-m", "first");
        Git(folder, "push", "-u", "origin", "main");
        foreach (var branch in branches)
            Git(folder, "push", "origin", $"main:{branch}");
        Git(folder, "fetch", "origin");
        return folder;
    }

    /// <summary>Every file and folder under the root, with sizes and write times: two equal snapshots mean nothing changed.</summary>
    public string[] Snapshot() =>
    [
        .. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => $"{file}|{new FileInfo(file).Length}|{File.GetLastWriteTimeUtc(file).Ticks}"),
        .. Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal),
    ];

    /// <summary>Deletes a folder git wrote to (git marks object files read-only).</summary>
    public static void ForceDelete(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ForceDelete(Root);
        ForceDelete(_remotes);
    }
}
