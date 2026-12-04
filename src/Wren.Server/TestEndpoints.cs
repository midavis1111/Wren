using Microsoft.AspNetCore.Mvc;

namespace Wren.Server;

/// <summary>
/// The test API (#34): the Test page reads the catalog and the mode, sets the mode, fires one simulation, starts and
/// stops a scenario, and resets the simulated board. A data API under <see cref="SameOriginGuard"/> like every other (ADR 0001), with no exception
/// of the kind the hook's events endpoint has (ADR 0002): no website can turn test mode on or fire an event.
/// </summary>
public static class TestEndpoints
{
    /// <summary>Where the Test page reads the mode and the catalog.</summary>
    public const string TestPath = "/api/test";

    /// <summary>Maps the test API.</summary>
    public static void MapTest(this IEndpointRouteBuilder app)
    {
        app.MapGet(TestPath, (Simulator simulator) => simulator.State());
        app.MapPut($"{TestPath}/mode", setMode);
        app.MapPost($"{TestPath}/events", fire);
        app.MapPost($"{TestPath}/scenarios", play);
        app.MapPost($"{TestPath}/scenarios/stop", (Simulator simulator) =>
        {
            simulator.Stop();
            return Results.NoContent();
        });
        app.MapPost($"{TestPath}/reset", (Simulator simulator) =>
        {
            simulator.Reset();
            return Results.NoContent();
        });
    }

    private static IResult play([FromBody] FireRequest? request, Simulator simulator)
    {
        if (string.IsNullOrWhiteSpace(request?.Id))
            return Results.BadRequest();
        return simulator.Play(request.Id) switch
        {
            FireResult.Fired => Results.NoContent(),
            FireResult.Unknown => Results.NotFound(),
            _ => Results.Conflict(new { problem = "Test mode is off" }),
        };
    }

    // Answers the new state, so the page that switched needn't read it again.
    private static IResult setMode([FromBody] ModeRequest? request, Simulator simulator)
    {
        if (request?.On is not { } on)
            return Results.BadRequest();
        simulator.SetMode(on);
        return Results.Ok(simulator.State());
    }

    private static IResult fire([FromBody] FireRequest? request, Simulator simulator)
    {
        if (string.IsNullOrWhiteSpace(request?.Id))
            return Results.BadRequest();
        return simulator.Fire(request.Id) switch
        {
            FireResult.Fired => Results.NoContent(),
            FireResult.Unknown => Results.NotFound(),
            FireResult.Off => Results.Conflict(new { problem = "Test mode is off" }),
            _ => Results.Conflict(new { problem = "That can’t apply to the simulated board right now" }),
        };
    }

    /// <summary>The mode to set.</summary>
    /// <param name="On">True for test mode.</param>
    private sealed record ModeRequest(bool? On);

    /// <summary>Which simulation to fire, or scenario to start.</summary>
    /// <param name="Id">Its id in the catalog.</param>
    private sealed record FireRequest(string? Id);
}
