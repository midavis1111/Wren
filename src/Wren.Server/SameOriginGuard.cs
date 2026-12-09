namespace Wren.Server;

/// <summary>
/// Refuses every API request, read or write, that doesn't come from Wren's own pages, and every
/// state-changing request anywhere. The health check is the one read left open, since the shell's
/// stale indicator uses it. A browser marks where a request came from with Sec-Fetch-Site and
/// Origin; another website open in the same browser can send requests to localhost, but can't make
/// them say same-origin. The session hook's events and asks endpoints are the one exception, and the
/// reverse: they take only requests that carry neither header (ADRs 0002 and 0003).
/// </summary>
public sealed class SameOriginGuard(RequestDelegate next)
{
    private const string Api = "/api";
    private const string HealthApi = "/api/health";

    /// <summary>
    /// Passes the request on when it needs no proof of origin or proves it's same-origin,
    /// or answers 403 with no body.
    /// </summary>
    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var allowed = isSessionEvent(request) ? hasNoBrowserHeaders(request) : !needsSameOrigin(request) || isSameOrigin(request);
        if (allowed)
            return next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    // The one exception (ADR 0002, extended by ADR 0003): the session hook's two POSTs, its events and its asks, which
    // no web page can make. Exactly these paths, in any case and with any trailing slashes, since routing serves those
    // spellings too: answering an Ask is a page's request, under the guard.
    private static bool isSessionEvent(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
            return false;
        var path = (request.Path.Value ?? "").TrimEnd('/');
        return string.Equals(path, OpsEndpoints.EventsPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, OpsEndpoints.AsksPath, StringComparison.OrdinalIgnoreCase);
    }

    // A browser attaches Origin or Sec-Fetch-Site to every POST a page makes, Wren's own pages included, so a
    // request with neither came from a program on this PC, not from a page.
    private static bool hasNoBrowserHeaders(HttpRequest request) =>
        request.Headers["Sec-Fetch-Site"].Count == 0 && request.Headers.Origin.Count == 0;

    private static bool needsSameOrigin(HttpRequest request)
    {
        var safe = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
            || HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method);
        if (!safe)
            return true;

        // Every data API, including ones added later, is guarded by default; only health is open.
        var path = request.Path;
        return path.StartsWithSegments(Api, StringComparison.OrdinalIgnoreCase)
            && !path.Equals(HealthApi, StringComparison.OrdinalIgnoreCase);
    }

    // Both headers, where sent, must say same-origin, and at least one must be sent. A request
    // with neither (curl, an old browser) can't prove where it came from, so it's refused too.
    private static bool isSameOrigin(HttpRequest request)
    {
        var site = request.Headers["Sec-Fetch-Site"];
        var origin = request.Headers.Origin;

        if (site.Count > 0 && !string.Equals(site.ToString(), "same-origin", StringComparison.OrdinalIgnoreCase))
            return false;
        if (origin.Count > 0 && !string.Equals(origin.ToString(), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
            return false;
        return site.Count > 0 || origin.Count > 0;
    }
}
