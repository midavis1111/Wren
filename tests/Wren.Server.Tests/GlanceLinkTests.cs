using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Glance links as Settings manages them: created with the full link shown once, listed without
/// keys, stored only as fingerprints, turned off, and changed only from Wren's own pages.
/// </summary>
public sealed class GlanceLinkTests(RunningServer server) : IClassFixture<RunningServer>
{
    private const string LinksPath = "/api/settings/glance-links";

    /// <summary>Creating a link answers with the Ops address and a key of at least 32 random bytes after #k=.</summary>
    [Fact]
    public async Task Creating_a_link_returns_the_full_ops_link_once_with_a_32_byte_key()
    {
        var created = await createAsync("Xeneon Edge");

        Assert.Equal("Xeneon Edge", created.GetProperty("deviceName").GetString());
        Assert.True(created.GetProperty("on").GetBoolean());

        var link = created.GetProperty("link").GetString()!;
        var prefix = $"http://localhost:{server.Port}/ops#k=";
        Assert.StartsWith(prefix, link);
        var key = link[prefix.Length..];
        Assert.True(Base64Url.DecodeFromChars(key).Length >= 32, $"key is only {Base64Url.DecodeFromChars(key).Length} bytes");
    }

    /// <summary>Two links never share a key.</summary>
    [Fact]
    public async Task Every_link_gets_its_own_key()
    {
        var first = keyOf(await createAsync("Desk tablet"));
        var second = keyOf(await createAsync("Desk tablet"));

        Assert.NotEqual(first, second);
    }

    /// <summary>The list shows device name, created time and on/off, and never a key or fingerprint.</summary>
    [Fact]
    public async Task Listing_links_shows_device_created_and_on_but_never_a_key()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var created = await createAsync("Kitchen display");
        var key = keyOf(created);

        using var response = await sendAsync(HttpMethod.Get, LinksPath, sameOrigin);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(key, body);
        Assert.DoesNotContain(fingerprintOf(key), body, StringComparison.OrdinalIgnoreCase);

        var listed = JsonDocument.Parse(body).RootElement.EnumerateArray()
            .Single(l => l.GetProperty("id").GetString() == created.GetProperty("id").GetString());
        Assert.Equal("Kitchen display", listed.GetProperty("deviceName").GetString());
        Assert.True(listed.GetProperty("on").GetBoolean());
        var createdAt = listed.GetProperty("createdUtc").GetDateTimeOffset();
        Assert.InRange(createdAt, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(["createdUtc", "deviceName", "id", "on"], listed.EnumerateObject().Select(p => p.Name).Order());
    }

    /// <summary>The store file holds the key's SHA-256 fingerprint and never the key itself.</summary>
    [Fact]
    public async Task The_store_holds_only_a_sha256_fingerprint_of_each_key()
    {
        var key = keyOf(await createAsync("Laptop"));

        var stored = await File.ReadAllTextAsync(server.GlanceLinksPath);

        Assert.DoesNotContain(key, stored);
        Assert.Contains(fingerprintOf(key), stored, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>No log line, at any level, carries a key.</summary>
    [Fact]
    public async Task No_key_is_ever_logged()
    {
        var key = keyOf(await createAsync("Second monitor"));
        using var _ = await sendAsync(HttpMethod.Get, LinksPath, sameOrigin);

        Assert.NotEmpty(server.LogMessages);
        Assert.DoesNotContain(server.LogMessages, message => message.Contains(key, StringComparison.Ordinal));
    }

    /// <summary>Links survive a restart: a new server on the same file lists them.</summary>
    [Fact]
    public async Task Links_are_kept_when_wren_restarts()
    {
        var created = await createAsync("Restart check");

        var restarted = await server.StartAnotherOnSameStoreAsync();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{restarted.Port}{LinksPath}");
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            using var response = await restarted.SendAsync(request);
            var listed = await response.Content.ReadFromJsonAsync<JsonElement>();

            Assert.Contains(listed.EnumerateArray(), l => l.GetProperty("id").GetString() == created.GetProperty("id").GetString());
        }
        finally
        {
            await restarted.DisposeAsync();
        }
    }

    /// <summary>By default the store lives in Mike's local app data folder, outside the repo.</summary>
    [Fact]
    public void The_default_store_is_in_local_app_data_outside_the_repo()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var path = Path.GetFullPath(GlanceLinkStore.DefaultPath);

        Assert.StartsWith(Path.Combine(localAppData, "Wren") + Path.DirectorySeparatorChar, path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(".json", Path.GetExtension(path));
        Assert.DoesNotContain(repoRoot(), path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Turning a link off shows as off in the very next list.</summary>
    [Fact]
    public async Task Turning_a_link_off_is_reflected_in_the_list_at_once()
    {
        var created = await createAsync("Old tablet");
        var id = created.GetProperty("id").GetString();

        using var turnOff = await sendAsync(HttpMethod.Post, $"{LinksPath}/{id}/turn-off", sameOrigin);
        Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);

        using var response = await sendAsync(HttpMethod.Get, LinksPath, sameOrigin);
        var listed = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(l => l.GetProperty("id").GetString() == id);
        Assert.False(listed.GetProperty("on").GetBoolean());
    }

    /// <summary>Turning off a link that doesn't exist is a 404.</summary>
    [Fact]
    public async Task Turning_off_an_unknown_link_is_not_found()
    {
        using var response = await sendAsync(HttpMethod.Post, $"{LinksPath}/{Guid.NewGuid()}/turn-off", sameOrigin);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A device name is required and kept to a sensible length.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Creating_a_link_needs_a_device_name(string? deviceName)
    {
        using var response = await sendAsync(HttpMethod.Post, LinksPath, sameOrigin, new { deviceName });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>A device name of 100 characters is fine; 101 is refused.</summary>
    [Fact]
    public async Task A_device_name_is_at_most_100_characters()
    {
        using var longest = await sendAsync(HttpMethod.Post, LinksPath, sameOrigin, new { deviceName = new string('x', 100) });
        using var tooLong = await sendAsync(HttpMethod.Post, LinksPath, sameOrigin, new { deviceName = new string('x', 101) });

        Assert.Equal(HttpStatusCode.Created, longest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    /// <summary>A request whose Origin is Wren's own, with no Sec-Fetch-Site, is accepted (127.0.0.1 too).</summary>
    [Fact]
    public async Task Settings_accepts_wrens_own_origin()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}{LinksPath}")
        {
            Content = JsonContent.Create(new { deviceName = "Own origin" }),
        };
        request.Headers.Host = $"127.0.0.1:{server.Port}";
        request.Headers.Add("Origin", $"http://127.0.0.1:{server.Port}");
        using var response = await server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>Every Settings request from anywhere but Wren's own pages is refused and changes nothing.</summary>
    [Theory]
    [MemberData(nameof(ForeignRequests))]
    public async Task Settings_refuses_requests_not_from_wrens_own_pages(string method, string path, string headers)
    {
        var target = await createAsync("Must stay on");
        var countBefore = await countLinksAsync();

        using var response = await sendAsync(
            new HttpMethod(method),
            path.Replace("{id}", target.GetProperty("id").GetString()),
            request => applyHeaders(request, headers),
            method == "POST" && !path.Contains("turn-off") ? new { deviceName = "Planted by another site" } : null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        Assert.Equal(countBefore, await countLinksAsync());
        Assert.True(await isOnAsync(target.GetProperty("id").GetString()!));
    }

    /// <summary>Any state-changing request outside Settings from a foreign origin is refused too.</summary>
    [Theory]
    [InlineData("POST", "origin:https://evil.example")]
    [InlineData("PUT", "site:cross-site")]
    [InlineData("DELETE", "origin:https://evil.example")]
    [InlineData("PATCH", "none")]
    public async Task Every_state_changing_request_from_elsewhere_is_refused(string method, string headers)
    {
        using var response = await sendAsync(new HttpMethod(method), "/api/health", request => applyHeaders(request, headers));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Reads outside Settings don't need an origin: the health check still answers.</summary>
    [Fact]
    public async Task Reads_outside_settings_are_not_guarded()
    {
        using var response = await server.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Requests a browser would send from another site, or with no proof of origin at all.</summary>
    public static TheoryData<string, string, string> ForeignRequests()
    {
        var data = new TheoryData<string, string, string>();
        string[][] endpoints = [["GET", LinksPath], ["POST", LinksPath], ["POST", $"{LinksPath}/{{id}}/turn-off"]];
        string[] headerSets =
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
        foreach (var endpoint in endpoints)
            foreach (var headers in headerSets)
                data.Add(endpoint[0], endpoint[1], headers);
        return data;
    }

    private static void sameOrigin(HttpRequestMessage request) => request.Headers.Add("Sec-Fetch-Site", "same-origin");

    private static void applyHeaders(HttpRequestMessage request, string headers)
    {
        foreach (var header in headers.Split('|'))
        {
            if (header.StartsWith("origin:"))
                request.Headers.Add("Origin", header["origin:".Length..]);
            else if (header.StartsWith("site:"))
                request.Headers.Add("Sec-Fetch-Site", header["site:".Length..]);
        }
    }

    private async Task<HttpResponseMessage> sendAsync(HttpMethod method, string path, Action<HttpRequestMessage> configure, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{server.Port}{path}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        configure(request);
        return await server.SendAsync(request);
    }

    private async Task<JsonElement> createAsync(string deviceName)
    {
        using var response = await sendAsync(HttpMethod.Post, LinksPath, sameOrigin, new { deviceName });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> countLinksAsync()
    {
        using var response = await sendAsync(HttpMethod.Get, LinksPath, sameOrigin);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength();
    }

    private async Task<bool> isOnAsync(string id)
    {
        using var response = await sendAsync(HttpMethod.Get, LinksPath, sameOrigin);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(l => l.GetProperty("id").GetString() == id).GetProperty("on").GetBoolean();
    }

    private static string keyOf(JsonElement created)
    {
        var link = created.GetProperty("link").GetString()!;
        return link[(link.IndexOf("#k=", StringComparison.Ordinal) + 3)..];
    }

    private static string fingerprintOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static string repoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Wren.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Wren.slnx not found above the test output");
    }
}
