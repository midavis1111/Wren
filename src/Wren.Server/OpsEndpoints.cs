using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Wren.Server;

/// <summary>
/// The Ops API: the events endpoint the session hook and Workbench post to, and the board stream every open page reads.
/// The board stream is a data API under <see cref="SameOriginGuard"/>; the events endpoint is its one exception
/// (ADR 0002). The stream sends the real board and sources, or test mode's simulated ones (<see cref="TestMode"/>);
/// the hook's events always go to the real board.
/// </summary>
public static class OpsEndpoints
{
    /// <summary>Where the session hook posts events, and Workbench its walk events (#49).</summary>
    public const string EventsPath = "/api/ops/events";

    /// <summary>Where pages read the board, as Server-Sent Events.</summary>
    public const string BoardPath = "/api/ops/board";

    // The hook payload names its fields in snake_case.
    private static readonly JsonSerializerOptions EventJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly JsonSerializerOptions BoardJson = new(JsonSerializerDefaults.Web);

    /// <summary>Where a page dismisses a failure pop-up, for every open page. A data API under the same-origin guard.</summary>
    public const string DismissPath = "/api/ops/failures/dismiss";

    /// <summary>
    /// Where the session hook posts a PermissionRequest or a Stop and waits for Mike's answer: the asks endpoint. Like the events
    /// endpoint, it takes only requests no browser would send (ADR 0003).
    /// </summary>
    public const string AsksPath = "/api/ops/asks";

    /// <summary>Where a page answers an Ask. A data API under the same-origin guard.</summary>
    public const string AnswerPath = "/api/ops/asks/answer";

    /// <summary>
    /// Where a page reads a session's changed files, by session id only (<c>?session=</c>), never a folder (#47). A data API under the same-origin guard.
    /// </summary>
    public const string DiffPath = "/api/ops/diff";

    /// <summary>Where a page reads one changed file's lines, naming it from the list (<c>?session=&amp;path=</c>).</summary>
    public const string DiffFilePath = "/api/ops/diff/file";

    /// <summary>
    /// Where a session's last hook events are read, newest first (<c>?session=</c>), to explain a card that shouldn't be
    /// there (#51). For debugging: no page reads it; fetch it from the console of one of Wren's own pages. A data API under
    /// the same-origin guard.
    /// </summary>
    public const string RecentPath = "/api/ops/recent";

    /// <summary>
    /// Where a page reads a session's glance (#70), by session id only (<c>?session=</c>), never a path: its current turn,
    /// from the transcript its own hook events named. A data API under the same-origin guard.
    /// </summary>
    public const string GlancePath = "/api/ops/glance";

    /// <summary>Maps the Ops API.</summary>
    public static void MapOps(this IEndpointRouteBuilder app)
    {
        app.MapPost(EventsPath, receiveEventAsync);
        app.MapPost(AsksPath, holdAskAsync);
        app.MapPost(AnswerPath, answerAskAsync);
        app.MapGet(BoardPath, streamBoardAsync);
        app.MapPost(DismissPath, dismissAsync);
        app.MapGet(DiffPath, diffAsync);
        app.MapGet(DiffFilePath, diffFileAsync);
        app.MapGet(RecentPath, recentEvents);
        app.MapGet(GlancePath, glance);
    }

    // A session's glance, read from the transcript its own hook events named: the page names the session, never a path.
    // A session on the real board has its transcript read; one on test mode's board gets the sample turn. Unknown: 404.
    // Every string it sends is masked for known secret shapes first (#74). A simulated session the Test page made
    // can't-read gets the can't-read answer.
    private static IResult glance(string? session, HttpContext context, TestMode mode, TranscriptReader transcripts, GlanceOptions options, TimeProvider clock, Simulator simulator)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(session))
            return Results.NotFound();
        if (mode.BoardFor(false).TranscriptOf(session) is { Known: true } real)
            return Results.Ok(SecretMask.Apply(transcripts.Read(real.Path, real.Folder)));
        if (!mode.SimulatedBoard.FolderOf(session).Known)
            return Results.NotFound();
        return Results.Ok(simulator.GlanceUnreadable(session)
            ? new GlanceView(GlanceStatus.Unreadable, [], false, QuietSeconds: options.QuietSeconds)
            : SecretMask.Apply(SimulatedGlance.At(clock.GetUtcNow(), options.QuietSeconds)));
    }

    // A session's recent events, from the real board, else test mode's; 404 for a session neither has heard from.
    private static IResult recentEvents(string? session, HttpContext context, TestMode mode)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(session))
            return Results.NotFound();
        return (mode.BoardFor(false).RecentEvents(session) ?? mode.SimulatedBoard.RecentEvents(session)) is { } events ? Results.Ok(events) : Results.NotFound();
    }

    // A session's diff, read in the folder its own hook events report from: the page names the session, never a folder.
    // A session on the real board is read with git; one on test mode's board gets the simulated diff. Unknown: 404.
    private static async Task<IResult> diffAsync(string? session, HttpContext context, TestMode mode, SessionDiffs diffs)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(session))
            return Results.NotFound();
        if (mode.BoardFor(false).FolderOf(session) is { Known: true } real)
            return await readDiffAsync<DiffView>(async () => await diffs.FilesAsync(real.Folder, context.RequestAborted));
        return mode.SimulatedBoard.FolderOf(session).Known ? Results.Ok(SimulatedDiff.Files) : Results.NotFound();
    }

    // One file's lines: only a file the session's list names (else 404), as the list is when asked.
    private static async Task<IResult> diffFileAsync(string? session, string? path, HttpContext context, TestMode mode, SessionDiffs diffs)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (string.IsNullOrEmpty(session) || string.IsNullOrEmpty(path))
            return Results.NotFound();
        if (mode.BoardFor(false).FolderOf(session) is { Known: true } real)
            return await readDiffAsync(() => diffs.LinesAsync(real.Folder, path, context.RequestAborted));
        return mode.SimulatedBoard.FolderOf(session).Known && SimulatedDiff.Lines(path) is { } lines ? Results.Ok(lines) : Results.NotFound();
    }

    // git that couldn't answer (not found, too slow, or failing on a file it just listed) is Wren's failure, not "no diff"
    // or "not in the list": the page says it couldn't read.
    private static async Task<IResult> readDiffAsync<T>(Func<Task<T?>> read) where T : class
    {
        try
        {
            return await read() is { } view ? Results.Ok(view) : Results.NotFound();
        }
        catch (Exception exception) when (exception is TimeoutException or GitNotFoundException or GitCommandException)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    // A hook event, or a walk event from Workbench (its source says so). Either one Wren can't read gets 400 and marks
    // the Sessions source broken: the hook's or Workbench's format may have changed, and Ops says so rather than quietly
    // showing less.
    private static async Task<IResult> receiveEventAsync(HttpRequest request, SessionBoard board, FolderDiscovery folders, TimeProvider clock)
    {
        var posted = await readJsonAsync(request);
        if (posted is { } workbench && WalkEvents.IsFromWorkbench(workbench))
        {
            // The board's own clock: the same TimeProvider it ages walks by.
            if (WalkEvents.Read(workbench, clock.GetUtcNow()) is not { } walkEvent)
            {
                board.MarkNotUnderstood();
                return Results.BadRequest();
            }
            board.ApplyWalk(walkEvent);
            return Results.NoContent();
        }

        var sessionEvent = posted is { } hook ? eventOf(hook) : null;
        if (sessionEvent is null)
        {
            board.MarkNotUnderstood();
            return Results.BadRequest();
        }

        // An event Ops doesn't use is still a success, so the hook never sees an error.
        board.Apply(sessionEvent);
        folders.Remember(sessionEvent);
        return Results.NoContent();
    }

    // The posted body as JSON; null when it isn't JSON.
    private static async Task<JsonElement?> readJsonAsync(HttpRequest request)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A hook event, or null when Wren can't read it. An event Wren can't read means the hook format may have changed:
    // the caller marks Ops's source broken rather than quietly showing fewer sessions.
    private static async Task<SessionEvent?> readEventAsync(HttpRequest request) => await readJsonAsync(request) is { } posted ? eventOf(posted) : null;

    private static SessionEvent? eventOf(JsonElement posted)
    {
        SessionEvent? sessionEvent;
        try
        {
            sessionEvent = posted.Deserialize<SessionEvent>(EventJson);
        }
        catch (JsonException)
        {
            return null;
        }
        return sessionEvent is null || string.IsNullOrWhiteSpace(sessionEvent.SessionId)
            || string.IsNullOrWhiteSpace(sessionEvent.HookEventName) || string.IsNullOrWhiteSpace(sessionEvent.Repo)
            ? null
            : sessionEvent;
    }

    // The hook's PermissionRequest or Stop: put on the real board, always. A PermissionRequest, and a Stop that ends on
    // a question, is then held until Mike answers it from a page, he answers in the session, the hook goes away, or its
    // limit passes. With no page watching the real board (none open, or every one in test mode), nothing is held.
    // Every way it ends without Mike's answer is no answer, so Claude Code carries on as it would without the hook. Wren
    // stopping releases it too, at once, rather than holding up the shutdown until the hook is cut off. One answered at
    // once gets its whole answer at once; one held gets its status line at once and its body when the hold ends.
    private static async Task<IResult> holdAskAsync(HttpRequest request, SessionBoard board, FolderDiscovery folders, TimeProvider clock, IHostApplicationLifetime lifetime)
    {
        var hookEvent = await readEventAsync(request);
        if (hookEvent?.HookEventName is not ("PermissionRequest" or "Stop"))
        {
            board.MarkNotUnderstood();
            return Results.BadRequest();
        }

        folders.Remember(hookEvent);
        var permission = hookEvent.HookEventName == "PermissionRequest";
        var held = permission ? board.OpenAsk(hookEvent) : board.OpenQuestion(hookEvent);
        // The hook reads a permission ask's decision, or a question's reply, and nothing else.
        object answerOf(string? answer) => permission ? new PermissionAnswer(answer) : new QuestionAnswer(answer);
        if (held is null)
            return permission ? Results.Ok(new PermissionAnswer(null)) : Results.Ok(new QuestionAnswer(null));

        // Held: the status line and headers go at once, and only the body waits on Mike. The hook gives Wren's status
        // line about a second, so a Wren that takes the connection but hangs (a debugger, a lock, a slow save) costs a
        // session's turn end a second, never the whole wait.
        var context = request.HttpContext;
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/json; charset=utf-8";
        try
        {
            await response.StartAsync(context.RequestAborted);
            // StartAsync only fixes the headers; the flush puts them on the wire, so the hook sees its status line now.
            await response.Body.FlushAsync(context.RequestAborted);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The hook went before the headers did: the wait below sees it and releases the Ask.
        }
        var body = answerOf(await waitAsync(held, board, clock, context.RequestAborted, lifetime.ApplicationStopping));
        try
        {
            await JsonSerializer.SerializeAsync(response.Body, body, body.GetType(), BoardJson, context.RequestAborted);
            await response.Body.FlushAsync(context.RequestAborted);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The hook went: nobody is left to read the answer.
        }
        // The status and body are already sent.
        return Results.Empty;
    }

    // Waits for a held Ask's answer; null when it times out, the hook goes away or Wren stops first.
    private static async Task<string?> waitAsync(AskHold held, SessionBoard board, TimeProvider clock, CancellationToken hookGone, CancellationToken stopping)
    {
        using var released = CancellationTokenSource.CreateLinkedTokenSource(hookGone, stopping);
        try
        {
            return await held.Answer.WaitAsync(held.Limit, clock, released.Token);
        }
        catch (TimeoutException)
        {
            board.CloseAsk(held.Id, AskState.TimedOut);
        }
        catch (OperationCanceledException)
        {
            // The hook went (Mike said No or pressed Esc in the session, or Claude Code gave up on it), or Wren is
            // stopping: the hook gets no decision, so Claude Code's own prompt carries on.
            board.CloseAsk(held.Id, AskState.Released);
        }
        // An answer that got in first still counts.
        return held.Answer.IsCompletedSuccessfully ? held.Answer.Result : null;
    }

    // A page's answer: a key Wren knows and the Ask has, or, on a question, Mike's own one-line reply; never both. The
    // first answer to an open Ask wins. Ask ids are made by the server, so one names an Ask on the real board or the
    // simulated one, never both.
    private static async Task<IResult> answerAskAsync(HttpRequest request, TestMode mode)
    {
        AnswerRequest? answer;
        try
        {
            answer = await JsonSerializer.DeserializeAsync<AnswerRequest>(request.Body, BoardJson, request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (string.IsNullOrWhiteSpace(answer?.Id) || (answer.Key is null) == (answer.Reply is null))
            return Results.BadRequest();
        if (answer.Key is not null && !AskKeys.Known(answer.Key))
            return Results.BadRequest();
        var reply = answer.Reply is null ? null : AskKeys.ReplyOf(answer.Reply);
        if (answer.Reply is not null && reply is null)
            return Results.BadRequest();

        var (outcome, state) = mode.BoardFor(false).Answer(answer.Id, answer.Key, reply);
        if (outcome == AnswerOutcome.Unknown)
            (outcome, state) = mode.SimulatedBoard.Answer(answer.Id, answer.Key, reply);

        return outcome switch
        {
            AnswerOutcome.Answered => Results.NoContent(),
            AnswerOutcome.BadAnswer => Results.BadRequest(),
            // The state as its JSON name (timedOut, letGo, ...), so the page reads one set of words.
            AnswerOutcome.NotOpen when state is { } closed => Results.Conflict(new RefusedAnswer(JsonSerializer.Serialize(closed).Trim('"'))),
            _ => Results.Conflict(new RefusedAnswer("unknown")),
        };
    }

    /// <summary>What the hook gets back from the asks endpoint for a PermissionRequest.</summary>
    /// <param name="Decision">allow or deny; null for no decision.</param>
    private sealed record PermissionAnswer(string? Decision);

    /// <summary>What the hook gets back from the asks endpoint for a Stop. The hook adds "Wren (Mike): " in front.</summary>
    /// <param name="Reply">The button's sentence or Mike's reply; null for none.</param>
    private sealed record QuestionAnswer(string? Reply);

    /// <summary>A page's answer to an Ask: a key or a reply, never both.</summary>
    /// <param name="Id">The Ask's id.</param>
    /// <param name="Key">The button's key.</param>
    /// <param name="Reply">Mike's own reply, on a question.</param>
    private sealed record AnswerRequest(string? Id, string? Key, string? Reply);

    /// <summary>Why an answer was refused.</summary>
    /// <param name="State">The Ask's state, or unknown for an id Wren doesn't know.</param>
    private sealed record RefusedAnswer(string State);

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
