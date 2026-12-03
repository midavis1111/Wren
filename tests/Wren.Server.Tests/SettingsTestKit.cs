using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// A Wren host pointed at a fake GitHub, and the calls Settings' pages make, sent as Wren's own pages send them.
/// </summary>
public abstract class SettingsTestKit : IAsyncLifetime
{
    /// <summary>The GitHub every host in the test reads from.</summary>
    protected FakeGitHub GitHub { get; } = new();

    /// <summary>The running host; a test may replace it with <see cref="RestartAsync"/>.</summary>
    protected RunningServer Server { get; private set; } = null!;

    /// <summary>Where the hosts save their settings.</summary>
    protected string DataFolder { get; } = RunningServer.NewDataFolder();

    /// <summary>Where the host's GitHub client points; the fake unless a test says otherwise.</summary>
    protected virtual string GitHubUrl => GitHub.Url;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await GitHub.InitializeAsync();
        Server = await startAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Server.DisposeAsync();
        await GitHub.DisposeAsync();
        if (Directory.Exists(DataFolder))
            Directory.Delete(DataFolder, recursive: true);
    }

    /// <summary>Stops the host and starts a new one on the same data folder.</summary>
    protected async Task RestartAsync()
    {
        await Server.DisposeAsync();
        Server = await startAsync();
    }

    private async Task<RunningServer> startAsync()
    {
        var url = GitHubUrl;
        var server = new RunningServer
        {
            DataFolder = DataFolder,
            KeepDataFolder = true,
            Configure = builder => builder.Configuration["Wren:GitHub:ApiUrl"] = url,
        };
        await server.InitializeAsync();
        return server;
    }

    /// <summary>The accounts file as saved.</summary>
    protected string AccountsFile => File.ReadAllText(Path.Combine(DataFolder, "accounts.json"));

    /// <summary>Sends a request as one of Wren's pages would, with an optional JSON body.</summary>
    protected async Task<HttpResponseMessage> SendAsync(string method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{Server.Port}/api/settings{path}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await Server.SendAsync(request);
    }

    /// <summary>Every answer body this test read, to check none of them carries a token.</summary>
    protected List<string> Answers { get; } = [];

    /// <summary>Sends a request and reads its answer, failing the test on anything but <paramref name="expected"/>.</summary>
    protected async Task<JsonElement> ReadAsync(string method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await SendAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync();
        Answers.Add(text);
        Assert.True(response.StatusCode == expected, $"{method} {path} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>GET /api/settings.</summary>
    protected Task<JsonElement> SettingsAsync() => ReadAsync("GET", "");

    /// <summary>Follows a check until it ends, as the page polls it.</summary>
    protected async Task<JsonElement> FollowAsync(JsonElement started)
    {
        var checkId = started.GetProperty("checkId").GetString();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var result = await ReadAsync("GET", $"/checks/{checkId}");
            if (result.GetProperty("state").GetString() != "running")
                return result;
            Assert.True(DateTime.UtcNow < deadline, "The check never ended");
            await Task.Delay(25);
        }
    }

    /// <summary>Adds a GitHub account and follows its check to the end.</summary>
    protected async Task<JsonElement> AddGitHubAsync(string token, string name = "")
    {
        var started = await ReadAsync("POST", "/accounts/github", new { name, token }, HttpStatusCode.Accepted);
        return await FollowAsync(started);
    }

    /// <summary>Replaces an account's token and follows its check to the end.</summary>
    protected async Task<JsonElement> ReplaceTokenAsync(string id, string token)
    {
        var started = await ReadAsync("PUT", $"/accounts/{id}/token", new { token }, HttpStatusCode.Accepted);
        return await FollowAsync(started);
    }

    /// <summary>The accounts GET /api/settings lists.</summary>
    protected async Task<JsonElement[]> AccountsAsync() => (await SettingsAsync()).GetProperty("accounts").EnumerateArray().ToArray();
}
