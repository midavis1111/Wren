using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// The Ops API: open to Wren's own pages with no key (ADR 0001), refused to anything that can't
/// prove it's same-origin.
/// </summary>
public sealed class OpsTests(RunningServer server) : IClassFixture<RunningServer>
{
    private const string OpsPath = "/api/ops";

    /// <summary>A same-origin read gets the placeholder content, with no key, and it isn't cached.</summary>
    [Fact]
    public async Task A_same_origin_read_gets_the_placeholder_content()
    {
        using var response = await server.GetAsync(OpsPath, configure: r => r.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Ops", body.GetProperty("title").GetString());
        var message = body.GetProperty("message").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.DoesNotContain("Unlocked", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    /// <summary>Wren's own origin, with no Sec-Fetch-Site, is accepted too.</summary>
    [Fact]
    public async Task A_read_from_wrens_own_origin_is_accepted()
    {
        using var response = await server.GetAsync(OpsPath, configure: r => r.Headers.Add("Origin", server.Origin));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A read from another site, or with no proof of origin, is refused with no body.</summary>
    [Theory]
    [InlineData("site:cross-site")]
    [InlineData("site:same-site")]
    [InlineData("origin:https://evil.example")]
    [InlineData("none")]
    public async Task A_read_not_from_wrens_own_pages_is_refused(string headers)
    {
        using var response = await server.GetAsync(OpsPath, configure: r => Headers.Apply(r, headers));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }
}
