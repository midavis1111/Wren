using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Connecting an AWS account (#23): a profile and region, checked against AWS (faked behind the credentials piece),
/// saved without keys.
/// </summary>
public sealed class AwsAccountTests : SettingsTestKit
{
    /// <summary>The profiles list names every profile in the AWS files, its kind and region, and never a key.</summary>
    [Fact]
    public async Task The_profiles_list_names_the_profiles_in_the_aws_config_and_never_any_keys()
    {
        var profiles = (await ReadAsync("GET", "/aws/profiles")).EnumerateArray().ToDictionary(profile => profile.GetProperty("name").GetString()!);

        Assert.Equal(["lh-sso", "wren-laurenshope", "wren-morningword"], profiles.Keys.Order());
        Assert.Equal("keys", profiles["wren-laurenshope"].GetProperty("kind").GetString());
        Assert.Equal("us-west-2", profiles["wren-laurenshope"].GetProperty("region").GetString());
        Assert.Equal("us-east-1", profiles["wren-morningword"].GetProperty("region").GetString());
        Assert.Equal("sso", profiles["lh-sso"].GetProperty("kind").GetString());
        Assert.Equal("111122223333", profiles["lh-sso"].GetProperty("account").GetString());
        assertNoKeys(Answers);
    }

    /// <summary>A profile AWS takes is saved with its name, profile and region, and the check answers its pipelines.</summary>
    [Fact]
    public async Task Adding_a_profile_aws_accepts_saves_its_name_profile_and_region_and_answers_its_pipeline_count()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;

        var result = await AddAwsAsync("wren-laurenshope", "us-west-2", "AWS · Lauren's Hope");

        Assert.Equal("ok", result.GetProperty("state").GetString());
        var account = result.GetProperty("account");
        Assert.Equal("aws", account.GetProperty("provider").GetString());
        Assert.Equal("AWS · Lauren's Hope", account.GetProperty("name").GetString());
        Assert.Equal("wren-laurenshope", account.GetProperty("profile").GetString());
        Assert.Equal("keys", account.GetProperty("profileKind").GetString());
        Assert.Equal("us-west-2", account.GetProperty("region").GetString());
        Assert.Equal("083728616419", account.GetProperty("accountNumber").GetString());
        Assert.Equal("wren-laurenshope", account.GetProperty("signedInAs").GetString());
        Assert.Equal(16, account.GetProperty("pipelineCount").GetInt32());
        Assert.Equal("ok", account.GetProperty("health").GetProperty("state").GetString());
        Assert.Equal(["wren-laurenshope us-west-2 sts:GetCallerIdentity", "wren-laurenshope us-west-2 codepipeline:ListPipelines"], Aws.Calls);

        var listed = Assert.Single(await AccountsAsync());
        Assert.Equal(account.GetProperty("id").GetString(), listed.GetProperty("id").GetString());
        Assert.Equal(16, listed.GetProperty("pipelineCount").GetInt32());
        Assert.Contains("wren-laurenshope", AccountsFile);
        Assert.Contains("us-west-2", AccountsFile);
    }

    /// <summary>A role's name is who it signs in as, not its session.</summary>
    [Fact]
    public async Task An_assumed_role_signs_in_as_the_role()
    {
        Aws.Accounts["lh-sso"] = new FakeAwsAccount("111122223333", "arn:aws:sts::111122223333:assumed-role/WrenRead/mike", 3);

        var result = await AddAwsAsync("lh-sso", "us-east-2");

        var account = result.GetProperty("account");
        Assert.Equal("WrenRead", account.GetProperty("signedInAs").GetString());
        Assert.Equal("sso", account.GetProperty("profileKind").GetString());
    }

    /// <summary>Name left empty: "AWS · " and the profile, with the region after it when that is in use.</summary>
    [Fact]
    public async Task An_account_added_with_no_name_is_named_from_its_profile()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;

        var first = await AddAwsAsync("wren-laurenshope", "us-west-2");
        var second = await AddAwsAsync("wren-laurenshope", "us-east-1");

        Assert.Equal("AWS · wren-laurenshope", first.GetProperty("account").GetProperty("name").GetString());
        Assert.Equal("AWS · wren-laurenshope in us-east-1", second.GetProperty("account").GetProperty("name").GetString());
    }

    /// <summary>A profile that isn't on this PC is named, never asked of AWS, and nothing is saved.</summary>
    [Fact]
    public async Task A_profile_not_on_this_pc_is_profile_not_found_and_saves_nothing()
    {
        var result = await AddAwsAsync("wren-nowhere", "us-west-2");

        Assert.Equal("failed", result.GetProperty("state").GetString());
        var failure = result.GetProperty("failure");
        Assert.Equal("profileNotFound", failure.GetProperty("kind").GetString());
        Assert.Equal("wren-nowhere", failure.GetProperty("profile").GetString());
        Assert.Empty(Aws.Calls);
        Assert.Empty(await AccountsAsync());
        Assert.False(File.Exists(Path.Combine(DataFolder, "accounts.json")));
    }

    /// <summary>AccessDenied is named with the action AWS refused, and nothing is saved.</summary>
    [Theory]
    [InlineData("sts:GetCallerIdentity")]
    [InlineData("codepipeline:ListPipelines")]
    public async Task Access_denied_is_named_with_its_action_and_saves_nothing(string action)
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope with { DeniedAction = action };

        var result = await AddAwsAsync("wren-laurenshope", "us-west-2");

        var failure = result.GetProperty("failure");
        Assert.Equal("accessDenied", failure.GetProperty("kind").GetString());
        Assert.Equal(action, failure.GetProperty("action").GetString());
        Assert.Empty(await AccountsAsync());
        Assert.False(File.Exists(Path.Combine(DataFolder, "accounts.json")));
    }

    /// <summary>No answer from AWS is unreachable, and nothing is saved.</summary>
    [Fact]
    public async Task No_answer_from_aws_is_unreachable_and_saves_nothing()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope with { Unreachable = true };

        var result = await AddAwsAsync("wren-laurenshope", "us-west-2");

        Assert.Equal("unreachable", result.GetProperty("failure").GetProperty("kind").GetString());
        Assert.Empty(await AccountsAsync());
    }

    /// <summary>An add with no profile or no region (or not a region's shape) is refused before any check.</summary>
    [Theory]
    [InlineData("", "us-west-2")]
    [InlineData("wren-laurenshope", "")]
    [InlineData("wren-laurenshope", "us-west-2/../x")]
    public async Task An_add_without_a_profile_or_region_is_a_bad_request(string profile, string region)
    {
        await ReadAsync("POST", "/accounts/aws", new { name = "", profile, region }, HttpStatusCode.BadRequest);

        Assert.Empty(Aws.Calls);
    }

    /// <summary>Nothing saved or answered holds a key from the AWS files, through every AWS call Settings makes.</summary>
    [Fact]
    public async Task No_key_is_saved_or_answered()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        Aws.Accounts["wren-morningword"] = MorningWord;

        await ReadAsync("GET", "/aws/profiles");
        var id = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;
        await ChangeAwsAsync(id, "wren-morningword", "us-east-1");
        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);
        await SettingsAsync();
        await AddAwsAsync("wren-nowhere", "us-west-2");

        Assert.NotEmpty(Answers);
        assertNoKeys([.. Answers, AccountsFile]);
    }

    /// <summary>A saved account AWS stops letting in is failing from that first failed check, with its reason.</summary>
    [Fact]
    public async Task A_saved_account_aws_starts_denying_is_failing_since_the_first_failed_check()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        var id = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString();
        Aws.Accounts["wren-laurenshope"] = LaurensHope with { DeniedAction = "codepipeline:ListPipelines" };

        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        var first = Assert.Single(await AccountsAsync());
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);
        var second = Assert.Single(await AccountsAsync());

        Assert.Equal("failing", first.GetProperty("health").GetProperty("state").GetString());
        Assert.Equal("accessDenied", first.GetProperty("health").GetProperty("reason").GetString());
        Assert.Equal(first.GetProperty("health").GetProperty("since").GetString(), second.GetProperty("health").GetProperty("since").GetString());
        // What the last good check found stays shown.
        Assert.Equal(16, second.GetProperty("pipelineCount").GetInt32());

        Aws.Accounts["wren-laurenshope"] = LaurensHope with { Pipelines = 17 };
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);
        var healed = Assert.Single(await AccountsAsync());
        Assert.Equal("ok", healed.GetProperty("health").GetProperty("state").GetString());
        Assert.Equal(17, healed.GetProperty("pipelineCount").GetInt32());
    }

    /// <summary>A profile deleted from the AWS config after the account was saved fails as profile not found.</summary>
    [Fact]
    public async Task A_saved_profile_gone_from_the_config_is_failing_as_profile_not_found()
    {
        Aws.Accounts["wren-morningword"] = MorningWord;
        var id = (await AddAwsAsync("wren-morningword", "us-east-1")).GetProperty("account").GetProperty("id").GetString();
        var config = Path.Combine(Path.GetDirectoryName(AwsCredentialsFile)!, "config");
        File.WriteAllText(AwsCredentialsFile, "");
        File.WriteAllText(config, "");

        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);

        var health = Assert.Single(await AccountsAsync()).GetProperty("health");
        Assert.Equal("failing", health.GetProperty("state").GetString());
        Assert.Equal("profileNotFound", health.GetProperty("reason").GetString());
    }

    /// <summary>Change checks the new profile and region first, then swaps them in, keeping the account's id and name.</summary>
    [Fact]
    public async Task Change_swaps_the_profile_and_region_after_a_passing_check()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        Aws.Accounts["wren-morningword"] = MorningWord;
        var id = (await AddAwsAsync("wren-laurenshope", "us-west-2", "AWS · work")).GetProperty("account").GetProperty("id").GetString()!;

        var result = await ChangeAwsAsync(id, "wren-morningword", "us-east-1");

        var account = result.GetProperty("account");
        Assert.Equal(id, account.GetProperty("id").GetString());
        Assert.Equal("AWS · work", account.GetProperty("name").GetString());
        Assert.Equal("wren-morningword", account.GetProperty("profile").GetString());
        Assert.Equal("us-east-1", account.GetProperty("region").GetString());
        Assert.Equal("829353080913", account.GetProperty("accountNumber").GetString());
        Assert.Equal(0, account.GetProperty("pipelineCount").GetInt32());
        Assert.Equal("wren-morningword", Assert.Single(await AccountsAsync()).GetProperty("profile").GetString());
    }

    /// <summary>A change that fails its check leaves the old profile and region in place.</summary>
    [Fact]
    public async Task A_failed_change_keeps_the_old_profile()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        var id = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;

        var result = await ChangeAwsAsync(id, "wren-nowhere", "us-east-1");

        Assert.Equal("profileNotFound", result.GetProperty("failure").GetProperty("kind").GetString());
        var account = Assert.Single(await AccountsAsync());
        Assert.Equal("wren-laurenshope", account.GetProperty("profile").GetString());
        Assert.Equal("us-west-2", account.GetProperty("region").GetString());
        Assert.Equal("ok", account.GetProperty("health").GetProperty("state").GetString());
    }

    /// <summary>A GitHub account has no profile to change.</summary>
    [Fact]
    public async Task Changing_the_profile_of_an_account_that_isnt_aws_is_not_found()
    {
        await ReadAsync("PUT", "/accounts/gh-nothing/aws", new { profile = "wren-laurenshope", region = "us-west-2" }, HttpStatusCode.NotFound);
    }

    /// <summary>A saved account survives a restart; remove deletes it from the list and the file.</summary>
    [Fact]
    public async Task A_saved_account_survives_a_restart_and_remove_deletes_it()
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        var id = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;

        await RestartAsync();
        var kept = Assert.Single(await AccountsAsync());
        Assert.Equal("wren-laurenshope", kept.GetProperty("profile").GetString());
        Assert.Equal(16, kept.GetProperty("pipelineCount").GetInt32());

        await ReadAsync("DELETE", $"/accounts/{id}?unwatch=false", expected: HttpStatusCode.NoContent);
        Assert.Empty(await AccountsAsync());
        Assert.DoesNotContain(id, AccountsFile);
    }

    /// <summary>Every AWS endpoint refuses a request from another site, or with no proof of origin, and reaches no AWS.</summary>
    [Theory]
    [InlineData("GET", "/aws/profiles", "origin:https://evil.example")]
    [InlineData("GET", "/aws/profiles", "site:cross-site")]
    [InlineData("POST", "/accounts/aws", "origin:https://evil.example")]
    [InlineData("POST", "/accounts/aws", "none")]
    [InlineData("PUT", "/accounts/aws-1/aws", "site:cross-site")]
    [InlineData("PUT", "/accounts/aws-1/aws", "origin:null")]
    [InlineData("POST", "/accounts/aws-1/check", "site:same-site")]
    [InlineData("DELETE", "/accounts/aws-1", "origin:https://evil.example")]
    public async Task Every_aws_endpoint_refuses_a_cross_site_request(string method, string path, string headers)
    {
        Aws.Accounts["wren-laurenshope"] = LaurensHope;
        using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{Server.Port}/api/settings{path}");
        Headers.Apply(request, headers);
        if (method is "POST" or "PUT")
            request.Content = System.Net.Http.Json.JsonContent.Create(new { name = "x", profile = "wren-laurenshope", region = "us-west-2" });

        using var response = await Server.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("wren-laurenshope", text);
        Assert.Empty(Aws.Calls);
        Assert.False(File.Exists(Path.Combine(DataFolder, "accounts.json")));
    }

    private static readonly FakeAwsAccount LaurensHope =new("083728616419", "arn:aws:iam::083728616419:user/wren-laurenshope", 16);

    private static readonly FakeAwsAccount MorningWord = new("829353080913", "arn:aws:iam::829353080913:user/wren-morningword", 0);

    private static void assertNoKeys(IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            foreach (var key in AwsKeys)
                Assert.DoesNotContain(key, text);
        }
    }
}
