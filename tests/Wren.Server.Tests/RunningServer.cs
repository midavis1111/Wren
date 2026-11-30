using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

namespace Wren.Server.Tests;

/// <summary>
/// Starts the real Wren host on Kestrel (not an in-memory test server) on a free loopback port,
/// so tests can check what is actually bound and what a caller actually gets back. Glance links go
/// to a temporary file, never Mike's own store, and every log line is captured at Trace level.
/// </summary>
public sealed class RunningServer : IAsyncLifetime
{
    private WebApplication? _app;
    private readonly bool _ownsStore;
    private readonly CapturedLogs _logs = new();

    /// <summary>A server with its own new, empty Glance link store.</summary>
    public RunningServer()
        : this(Path.Combine(Path.GetTempPath(), "wren-tests", $"glance-links-{Guid.NewGuid():N}.json"), ownsStore: true)
    {
    }

    private RunningServer(string glanceLinksPath, bool ownsStore)
    {
        GlanceLinksPath = glanceLinksPath;
        _ownsStore = ownsStore;
    }

    /// <summary>The port Wren was configured to listen on.</summary>
    public int Port { get; private set; }

    /// <summary>The file this server keeps its Glance links in.</summary>
    public string GlanceLinksPath { get; }

    /// <summary>Wren's own origin, as a browser on one of its pages would send it.</summary>
    public string Origin => $"http://localhost:{Port}";

    /// <summary>The addresses Kestrel reports it is listening on.</summary>
    public IReadOnlyCollection<string> Urls => _app?.Urls.ToArray() ?? [];

    /// <summary>Every log message the server has written so far, exceptions included.</summary>
    public IReadOnlyCollection<string> LogMessages => _logs.Messages.ToArray();

    /// <summary>
    /// Starts a second server on the same Glance link file, as if Wren had been restarted.
    /// The caller disposes it; the file stays with the server that owns it.
    /// </summary>
    public async Task<RunningServer> StartAnotherOnSameStoreAsync()
    {
        var other = new RunningServer(GlanceLinksPath, ownsStore: false);
        await other.InitializeAsync();
        return other;
    }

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
        _app = WrenApp.Create(
            [$"--Wren:Port={Port}", $"--Wren:GlanceLinksPath={GlanceLinksPath}"],
            builder =>
            {
                builder.Logging.SetMinimumLevel(LogLevel.Trace);
                builder.Logging.AddProvider(_logs);
            });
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
        if (_ownsStore && File.Exists(GlanceLinksPath))
            File.Delete(GlanceLinksPath);
    }

    private static int findFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Keeps every formatted log message and exception the host writes.</summary>
    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName) => new Logger(Messages);

        /// <inheritdoc />
        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            /// <inheritdoc />
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            /// <inheritdoc />
            public bool IsEnabled(LogLevel logLevel) => true;

            /// <inheritdoc />
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                messages.Enqueue(formatter(state, exception));
                if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    messages.Enqueue(string.Join(" ", values.Select(v => $"{v.Key}={v.Value}")));
                if (exception is not null)
                    messages.Enqueue(exception.ToString());
            }
        }
    }
}
