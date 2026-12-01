namespace Wren.Server;

/// <summary>
/// The Ops API. It has no lock of its own (ADR 0001): <see cref="SameOriginGuard"/> admits only
/// Wren's own pages, so other websites open in the same browser can't read it.
/// </summary>
public static class OpsEndpoints
{
    /// <summary>Where the Ops API lives.</summary>
    public const string Path = "/api/ops";

    /// <summary>Maps the Ops API.</summary>
    public static void MapOps(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (HttpContext context) =>
        {
            // Ops data will be live, so no browser or proxy may keep a copy of it.
            context.Response.Headers.CacheControl = "no-store";

            // A placeholder until real Ops data exists.
            return Results.Ok(new OpsContent("Ops", "Pipelines, GitHub Actions and cache health will show here."));
        });
    }

    /// <summary>What the Ops page shows. Everything on the page comes from here.</summary>
    /// <param name="Title">The page heading.</param>
    /// <param name="Message">The placeholder line under it.</param>
    public sealed record OpsContent(string Title, string Message);
}
