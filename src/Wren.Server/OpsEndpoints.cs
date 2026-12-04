using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Wren.Server;

/// <summary>
/// The Ops API: the events endpoint the session hook posts to, and the board stream every open page reads.
/// The board stream is a data API under <see cref="SameOriginGuard"/>; the events endpoint is its one exception
/// (ADR 0002).
/// </summary>
public static class OpsEndpoints
{
    /// <summary>Where the session hook posts events.</summary>
    public const string EventsPath = "/api/ops/events";

    /// <summary>Where pages read the board, as Server-Sent Events.</summary>
    public const string BoardPath = "/api/ops/board";

    // The hook payload names its fields in snake_case.
    private static readonly JsonSerializerOptions EventJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly JsonSerializerOptions BoardJson = new(JsonSerializerDefaults.Web);

    /// <summary>Where a page dismisses a failure pop-up, for every open page. A data API under the same-origin guard.</summary>
    public const string DismissPath = "/api/ops/failures/dismiss";

    /// <summary>Maps the Ops API.</summary>
    public static void MapOps(this IEndpointRouteBuilder app)
    {
        app.MapPost(EventsPath, receiveEventAsync);
        app.MapGet(BoardPath, streamBoardAsync);
        app.MapPost(DismissPath, dismissAsync);
    }

    private static async Task<IResult> receiveEventAsync(HttpRequest request, SessionBoard board, FolderDiscovery folders)
    {
        SessionEvent? sessionEvent;
        try
        {
            sessionEvent = await JsonSerializer.DeserializeAsync<SessionEvent>(request.Body, EventJson, request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            sessionEvent = null;
        }

        // An event Wren can't read means the hook format may have changed: Ops says its source is broken rather
        // than quietly showing fewer sessions.
        if (sessionEvent is null || string.IsNullOrWhiteSpace(sessionEvent.SessionId)
            || string.IsNullOrWhiteSpace(sessionEvent.HookEventName) || string.IsNullOrWhiteSpace(sessionEvent.Repo))
        {
            board.MarkNotUnderstood();
            return Results.BadRequest();
        }

        // An event Ops doesn't use is still a success, so the hook never sees an error.
        board.Apply(sessionEvent);
        folders.Remember(sessionEvent);
        return Results.NoContent();
    }

    private static async Task<IResult> dismissAsync(HttpRequest request, SessionBoard board)
    {
        DismissRequest? dismiss;
        try
        {
            dismiss = await JsonSerializer.DeserializeAsync<DismissRequest>(request.Body, BoardJson, request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (string.IsNullOrWhiteSpace(dismiss?.SessionId))
            return Results.BadRequest();
        board.Dismiss(dismiss.SessionId);
        return Results.NoContent();
    }

    /// <summary>Which session's failure pop-up to dismiss.</summary>
    /// <param name="SessionId">The session id the pop-up names.</param>
    private sealed record DismissRequest(string? SessionId);

    // One stream carries both: a board event on each session change, and a sources event after each source read.
    private static async Task streamBoardAsync(HttpContext context, SessionBoard board, OpsSources sources, IHostApplicationLifetime lifetime)
    {
        var response = context.Response;
        response.ContentType = "text/event-stream";
        // The board is live, so no browser or proxy may keep a copy of it.
        response.Headers.CacheControl = "no-store";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // A stream stays open until the page goes, so shutting down must end it too.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        using var boards = board.Subscribe();
        using var polled = sources.Subscribe();
        using var writing = new SemaphoreSlim(1, 1);

        async Task pumpAsync<T>(System.Threading.Channels.ChannelReader<T> reader, string name)
        {
            await foreach (var view in reader.ReadAllAsync(stop.Token))
            {
                await writing.WaitAsync(stop.Token);
                try
                {
                    await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(view, BoardJson)}\n\n", stop.Token);
                    await response.Body.FlushAsync(stop.Token);
                }
                finally
                {
                    writing.Release();
                }
            }
        }

        var pumps = new[] { pumpAsync(boards.Boards, "board"), pumpAsync(polled.Views, "sources") };
        try
        {
            // Either ending (the page went, Wren is stopping, a write failed) ends both.
            await Task.WhenAny(pumps);
            await stop.CancelAsync();
            await Task.WhenAll(pumps);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The page went away or Wren is stopping.
        }
    }
}
