using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;

namespace Wren.Server.Tests;

/// <summary>
/// Starts the real Wren host on Kestrel (not an in-memory test server) on a free loopback port,
/// so tests can check what is actually bound and what a caller actually gets back.
/// </summary>
public sealed class RunningServer : IAsyncLifetime
{
    private WebApplication? _app;

    /// <summary>
    /// Adjusts the builder before the host is built, through the same hook Program leaves open:
    /// a test swaps the clock here, say.
    /// </summary>
    public Action<WebApplicationBuilder>? Configure { get; init; }

    /// <summary>
    /// Where this host saves the Ops board: a fresh temporary folder unless a test passes one, to restart a host
    /// against the same board.
    /// </summary>
    public string DataFolder { get; init; } = NewDataFolder();

    /// <summary>Keeps <see cref="DataFolder"/> on dispose, for a test that starts a second host on it.</summary>
    public bool KeepDataFolder { get; init; }

    /// <summary>A new, empty temporary folder name for a saved board.</summary>
    public static string NewDataFolder() => Path.Combine(Path.GetTempPath(), "wren-tests", Guid.NewGuid().ToString("N"));

    /// <summary>The port Wren was configured to listen on.</summary>
    public int Port { get; private set; }

    /// <summary>Wren's own origin, as a browser on one of its pages would send it.</summary>
    public string Origin => $"http://localhost:{Port}";

    /// <summary>The host's services, for a test that waits on a background check.</summary>
    public IServiceProvider Services => _app!.Services;

    /// <summary>The addresses Kestrel reports it is listening on.</summary>
    public IReadOnlyCollection<string> Urls => _app?.Urls.ToArray() ?? [];

    /// <summary>
    /// Sends a GET to Wren over loopback with the given Host header.
    /// </summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? hostHeader = null, Action<HttpRequestMessage>? configure = null)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{Port}{path}");
        request.Headers.Host = hostHeader ?? $"localhost:{Port}";
        configure?.Invoke(request);
        return await client.SendAsync(request);
    }

    /// <summary>
    /// Sends any request to Wren over loopback with a Host header of localhost on Wren's port.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using var client = new HttpClient();
        request.Headers.Host ??= $"localhost:{Port}";
        return await client.SendAsync(request);
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        Port = findFreePort();
        // No real process check: tests post made-up sessions, and a test that wants one swaps in its own.
        _app = WrenApp.Create([$"--Wren:Port={Port}", $"--Wren:Ops:DataFolder={DataFolder}", "--Wren:Ops:CheckProcesses=false", $"--Wren:Folders:Roots:0={Path.Combine(DataFolder, "no-repos")}"], Configure);
        await _app.StartAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        if (!KeepDataFolder && Directory.Exists(DataFolder))
            Directory.Delete(DataFolder, recursive: true);
    }

    /// <summary>A loopback port nothing is listening on right now.</summary>
    public static int FreePort() => findFreePort();

    private static int findFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
