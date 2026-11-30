using System.Net;

namespace Wren.Server;

/// <summary>
/// Builds the Wren web host. Kept apart from Program so tests can start the real host.
/// </summary>
public static class WrenApp
{
    /// <summary>The port Wren listens on when config doesn't set <c>Wren:Port</c>.</summary>
    public const int DefaultPort = 5170;

    /// <summary>
    /// Builds the configured Wren app from command-line arguments: loopback only, on the
    /// configured port, behind the Host header guard, serving the built front end.
    /// <paramref name="configure"/> lets tests adjust the builder (logging, say) before it's built.
    /// </summary>
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var port = builder.Configuration.GetValue("Wren:Port", DefaultPort);
        var glanceLinksPath = builder.Configuration.GetValue<string>("Wren:GlanceLinksPath") ?? GlanceLinkStore.DefaultPath;

        builder.Services.AddSingleton(new GlanceLinkStore(glanceLinksPath, TimeProvider.System));
        configure?.Invoke(builder);

        // Explicit listen options override ASPNETCORE_URLS, so nothing can widen the binding.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.Listen(IPAddress.IPv6Loopback, port);
        });

        var app = builder.Build();

        app.UseMiddleware<HostGuard>(port);
        app.UseMiddleware<SameOriginGuard>();
        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
        app.MapGlanceLinks();
        app.MapOps();
        // Unknown API paths are 404s; only non-API paths fall back to the front end.
        app.Map("/api/{**rest}", () => Results.NotFound());
        app.MapFallbackToFile("index.html");

        return app;
    }
}
