namespace Wren.Server;

/// <summary>
/// The Ops API, locked behind a Glance key. The Ops page reads the key from after the <c>#</c> in its
/// address and sends it here in the <see cref="KeyHeader"/> header, so it never travels in a URL.
/// Without the key of a link that is on, the answer is a bare 401.
/// </summary>
public static class OpsEndpoints
{
    /// <summary>Where the Ops API lives.</summary>
    public const string Path = "/api/ops";

    /// <summary>The request header that carries the Glance key.</summary>
    public const string KeyHeader = "X-Glance-Key";

    /// <summary>Maps the Ops API.</summary>
    public static void MapOps(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (HttpContext context, GlanceLinkStore store) =>
        {
            // The answer depends on the key, so no browser or proxy may keep a copy of it.
            context.Response.Headers.CacheControl = "no-store";

            var key = context.Request.Headers[KeyHeader].ToString();
            if (key.Length == 0 || !store.Unlocks(key))
                return Results.StatusCode(StatusCodes.Status401Unauthorized);

            // A placeholder until real Ops data exists; it proves the lock end to end.
            return Results.Ok(new OpsContent("Ops", "Unlocked. Pipelines, GitHub Actions and cache health will show here."));
        });
    }

    /// <summary>What the Ops page shows. Everything on the page comes from here.</summary>
    /// <param name="Title">The page heading.</param>
    /// <param name="Message">The placeholder line under it.</param>
    public sealed record OpsContent(string Title, string Message);
}
