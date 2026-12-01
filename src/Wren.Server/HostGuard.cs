namespace Wren.Server;

/// <summary>
/// Refuses any request whose Host header isn't localhost or 127.0.0.1 on Wren's own port.
/// This blocks DNS rebinding: a website can't point its own host name at 127.0.0.1 and have
/// the browser treat Wren as same-origin with it.
/// </summary>
public sealed class HostGuard(RequestDelegate next, int port)
{
    private static readonly string[] AllowedHosts = ["localhost", "127.0.0.1"];

    /// <summary>
    /// Passes the request on when its Host is allowed, or answers 400 with no body.
    /// </summary>
    public Task InvokeAsync(HttpContext context)
    {
        var host = context.Request.Host;
        var allowed = host.Port == port
            && AllowedHosts.Contains(host.Host, StringComparer.OrdinalIgnoreCase);

        if (allowed)
            return next(context);

        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    }
}
