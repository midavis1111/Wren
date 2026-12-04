using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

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

    /// <summary>The one folder the host looks in for repos (Wren:Folders:Roots); empty until a test makes repos in it.</summary>
    protected string TestRoot { get; } = Path.Combine(RunningServer.NewDataFolder(), "repos");

    /// <summary>Where the host's GitHub client points; the fake unless a test says otherwise.</summary>
    protected virtual string GitHubUrl => GitHub.Url;

    /// <summary>The test's own AWS files: a credentials file with keys in it, and the config beside it.</summary>
    protected string AwsCredentialsFile { get; } = Path.Combine(RunningServer.NewDataFolder(), "aws", "credentials");

    /// <summary>AWS faked behind the credentials piece, reading profiles from <see cref="AwsCredentialsFile"/>.</summary>
    protected FakeAws Aws { get; }

    /// <summary>False runs the host on Wren's real credentials piece (still on the test's AWS files).</summary>
    protected virtual bool UseFakeAws => true;

    /// <summary>The access keys in the test's AWS files: no answer or saved file may hold any of them.</summary>
    protected static readonly string[] AwsKeys =
    [
        "AKIAWRENTESTKEY00001", "wrenTestSecretKeyForLaurensHope0000000001",
        "AKIAWRENTESTKEY00002", "wrenTestSecretKeyForMorningWord000000002",
    ];

    /// <summary>Makes the fakes; the host starts in <see cref="InitializeAsync"/>.</summary>
    protected SettingsTestKit() => Aws = new FakeAws(AwsCredentialsFile);

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        writeAwsFiles();
        await GitHub.InitializeAsync();
        Server = await startAsync();
    }

    private void writeAwsFiles()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AwsCredentialsFile)!);
        File.WriteAllText(AwsCredentialsFile, $"""
            [wren-laurenshope]
            aws_access_key_id = {AwsKeys[0]}
            aws_secret_access_key = {AwsKeys[1]}

            [wren-morningword]
            aws_access_key_id = {AwsKeys[2]}
            aws_secret_access_key = {AwsKeys[3]}
            """);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(AwsCredentialsFile)!, "config"), """
            [profile wren-laurenshope]
            region = us-west-2

            [profile wren-morningword]
            region = us-east-1

            [profile lh-sso]
            sso_start_url = https://example.awsapps.com/start
            sso_region = us-east-1
            sso_account_id = 111122223333
            sso_role_name = ReadOnly
            region = us-east-2
            """);
    }

    /// <inheritdoc />
    public virtual async Task DisposeAsync()
    {
        await Server.DisposeAsync();
        await GitHub.DisposeAsync();
        if (Directory.Exists(DataFolder))
            Directory.Delete(DataFolder, recursive: true);
        var awsFolder = Path.GetDirectoryName(Path.GetDirectoryName(AwsCredentialsFile))!;
        if (Directory.Exists(awsFolder))
            Directory.Delete(awsFolder, recursive: true);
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
            Configure = builder =>
            {
                builder.Configuration["Wren:GitHub:ApiUrl"] = url;
                builder.Configuration["Wren:Folders:Roots:0"] = TestRoot;
                builder.Configuration["Wren:Aws:CredentialsFile"] = AwsCredentialsFile;
                if (UseFakeAws)
                    builder.Services.AddSingleton<IAwsCredentials>(Aws);
                ConfigureHost(builder);
            },
        };
        await server.InitializeAsync();
        return server;
    }

    /// <summary>A test kit's own changes to the host, after the kit's: a clock, faster reads.</summary>
    protected virtual void ConfigureHost(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder)
    {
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

    /// <summary>Adds an AWS account and follows its check to the end.</summary>
    protected async Task<JsonElement> AddAwsAsync(string profile, string region, string name = "")
    {
        var started = await ReadAsync("POST", "/accounts/aws", new { name, profile, region }, HttpStatusCode.Accepted);
        return await FollowAsync(started);
    }

    /// <summary>Changes an AWS account's profile and region, and follows its check to the end.</summary>
    protected async Task<JsonElement> ChangeAwsAsync(string id, string profile, string region)
    {
        var started = await ReadAsync("PUT", $"/accounts/{id}/aws", new { profile, region }, HttpStatusCode.Accepted);
        return await FollowAsync(started);
    }

    /// <summary>The accounts GET /api/settings lists.</summary>
    protected async Task<JsonElement[]> AccountsAsync() => (await SettingsAsync()).GetProperty("accounts").EnumerateArray().ToArray();
}
