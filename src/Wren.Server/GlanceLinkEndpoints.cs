namespace Wren.Server;

/// <summary>
/// The Settings API for Glance links: list them (never keys), create one for a device, turn one off.
/// <see cref="SameOriginGuard"/> admits only Wren's own pages here.
/// </summary>
public static class GlanceLinkEndpoints
{
    /// <summary>Where the Glance link endpoints live.</summary>
    public const string Path = "/api/settings/glance-links";

    /// <summary>Maps the Glance link endpoints.</summary>
    public static void MapGlanceLinks(this IEndpointRouteBuilder app)
    {
        var links = app.MapGroup(Path);

        links.MapGet("/", (GlanceLinkStore store) => Results.Ok(store.List()));

        links.MapPost("/", (CreateGlanceLink body, GlanceLinkStore store, HttpRequest request) =>
        {
            var deviceName = body.DeviceName?.Trim();
            if (string.IsNullOrEmpty(deviceName))
                return Results.BadRequest(new { error = "Name the device this link is for." });
            if (deviceName.Length > GlanceLinkStore.MaxDeviceNameLength)
                return Results.BadRequest(new { error = $"Keep the device name to {GlanceLinkStore.MaxDeviceNameLength} characters." });

            var (link, key) = store.Create(deviceName);
            // The key goes after the #, so a browser opening the link never sends it to the server.
            var fullLink = $"{request.Scheme}://{request.Host}/ops#k={key}";
            return Results.Created($"{Path}/{link.Id}", new CreatedGlanceLink(link.Id, link.DeviceName, link.CreatedUtc, link.On, fullLink));
        });

        links.MapPost("/{id:guid}/turn-off", (Guid id, GlanceLinkStore store) =>
            store.TurnOff(id) is { } link ? Results.Ok(link) : Results.NotFound());
    }

    /// <summary>The request to make a link.</summary>
    /// <param name="DeviceName">The device it's for; required, at most 100 characters.</param>
    public sealed record CreateGlanceLink(string? DeviceName);

    /// <summary>A new link with its full address. This is the only response that ever carries a key.</summary>
    /// <param name="Id">The link's id.</param>
    /// <param name="DeviceName">The device it's for.</param>
    /// <param name="CreatedUtc">When it was made.</param>
    /// <param name="On">Always true for a new link.</param>
    /// <param name="Link">The Ops address with <c>#k=&lt;key&gt;</c> on the end.</param>
    public sealed record CreatedGlanceLink(Guid Id, string DeviceName, DateTimeOffset CreatedUtc, bool On, string Link);
}
