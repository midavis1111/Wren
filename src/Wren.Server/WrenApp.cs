using System.Net;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Wren.Server;

/// <summary>
/// Builds the Wren web host. Kept apart from Program so tests can start the real host.
/// </summary>
public static class WrenApp
{
    /// <summary>
    /// The port Wren listens on when config doesn't set <c>Wren:Port</c>: dev's, so a Wren with no settings never takes
    /// the release's 5170 (set in appsettings.Release.json).
    /// </summary>
    public const int DefaultPort = 5171;

    /// <summary>The port Wren listens on: <c>Wren:Port</c>, or <see cref="DefaultPort"/> when config doesn't set it.</summary>
    public static int PortFrom(IConfiguration configuration) => configuration.GetValue("Wren:Port", DefaultPort);

    /// <summary>
    /// Builds the configured Wren app from command-line arguments: loopback only, on the
    /// configured port, behind the Host header guard, serving the built front end.
    /// <paramref name="configure"/> lets tests adjust the builder (logging, say) before it's built.
    /// </summary>
    public static WebApplication Create(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var port = PortFrom(builder.Configuration);
        configure?.Invoke(builder);

        // TryAdd, so a test's clock or process check set in configure wins.
        var ops = OpsOptions.From(builder.Configuration);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton(ops);
        if (ops.CheckProcesses)
            builder.Services.TryAddSingleton<ISessionLiveness, ClaudeSessionFiles>();
        else
            builder.Services.TryAddSingleton<ISessionLiveness, NoLivenessCheck>();
        // Nested sessions' parents (#51), from the desktop app's records: read only for sessions the process check found.
        builder.Services.TryAddSingleton<ISessionParents, ClaudeAppSessions>();
        builder.Services.AddSingleton<BoardStore>();
        builder.Services.AddSingleton<SessionBoard>();
        builder.Services.AddHostedService<OpsSweeper>();

        // Settings: accounts, and the GitHub client they read with (tests point it at a fake).
        var github = GitHubOptions.From(builder.Configuration);
        builder.Services.AddHttpClient(GitHubOptions.ClientName, client =>
        {
            client.BaseAddress = github.ApiUrl;
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Wren");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        });
        builder.Services.AddSingleton<AccountStore>();
        builder.Services.AddSingleton<RepoStore>();
        builder.Services.AddSingleton<RepoReader>();
        // Where watched repos are on this PC: looked for under these roots as Wren starts.
        builder.Services.TryAddSingleton(FolderOptions.From(builder.Configuration));
        builder.Services.AddSingleton<FolderDiscovery>();
        builder.Services.AddHostedService<FolderScanner>();
        builder.Services.AddSingleton<GitHubClients>();
        builder.Services.AddSingleton<GitHubCheck>();
        builder.Services.AddSingleton<IGitHubCredentials, GitHubCredentials>();
        // AWS signs in through one swappable piece: profiles on this PC today. TryAdd, so a test's fake wins.
        builder.Services.TryAddSingleton(AwsOptions.From(builder.Configuration));
        builder.Services.TryAddSingleton<IAwsCredentials, ProfileAwsCredentials>();
        builder.Services.AddSingleton<AwsCheck>();
        builder.Services.AddSingleton<SettingsChecks>();
        // Watched repos' workflows and pipelines: checked once at every start, in the background (#26).
        builder.Services.AddSingleton<WorkflowCheck>();
        builder.Services.AddSingleton<PipelineCheck>();
        builder.Services.AddSingleton<RepoChecks>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RepoChecks>());

        // Ops's polled sources (#29): each reads on its own timer and reports to one hub the board stream carries.
        builder.Services.AddSingleton<OpsSources>();
        builder.Services.AddHostedService<SourceSweeper>();
        builder.Services.TryAddSingleton<IGitRunner, GitRunner>();
        builder.Services.AddHostedService<LocalGitReader>();
        // Show the diff (#47): a session's changed files, read with the same read-only git.
        builder.Services.AddSingleton<SessionDiffs>();
        // The glance (#70): a session's current turn, read only from a transcript inside Claude Code's projects folder.
        builder.Services.TryAddSingleton(GlanceOptions.From(builder.Configuration));
        builder.Services.AddSingleton<TranscriptReader>();
        builder.Services.AddHostedService<GitHubReader>();
        builder.Services.AddHostedService<AwsPipelineReader>();

        // Test mode (#34): a second, simulated board and set of sources, and the simulator that feeds them.
        builder.Services.AddSingleton<TestMode>();
        builder.Services.AddSingleton<Simulator>();
        builder.Services.AddHostedService<SimulatedReader>();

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
        app.MapOps();
        app.MapTest();
        app.MapSettings();
        // Unknown API paths are 404s; only non-API paths fall back to the front end.
        app.Map("/api/{**rest}", () => Results.NotFound());
        app.MapFallbackToFile("index.html");

        return app;
    }
}
