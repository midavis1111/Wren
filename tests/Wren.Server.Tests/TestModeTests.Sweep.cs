using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode's board is swept on the same interval as the real one, so what ages out on the real board ages out on
/// the simulated one too, on the server's clock and with no event fired.
/// </summary>
public sealed partial class TestModeTests
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>A simulated walk that has signed off leaves the simulated board 10 minutes later, on the next sweep.</summary>
    [Fact]
    public async Task A_signed_off_simulated_walk_leaves_after_10_minutes()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startSweptAsync(clock);
        await setModeAsync(server, true);
        foreach (var id in WalkStages)
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
        await using var stream = await BoardStream.OpenAsync(server);
        await modeAsync(stream, true);
        await stream.BoardWhereAsync(board => walksOf(board) is [var walk] && walk.GetProperty("stage").GetString() == "signed-off");

        clock.Advance(WalkEvents.SignedOffFor + SweepInterval);

        await stream.BoardWhereAsync(board => walksOf(board).Count == 0);
    }

    /// <summary>A simulated question Ask times out on its own once its limit passes, with no "times out" pressed.</summary>
    [Fact]
    public async Task A_simulated_question_times_out_on_its_own_once_its_limit_passes()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startSweptAsync(clock);
        await setModeAsync(server, true);
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-start"));
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-working"));
        await using var stream = await BoardStream.OpenAsync(server);
        await modeAsync(stream, true);
        Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, "session-question-commit"));
        await stream.BoardWhereAsync(board => simulatedAsks(board) is [var ask] && ask.GetProperty("state").GetString() == "open");

        clock.Advance(SessionBoard.QuestionLimit + SweepInterval);

        var after = await stream.BoardWhereAsync(board => simulatedAsks(board) is [var ask] && ask.GetProperty("state").GetString() == "timedOut");
        Assert.Empty(Assert.Single(simulatedAsks(after)).GetProperty("buttons").EnumerateArray());
    }

    // A host on a clock the test moves, sweeping its boards often enough to follow it.
    private async Task<RunningServer> startSweptAsync(ManualClock clock)
    {
        var server = new RunningServer
        {
            DataFolder = _dataFolder,
            KeepDataFolder = true,
            Configure = builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.Configuration["Wren:Ops:SweepInterval"] = SweepInterval.ToString("c");
            },
        };
        await server.InitializeAsync();
        _servers.Add(server);
        return server;
    }
}
