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

    /// <summary>The port Wren was configured to listen on.</summary>
    public int Port { get; private set; }

    /// <summary>Wren's own origin, as a browser on one of its pages would send it.</summary>
    public string Origin => $"http://localhost:{Port}";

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
        _app = WrenApp.Create([$"--Wren:Port={Port}"], Configure);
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
    }

    private static int findFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
