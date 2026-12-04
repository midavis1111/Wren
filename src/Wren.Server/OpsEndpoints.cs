using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Wren.Server;

/// <summary>
/// The Ops API: the events endpoint the session hook posts to, and the board stream every open page reads.
/// The board stream is a data API under <see cref="SameOriginGuard"/>; the events endpoint is its one exception
/// (ADR 0002). The stream sends the real board and sources, or test mode's simulated ones (<see cref="TestMode"/>);
/// the hook's events always go to the real board.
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

    // A pop-up is dismissed on the board pages are looking at: the simulated one while test mode is on.
    private static async Task<IResult> dismissAsync(HttpRequest request, TestMode mode)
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
        mode.Board.Dismiss(dismiss.SessionId);
        return Results.NoContent();
    }

    /// <summary>Which session's failure pop-up to dismiss.</summary>
    /// <param name="SessionId">The session id the pop-up names.</param>
    private sealed record DismissRequest(string? SessionId);

    // One stream carries everything: a mode event saying whether test mode is on, then that mode's set, a board event
    // on each session change and a sources event after each source read. When the mode changes, the stream says so and
    // sends the other set's board and sources, whole.
    private static async Task streamBoardAsync(HttpContext context, TestMode mode, IHostApplicationLifetime lifetime)
    {
        var response = context.Response;
        response.ContentType = "text/event-stream";
        // The board is live, so no browser or proxy may keep a copy of it.
        response.Headers.CacheControl = "no-store";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // A stream stays open until the page goes, so shutting down must end it too.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        using var modes = mode.Subscribe();
        using var writing = new SemaphoreSlim(1, 1);

        async Task writeAsync<T>(string name, T view, CancellationToken token)
        {
            await writing.WaitAsync(token);
            try
            {
                await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(view, BoardJson)}\n\n", token);
                await response.Body.FlushAsync(token);
            }
            finally
            {
                writing.Release();
            }
        }

        async Task pumpAsync<T>(System.Threading.Channels.ChannelReader<T> reader, string name, CancellationToken token)
        {
            await foreach (var view in reader.ReadAllAsync(token))
                await writeAsync(name, view, token);
        }

        // Sends one set's board and sources until the mode changes. Never throws: a pump that ends on its own (the
        // page went, a write failed) ends the whole stream.
        async Task sendSetAsync(bool testMode, CancellationToken changed)
        {
            using var set = CancellationTokenSource.CreateLinkedTokenSource(changed);
            using var boards = mode.BoardFor(testMode).Subscribe();
            using var polled = mode.SourcesFor(testMode).Subscribe();
            var pumps = new[] { pumpAsync(boards.Boards, "board", set.Token), pumpAsync(polled.Views, "sources", set.Token) };
            await Task.WhenAny(pumps);
            var endedByItself = !changed.IsCancellationRequested;
            await set.CancelAsync();
            try
            {
                await Task.WhenAll(pumps);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                // The mode changed, the page went away or Wren is stopping.
            }
            if (endedByItself)
                await stop.CancelAsync();
        }

        var sending = Task.CompletedTask;
        CancellationTokenSource? changed = null;
        try
        {
            // The first mode comes at once; each later one is a switch.
            await foreach (var testMode in modes.Modes.ReadAllAsync(stop.Token))
            {
                if (changed is not null)
                {
                    // The old set stops before the mode event goes out, so nothing of it follows the event.
                    await changed.CancelAsync();
                    await sending;
                    changed.Dispose();
                }
                await writeAsync("mode", new ModeView(testMode), stop.Token);
                changed = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                sending = sendSetAsync(testMode, changed.Token);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The page went away or Wren is stopping.
        }
        finally
        {
            await stop.CancelAsync();
            await sending;
            changed?.Dispose();
        }
    }
}
