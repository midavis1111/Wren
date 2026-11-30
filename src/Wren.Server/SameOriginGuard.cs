namespace Wren.Server;

/// <summary>
/// Refuses Settings requests, and every state-changing request, that don't come from Wren's own
/// pages. A browser marks where a request came from with Sec-Fetch-Site and Origin; another website
/// open in the same browser can send requests to localhost, but can't make them say same-origin.
/// </summary>
public sealed class SameOriginGuard(RequestDelegate next)
{
    private const string SettingsApi = "/api/settings";

    /// <summary>
    /// Passes the request on when it needs no proof of origin or proves it's same-origin,
    /// or answers 403 with no body.
    /// </summary>
    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (!needsSameOrigin(request) || isSameOrigin(request))
            return next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static bool needsSameOrigin(HttpRequest request)
    {
        var safe = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
            || HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method);
        return !safe || request.Path.StartsWithSegments(SettingsApi, StringComparison.OrdinalIgnoreCase);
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
