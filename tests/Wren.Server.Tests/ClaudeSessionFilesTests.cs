using System.Diagnostics;

namespace Wren.Server.Tests;

/// <summary>
/// The real process check against a folder of session files shaped like Claude Code's
/// (<c>&lt;pid&gt;.json</c> with <c>pid</c> and <c>sessionId</c>), using this test's own process as the live one.
/// </summary>
public sealed class ClaudeSessionFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wren-session-files", Guid.NewGuid().ToString("N"))).FullName;
    private readonly int _live = Environment.ProcessId;
    private readonly int _dead = deadProcessId();

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A running process's session is alive; a dead one's isn't.</summary>
    [Fact]
    public void Sessions_whose_process_runs_are_alive()
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live","cwd":"D:\\x"}""");
        write(_dead, $$"""{"pid":{{_dead}},"sessionId":"dead"}""");

        var report = new ClaudeSessionFiles(_folder).Check();

        Assert.Equal(LivenessStatus.Checked, report.Status);
        Assert.Equal(["live"], report.Alive);
    }

    /// <summary>
    /// A stale file whose pid Windows has reused for a process Wren may not open isn't a live session. Pid 4 is Windows'
    /// own System process, which refuses to be opened.
    /// </summary>
    [Fact]
    public void A_process_that_cant_be_opened_is_not_alive()
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live"}""");
        write(4, """{"pid":4,"sessionId":"reused"}""");

        var report = new ClaudeSessionFiles(_folder).Check();

        Assert.Equal(LivenessStatus.Checked, report.Status);
        Assert.Equal(["live"], report.Alive);
    }

    /// <summary>A file padded with NULs after a rewrite still reads.</summary>
    [Fact]
    public void A_file_padded_with_nuls_still_reads()
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live"}""" + new string('\0', 40));

        Assert.Equal(["live"], new ClaudeSessionFiles(_folder).Check().Alive);
    }

    /// <summary>A crashed process's cut-off file is skipped, not a reason to distrust the whole check.</summary>
    [Fact]
    public void A_dead_processs_broken_file_is_skipped()
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live"}""");
        write(_dead, """{"pid":1,"sessionId":"x"}]}""");

        var report = new ClaudeSessionFiles(_folder).Check();

        Assert.Equal(LivenessStatus.Checked, report.Status);
        Assert.Equal(["live"], report.Alive);
    }

    /// <summary>A running process's file that won't read, or has changed shape, makes the check unreadable.</summary>
    [Theory]
    [InlineData("{ cut off")]
    [InlineData("""{"processId":1,"id":"x"}""")]
    public void A_running_processs_unreadable_file_makes_the_check_unreadable(string content)
    {
        write(_live, content);

        Assert.Equal(LivenessStatus.Unreadable, new ClaudeSessionFiles(_folder).Check().Status);
    }

    /// <summary>A live session's idle status, since when, and its desktop app session id are read from its file (#51).</summary>
    [Fact]
    public void A_live_sessions_status_and_host_session_are_read()
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live","status":"idle","statusUpdatedAt":1796844330929,"hostSessionId":"local_fe3bd672-6752-464f-9e57-fb3493c34949"}""");

        var session = new ClaudeSessionFiles(_folder).Check().Sessions["live"];

        Assert.Equal(IdleStatus.Idle, session.Status);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796844330929), session.StatusSince);
        Assert.Equal("local_fe3bd672-6752-464f-9e57-fb3493c34949", session.HostSessionId);
    }

    /// <summary>A file with no status, or one Wren doesn't know, is unknown status, never idle.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(""","status":"sleeping","statusUpdatedAt":1""")]
    [InlineData(""","status":7""")]
    public void A_missing_or_unknown_status_is_unknown(string extra)
    {
        write(_live, $$"""{"pid":{{_live}},"sessionId":"live"{{extra}}}""");

        var report = new ClaudeSessionFiles(_folder).Check();

        Assert.Equal(LivenessStatus.Checked, report.Status);
        Assert.Equal(IdleStatus.Unknown, report.Sessions["live"].Status);
        Assert.Null(report.Sessions["live"].HostSessionId);
    }

    /// <summary>No sessions folder at all is unreadable too.</summary>
    [Fact]
    public void A_missing_folder_is_unreadable()
    {
        Assert.Equal(LivenessStatus.Unreadable, new ClaudeSessionFiles(Path.Combine(_folder, "missing")).Check().Status);
    }

    private void write(int processId, string content) => File.WriteAllText(Path.Combine(_folder, $"{processId}.json"), content);

    // A process id nothing is running under: a short-lived process's, once it has exited.
    private static int deadProcessId()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        return process.Id;
    }
}
