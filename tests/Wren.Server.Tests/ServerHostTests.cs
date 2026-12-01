using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Wren.Server.Tests;

/// <summary>
/// The request guards every Wren endpoint sits behind: loopback binding, Host header check, no CORS.
/// </summary>
public sealed class ServerHostTests(RunningServer server) : IClassFixture<RunningServer>
{
    /// <summary>Kestrel reports only loopback addresses, on the configured port.</summary>
    [Fact]
    public void Listens_only_on_loopback_addresses()
    {
        Assert.NotEmpty(server.Urls);
        foreach (var url in server.Urls)
        {
            var uri = new Uri(url);
            Assert.Equal(server.Port, uri.Port);
            Assert.True(IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address),
                $"{url} is not a loopback address");
        }
    }

    /// <summary>Connecting to Wren's port on any of this machine's other addresses fails.</summary>
    [Fact]
    public async Task Is_not_reachable_on_any_other_interface_address()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => !IPAddress.IsLoopback(a))
            .ToList();

        foreach (var address in addresses)
        {
            using var client = new TcpClient(address.AddressFamily);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var connected = false;
            try
            {
                await client.ConnectAsync(address, server.Port, timeout.Token);
                connected = true;
            }
            catch (SocketException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            Assert.False(connected, $"Wren answered on {address}:{server.Port}");
        }
    }

    /// <summary>Requests addressed to localhost or 127.0.0.1 on Wren's port are served.</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public async Task Serves_requests_addressed_to_localhost(string host)
    {
        using var response = await server.GetAsync("/api/health", $"{host}:{server.Port}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Any other Host header is refused, which blocks DNS rebinding.</summary>
    [Theory]
    [InlineData("evil.example")]
    [InlineData("evil.example:{port}")]
    [InlineData("localhost.evil.example:{port}")]
    [InlineData("192.168.1.10:{port}")]
    [InlineData("localhost:1")]
    [InlineData("localhost")]
    public async Task Refuses_requests_addressed_to_any_other_host(string host)
    {
        using var response = await server.GetAsync("/api/health", host.Replace("{port}", server.Port.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>An unknown API path asked for by Wren's own pages is a 404, not the front end's HTML.</summary>
    [Fact]
    public async Task Unknown_api_paths_are_not_found()
    {
        using var response = await server.GetAsync("/api/no-such-endpoint", configure: r => r.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Neither a simple cross-origin request nor a preflight is granted cross-origin access.</summary>
    [Fact]
    public async Task Grants_no_cross_origin_access()
    {
        using var simple = await server.GetAsync("/api/health", configure: r => r.Headers.Add("Origin", "https://evil.example"));

        using var preflightRequest = new HttpRequestMessage(HttpMethod.Options, $"http://127.0.0.1:{server.Port}/api/health");
        preflightRequest.Headers.Add("Origin", "https://evil.example");
        preflightRequest.Headers.Add("Access-Control-Request-Method", "POST");
        using var preflight = await server.SendAsync(preflightRequest);

        foreach (var response in new[] { simple, preflight })
        {
            var corsHeaders = response.Headers.Select(h => h.Key)
                .Concat(response.Content.Headers.Select(h => h.Key))
                .Where(k => k.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(corsHeaders);
        }
    }
}
