using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// The Ops lock: the Ops API answers only a request carrying the key of a Glance link that is on,
/// in a header. Anything else is a 401 with nothing in the body.
/// </summary>
public sealed class OpsLockTests(RunningServer server) : IClassFixture<RunningServer>
{
    private const string OpsPath = "/api/ops";
    private const string KeyHeader = "X-Glance-Key";

    /// <summary>No key at all is refused.</summary>
    [Fact]
    public async Task The_ops_api_refuses_a_request_with_no_key()
    {
        using var response = await server.GetAsync(OpsPath);

        await assertRefusedAsync(response);
    }

    /// <summary>A key that matches no link, or an empty one, is refused.</summary>
    [Theory]
    [InlineData("not-a-real-key")]
    [InlineData("")]
    public async Task The_ops_api_refuses_a_wrong_key(string key)
    {
        await createAsync("Real device");

        using var response = await opsAsync(key);

        await assertRefusedAsync(response);
    }

    /// <summary>A key that is one character off a real one is refused.</summary>
    [Fact]
    public async Task The_ops_api_refuses_a_key_one_character_off()
    {
        var key = await createAsync("Near miss");
        var altered = key[..^1] + (key[^1] == 'A' ? 'B' : 'A');

        using var response = await opsAsync(altered);

        await assertRefusedAsync(response);
    }

    /// <summary>A valid key gets the placeholder Ops content, and it isn't cached.</summary>
    [Fact]
    public async Task The_ops_api_answers_a_valid_key_with_the_placeholder_content()
    {
        var key = await createAsync("Xeneon Edge");

        using var response = await opsAsync(key);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Ops", body.GetProperty("title").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    /// <summary>Turning a link off stops its key working on the very next request.</summary>
    [Fact]
    public async Task Turning_a_link_off_stops_its_key_at_once()
    {
        var (id, key) = await createWithIdAsync("Old tablet");
        using (var before = await opsAsync(key))
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using (var turnOff = await settingsPostAsync($"/api/settings/glance-links/{id}/turn-off"))
            Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);

        using var after = await opsAsync(key);
        await assertRefusedAsync(after);
    }

    /// <summary>Turning one link off leaves the others working.</summary>
    [Fact]
    public async Task Turning_one_link_off_leaves_other_links_working()
    {
        var (id, _) = await createWithIdAsync("Cut off");
        var otherKey = await createAsync("Still on");

        using (var turnOff = await settingsPostAsync($"/api/settings/glance-links/{id}/turn-off"))
            Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);

        using var response = await opsAsync(otherKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The key only works in the header: one put in the address is ignored.</summary>
    [Fact]
    public async Task A_key_in_the_address_does_not_unlock_ops()
    {
        var key = await createAsync("Address bar");

        using var response = await server.GetAsync($"{OpsPath}?k={key}");

        await assertRefusedAsync(response);
    }

    /// <summary>Using a key at the Ops API never writes it to a log line, at any level.</summary>
    [Fact]
    public async Task A_key_used_at_the_ops_api_is_never_logged()
    {
        var key = await createAsync("Log check");
        using (var allowed = await opsAsync(key))
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using (var refused = await opsAsync(key + "x"))
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        Assert.NotEmpty(server.LogMessages);
        Assert.DoesNotContain(server.LogMessages, message => message.Contains(key, StringComparison.Ordinal));
    }

    private static async Task assertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
    }

    private Task<HttpResponseMessage> opsAsync(string key) =>
        server.GetAsync(OpsPath, configure: request => request.Headers.Add(KeyHeader, key));

    private async Task<string> createAsync(string deviceName) => (await createWithIdAsync(deviceName)).Key;

    private async Task<(string Id, string Key)> createWithIdAsync(string deviceName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}/api/settings/glance-links")
        {
            Content = JsonContent.Create(new { deviceName }),
        };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await server.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var link = created.GetProperty("link").GetString()!;
        return (created.GetProperty("id").GetString()!, link[(link.IndexOf("#k=", StringComparison.Ordinal) + 3)..]);
    }

    private async Task<HttpResponseMessage> settingsPostAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return await server.SendAsync(request);
    }
}
