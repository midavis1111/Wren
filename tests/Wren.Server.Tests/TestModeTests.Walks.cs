using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Test mode's walks (#49): a walk event at every stage, fired from the Test page through the same board call Workbench's
/// events reach, and a full walk round as a scenario on the server's clock.
/// </summary>
public sealed partial class TestModeTests
{
    private static readonly string[] WalkStages = ["walk-walking", "walk-review", "walk-decide", "walk-fixing", "walk-signed-off"];

    /// <summary>The catalog has a Walks group with one event per stage; only Taking shots applies before a walk has started.</summary>
    [Fact]
    public async Task The_catalog_lists_a_walk_event_for_every_stage()
    {
        var server = await startAsync();
        await setModeAsync(server, true);

        var ops = (await stateAsync(server)).GetProperty("areas").EnumerateArray().Single(area => area.GetProperty("id").GetString() == "ops");
        var group = Assert.Single(ops.GetProperty("groups").EnumerateArray(), candidate => candidate.GetProperty("name").GetString() == "Walks");

        var events = group.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(WalkStages, events.Select(entry => entry.GetProperty("id").GetString()));
        Assert.True(events[0].GetProperty("available").GetBoolean());
        Assert.All(events.Skip(1), entry => Assert.False(entry.GetProperty("available").GetBoolean()));
        Assert.Equal(HttpStatusCode.Conflict, await fireAsync(server, "walk-review"));
    }

    /// <summary>Each stage's event moves the simulated walk to that stage, under a simulated repo, with its counts.</summary>
    [Fact]
    public async Task Each_walk_event_moves_the_simulated_walk_to_its_stage()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        var repos = await simulatedReposAsync(server);

        var stages = new List<JsonElement>();
        foreach (var id in WalkStages)
        {
            Assert.Equal(HttpStatusCode.NoContent, await fireAsync(server, id));
            stages.Add(Assert.Single(walksOf(await simulatedBoardAsync(server))));
        }

        Assert.Equal(["walking", "review", "decide", "fixing", "signed-off"], stages.Select(walk => walk.GetProperty("stage").GetString()));
        var row = (await simulatedBoardAsync(server)).GetProperty("repos").EnumerateArray().Single(candidate => candidate.GetProperty("walks").GetArrayLength() > 0);
        Assert.Contains(row.GetProperty("repo").GetString(), repos);
        Assert.True(stages[0].GetProperty("shots").GetProperty("of").GetInt32() > 0);
        Assert.True(stages[1].GetProperty("counts").GetProperty("pass").GetInt32() > 0);
        Assert.NotEmpty(stages[2].GetProperty("decisions").EnumerateArray());
        Assert.True(stages[3].GetProperty("counts").GetProperty("fix").GetInt32() > 0);

        // After fixing comes the next round's shots; after signing off, a new walk.
        Assert.False(eventOf(await stateAsync(server), "walk-review").GetProperty("available").GetBoolean());
    }

    /// <summary>Taking shots again after Code has fixed starts the next round.</summary>
    [Fact]
    public async Task Taking_shots_after_fixing_starts_the_next_round()
    {
        var server = await startAsync();
        await setModeAsync(server, true);
        foreach (var id in WalkStages.Take(4))
            await fireAsync(server, id);

        await fireAsync(server, "walk-walking");

        var walk = Assert.Single(walksOf(await simulatedBoardAsync(server)));
        Assert.Equal("walking", walk.GetProperty("stage").GetString());
        Assert.Equal(2, walk.GetProperty("round").GetInt32());
    }

    /// <summary>"A full walk round" plays shots, Design's review, Mike's decisions, Code's fixes and a second round to sign-off.</summary>
    [Fact]
    public async Task A_full_walk_round_plays_every_stage_to_sign_off()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var server = await startWithClockAsync(clock);
        await setModeAsync(server, true);
        await using var stream = await BoardStream.OpenAsync(server);
        await modeAsync(stream, true);

        Assert.Equal(HttpStatusCode.NoContent, await playAsync(server, "walk-round"));
        var seen = new List<string>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!seen.Contains("signed-off"))
        {
            Assert.True(DateTime.UtcNow < deadline, $"The walk never signed off; it went {string.Join(", ", seen)}.");
            var walks = walksOf(await simulatedBoardAsync(server));
            if (walks.Count == 1 && walks[0].GetProperty("stage").GetString() is { } stage && (seen.Count == 0 || seen[^1] != stage))
                seen.Add(stage);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(120));
        }

        Assert.Equal(["walking", "review", "decide", "fixing", "walking", "review", "signed-off"], seen);
        Assert.Equal(2, Assert.Single(walksOf(await simulatedBoardAsync(server))).GetProperty("round").GetInt32());
    }

    private static IReadOnlyList<JsonElement> walksOf(JsonElement board) =>
        board.GetProperty("repos").EnumerateArray().SelectMany(row => row.GetProperty("walks").EnumerateArray()).ToList();
}
