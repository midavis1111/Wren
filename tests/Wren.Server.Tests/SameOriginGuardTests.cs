using System.Net;

namespace Wren.Server.Tests;

/// <summary>
/// The same-origin guard: every data API, Settings, and every state-changing request needs proof
/// that it came from Wren's own pages. The health check is the one read left open.
/// </summary>
public sealed class SameOriginGuardTests(RunningServer server) : IClassFixture<RunningServer>
{
    /// <summary>Requests a browser would send from another site, or with no proof of origin at all.</summary>
    public static TheoryData<string> ForeignHeaders() =>
    [
        "origin:https://evil.example",
        "origin:http://localhost:1",
        "origin:null",
        "site:cross-site",
        "site:same-site",
        "site:none",
        "site:same-origin|origin:https://evil.example",
        "none",
    ];

    /// <summary>A read of any data API, including one not built yet, is refused from elsewhere.</summary>
    [Theory]
    [MemberData(nameof(ForeignHeaders))]
    public async Task Reads_of_data_apis_from_elsewhere_are_refused(string headers)
    {
        foreach (var path in new[] { "/api/ops", "/api/settings", "/api/some-future-area", "/api/health/details" })
        {
            using var response = await server.GetAsync(path, configure: r => Headers.Apply(r, headers));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Any state-changing request from a foreign origin is refused, even at the health check.</summary>
    [Theory]
    [InlineData("POST", "origin:https://evil.example")]
    [InlineData("PUT", "site:cross-site")]
    [InlineData("DELETE", "origin:https://evil.example")]
    [InlineData("PATCH", "none")]
    public async Task Every_state_changing_request_from_elsewhere_is_refused(string method, string headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{server.Port}/api/health");
        Headers.Apply(request, headers);
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>The health check answers with no same-origin headers, since the stale indicator uses it.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("site:cross-site")]
    public async Task The_health_check_answers_without_proof_of_origin(string headers)
    {
        using var response = await server.GetAsync("/api/health", configure: r => Headers.Apply(r, headers));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The front end's own pages aren't data, so they load with no proof of origin.</summary>
    [Fact]
    public async Task Pages_load_without_proof_of_origin()
    {
        using var response = await server.GetAsync("/ops");

        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>The Glance link endpoints are gone.</summary>
    [Theory]
    [InlineData("GET", "/api/settings/glance-links")]
    [InlineData("POST", "/api/settings/glance-links")]
    [InlineData("POST", "/api/settings/glance-links/00000000-0000-0000-0000-000000000001/turn-off")]
    public async Task The_glance_link_endpoints_are_not_found(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{server.Port}{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

/// <summary>Turns a short header spec ("origin:x|site:y", or "none") into request headers.</summary>
internal static class Headers
{
    public static void Apply(HttpRequestMessage request, string headers)
    {
        foreach (var header in headers.Split('|'))
        {
            if (header.StartsWith("origin:", StringComparison.Ordinal))
                request.Headers.Add("Origin", header["origin:".Length..]);
            else if (header.StartsWith("site:", StringComparison.Ordinal))
                request.Headers.Add("Sec-Fetch-Site", header["site:".Length..]);
        }
    }
}
