using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>
/// Connecting a GitHub account (#22): the token is checked against GitHub, saved encrypted, and never answered back.
/// </summary>
public sealed class GitHubAccountTests : SettingsTestKit
{
    private const string Token = "github_pat_11AAAAAAA0fakeTokenForWrenTestsOnly_a7Q2";

    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    /// <summary>A token the fake GitHub accepts is saved, and the check answers what it found.</summary>
    [Fact]
    public async Task Adding_a_token_github_accepts_saves_it_and_answers_its_owner_repo_count_expiry_and_last_four()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);

        var result = await AddGitHubAsync(Token, "GitHub · work");

        Assert.Equal("ok", result.GetProperty("state").GetString());
        var account = result.GetProperty("account");
        Assert.Equal("github", account.GetProperty("provider").GetString());
        Assert.Equal("GitHub · work", account.GetProperty("name").GetString());
        Assert.Equal("mdavis-lh", account.GetProperty("login").GetString());
        Assert.Equal("laurenshope", account.GetProperty("owner").GetString());
        Assert.Equal(12, account.GetProperty("repoCount").GetInt32());
        Assert.Equal("a7Q2", account.GetProperty("tokenLast4").GetString());
        assertSameSecond(InNinetyDays, account.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal("ok", account.GetProperty("health").GetProperty("state").GetString());

        var listed = Assert.Single(await AccountsAsync());
        Assert.Equal(account.GetProperty("id").GetString(), listed.GetProperty("id").GetString());
        Assert.Equal(12, listed.GetProperty("repoCount").GetInt32());
    }

    /// <summary>Name left empty: the account is named from what the check found.</summary>
    [Fact]
    public async Task An_account_added_with_no_name_is_named_from_its_login()
    {
        GitHub.Tokens[Token] = new FakeToken("midavis1111", "midavis1111", 3, InNinetyDays);

        var result = await AddGitHubAsync(Token);

        Assert.Equal("GitHub · midavis1111", result.GetProperty("account").GetProperty("name").GetString());
    }

    /// <summary>Every repo counts, past GitHub's first page.</summary>
    [Fact]
    public async Task The_repo_count_follows_every_page()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 230, InNinetyDays);

        var result = await AddGitHubAsync(Token);

        Assert.Equal(230, result.GetProperty("account").GetProperty("repoCount").GetInt32());
    }

    /// <summary>A token GitHub turns away is a bad token, and nothing is saved.</summary>
    [Fact]
    public async Task A_token_github_rejects_is_a_bad_token_and_saves_nothing()
    {
        var result = await AddGitHubAsync("github_pat_not_one_github_knows");

        Assert.Equal("failed", result.GetProperty("state").GetString());
        Assert.Equal("badToken", result.GetProperty("failure").GetProperty("kind").GetString());
        Assert.Empty(await AccountsAsync());
        Assert.False(File.Exists(Path.Combine(DataFolder, "accounts.json")));
    }

    /// <summary>An expired token is named expired, and nothing is saved.</summary>
    [Fact]
    public async Task An_expired_token_is_named_expired_and_saves_nothing()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, DateTimeOffset.UtcNow.AddDays(-2), Expired: true);

        var result = await AddGitHubAsync(Token);

        Assert.Equal("failed", result.GetProperty("state").GetString());
        var failure = result.GetProperty("failure");
        Assert.Equal("expired", failure.GetProperty("kind").GetString());
        Assert.True(failure.TryGetProperty("endedAt", out _));
        Assert.Empty(await AccountsAsync());
    }

    /// <summary>A token that can't read Actions fails the check and is not saved.</summary>
    [Fact]
    public async Task A_token_that_cant_read_actions_is_missing_permissions()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays, CanReadActions: false);

        var result = await AddGitHubAsync(Token);

        var failure = result.GetProperty("failure");
        Assert.Equal("missingPermissions", failure.GetProperty("kind").GetString());
        Assert.Equal(["Actions: read"], failure.GetProperty("missing").EnumerateArray().Select(item => item.GetString()));
        Assert.Empty(await AccountsAsync());
    }

    /// <summary>The file holds no plain token, and the token reads back intact after a restart.</summary>
    [Fact]
    public async Task The_token_is_saved_encrypted_and_reads_back_intact_after_a_restart()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString();

        Assert.DoesNotContain(Token, AccountsFile);
        Assert.DoesNotContain(Token["github_pat_".Length..], AccountsFile);

        await RestartAsync();
        GitHub.Calls.Clear();
        // Only the real token passes: a check that passes after the restart read it back whole.
        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);

        var account = Assert.Single(await AccountsAsync());
        Assert.Equal("ok", account.GetProperty("health").GetProperty("state").GetString());
        Assert.All(GitHub.Calls, header => Assert.Equal($"Bearer {Token}", header));
        Assert.NotEmpty(GitHub.Calls);
    }

    /// <summary>A check that fails after an account was saved marks it failing, from that first failure.</summary>
    [Fact]
    public async Task A_saved_token_github_stops_taking_is_failing_since_the_first_failed_check()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString();
        GitHub.Tokens.Clear();

        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        var first = Assert.Single(await AccountsAsync()).GetProperty("health");
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);
        var second = Assert.Single(await AccountsAsync()).GetProperty("health");

        Assert.Equal("failing", first.GetProperty("state").GetString());
        Assert.Equal("badToken", first.GetProperty("reason").GetString());
        Assert.Equal(first.GetProperty("since").GetString(), second.GetProperty("since").GetString());
    }

    /// <summary>Replace checks the new token first, then swaps it in; the old one no longer reads.</summary>
    [Fact]
    public async Task Replace_swaps_the_token_after_a_passing_check()
    {
        const string newToken = "github_pat_22BBBBBBB0secondTokenForWrenTests_Zk9w";
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        GitHub.Tokens[newToken] = new FakeToken("mdavis-lh", "laurenshope", 14, InNinetyDays);
        var id = (await AddGitHubAsync(Token, "GitHub · work")).GetProperty("account").GetProperty("id").GetString()!;

        var result = await ReplaceTokenAsync(id, newToken);

        var account = result.GetProperty("account");
        Assert.Equal(id, account.GetProperty("id").GetString());
        Assert.Equal("GitHub · work", account.GetProperty("name").GetString());
        Assert.Equal("Zk9w", account.GetProperty("tokenLast4").GetString());
        Assert.Equal(14, account.GetProperty("repoCount").GetInt32());

        GitHub.Tokens.TryRemove(Token, out _);
        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        Assert.Equal("ok", Assert.Single(await AccountsAsync()).GetProperty("health").GetProperty("state").GetString());
    }

    /// <summary>A replacement that fails its check leaves the old token in place.</summary>
    [Fact]
    public async Task A_failed_replace_keeps_the_old_token()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString()!;

        var result = await ReplaceTokenAsync(id, "github_pat_not_one_github_knows_XXXX");

        Assert.Equal("badToken", result.GetProperty("failure").GetProperty("kind").GetString());
        var account = Assert.Single(await AccountsAsync());
        Assert.Equal("a7Q2", account.GetProperty("tokenLast4").GetString());
        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        Assert.Equal("ok", Assert.Single(await AccountsAsync()).GetProperty("health").GetProperty("state").GetString());
    }

    /// <summary>Remove deletes the account, from the list and the file.</summary>
    [Fact]
    public async Task Remove_deletes_the_account()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString();

        await ReadAsync("DELETE", $"/accounts/{id}?unwatch=false", expected: HttpStatusCode.NoContent);

        Assert.Empty(await AccountsAsync());
        Assert.DoesNotContain(id!, AccountsFile);
        await RestartAsync();
        Assert.Empty(await AccountsAsync());
    }

    /// <summary>Renaming keeps everything else.</summary>
    [Fact]
    public async Task Rename_changes_only_the_name()
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString();

        await ReadAsync("PUT", $"/accounts/{id}", new { name = "Work GitHub" }, HttpStatusCode.NoContent);

        var account = Assert.Single(await AccountsAsync());
        Assert.Equal("Work GitHub", account.GetProperty("name").GetString());
        Assert.Equal("a7Q2", account.GetProperty("tokenLast4").GetString());
    }

    /// <summary>
    /// Expiring soon within 7 days of the end (spec #20 moved it from 14 after the Settings walk, to match the
    /// boards); further off is OK.
    /// </summary>
    [Theory]
    [InlineData(5, "expiringSoon")]
    [InlineData(8, "ok")]
    public async Task A_token_near_its_end_is_expiring_soon(int daysLeft, string state)
    {
        var ends = DateTimeOffset.UtcNow.AddDays(daysLeft);
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, ends);

        await AddGitHubAsync(Token);

        var health = Assert.Single(await AccountsAsync()).GetProperty("health");
        Assert.Equal(state, health.GetProperty("state").GetString());
        if (state == "expiringSoon")
            assertSameSecond(ends, health.GetProperty("expiresAt").GetDateTimeOffset());
    }

    /// <summary>No answer from any Settings endpoint carries the token, or any part of it but the last four.</summary>
    [Fact]
    public async Task No_answer_contains_the_token()
    {
        const string newToken = "github_pat_22BBBBBBB0secondTokenForWrenTests_Zk9w";
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        GitHub.Tokens[newToken] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);

        var id = (await AddGitHubAsync(Token)).GetProperty("account").GetProperty("id").GetString()!;
        await SettingsAsync();
        await ReplaceTokenAsync(id, newToken);
        await ReadAsync("POST", $"/accounts/{id}/check", expected: HttpStatusCode.NoContent);
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);
        await ReadAsync("PUT", $"/accounts/{id}", new { name = "Renamed" }, HttpStatusCode.NoContent);
        await SettingsAsync();
        await AddGitHubAsync("github_pat_not_one_github_knows_XXXX");

        Assert.NotEmpty(Answers);
        foreach (var answer in Answers)
        {
            Assert.DoesNotContain(Token[..^4], answer);
            Assert.DoesNotContain(newToken[..^4], answer);
            Assert.DoesNotContain("github_pat_", answer);
        }
    }

    /// <summary>Every accounts endpoint refuses a request from another site, or with no proof of origin.</summary>
    [Theory]
    [InlineData("GET", "", "origin:https://evil.example")]
    [InlineData("GET", "/checks/anything", "site:cross-site")]
    [InlineData("POST", "/accounts/github", "origin:https://evil.example")]
    [InlineData("POST", "/accounts/github", "none")]
    [InlineData("PUT", "/accounts/gh-1/token", "site:cross-site")]
    [InlineData("PUT", "/accounts/gh-1", "site:same-site")]
    [InlineData("POST", "/accounts/gh-1/check", "origin:null")]
    [InlineData("POST", "/check", "site:cross-site")]
    [InlineData("DELETE", "/accounts/gh-1", "origin:https://evil.example")]
    public async Task Every_accounts_endpoint_refuses_a_cross_site_request(string method, string path, string headers)
    {
        GitHub.Tokens[Token] = new FakeToken("mdavis-lh", "laurenshope", 12, InNinetyDays);
        using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{Server.Port}/api/settings{path}");
        Headers.Apply(request, headers);
        if (method is "POST" or "PUT")
            request.Content = System.Net.Http.Json.JsonContent.Create(new { name = "x", token = Token });

        using var response = await Server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(GitHub.Calls);
        Assert.False(File.Exists(Path.Combine(DataFolder, "accounts.json")));
    }

    private static void assertSameSecond(DateTimeOffset expected, DateTimeOffset actual) =>
        Assert.True(Math.Abs((expected - actual).TotalSeconds) < 1, $"Expected {expected:O}, got {actual:O}");
}
