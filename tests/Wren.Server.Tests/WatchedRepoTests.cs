using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>Picking watched repos from the GitHub accounts (#24), through the running host with GitHub faked on loopback.</summary>
public sealed class WatchedRepoTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string PersonalToken = "github_pat_11PERSONAL0fakeTokenForWrenTestsOnly_pe02";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    private async Task<(string Work, string Personal)> addBothAsync()
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        GitHub.Tokens[PersonalToken] = new FakeToken("midavis1111", "midavis1111", 2, InNinetyDays);
        var work = (await AddGitHubAsync(WorkToken, "GitHub · work")).GetProperty("account").GetProperty("id").GetString()!;
        var personal = (await AddGitHubAsync(PersonalToken, "GitHub · personal")).GetProperty("account").GetProperty("id").GetString()!;
        return (work, personal);
    }

    private async Task watchAsync(params string[] repos) =>
        await ReadAsync("PUT", "/watched", new { repos }, HttpStatusCode.NoContent);

    private async Task<JsonElement[]> WatchedAsync() => (await SettingsAsync()).GetProperty("watched").EnumerateArray().ToArray();

    /// <summary>With two GitHub accounts, the candidate list shows each account's repos under it, marked watched or not.</summary>
    [Fact]
    public async Task Candidates_group_each_accounts_repos_under_it_marked_watched_or_not()
    {
        var (work, personal) = await addBothAsync();
        await watchAsync("midavis1111/repo-002");

        var groups = (await ReadAsync("GET", "/repos/candidates")).GetProperty("groups").EnumerateArray().ToArray();

        Assert.Equal(2, groups.Length);
        var workGroup = groups.Single(group => group.GetProperty("accountId").GetString() == work);
        var personalGroup = groups.Single(group => group.GetProperty("accountId").GetString() == personal);
        Assert.Equal("laurenshope", workGroup.GetProperty("owner").GetString());
        Assert.Equal(["laurenshope/repo-001", "laurenshope/repo-002", "laurenshope/repo-003"],
            workGroup.GetProperty("repos").EnumerateArray().Select(repo => repo.GetProperty("fullName").GetString()));
        Assert.Equal("midavis1111", personalGroup.GetProperty("owner").GetString());
        var picked = personalGroup.GetProperty("repos").EnumerateArray().ToArray();
        Assert.Equal(["repo-001", "repo-002"], picked.Select(repo => repo.GetProperty("repo").GetString()));
        Assert.Equal([false, true], picked.Select(repo => repo.GetProperty("watched").GetBoolean()));
        Assert.Equal("2026-11-30T14:10:00+00:00", picked[0].GetProperty("pushedAt").GetDateTimeOffset().ToString("yyyy-MM-dd'T'HH:mm:sszzz"));
    }

    /// <summary>Watching saves the repo with its name and the GitHub account that sees it, AWS none, and a restart keeps it.</summary>
    [Fact]
    public async Task Watching_a_repo_saves_it_with_its_account_and_survives_a_restart()
    {
        var (work, personal) = await addBothAsync();

        await watchAsync("laurenshope/repo-001", "midavis1111/repo-002");

        async Task check()
        {
            var watched = await WatchedAsync();
            Assert.Equal(["laurenshope/repo-001", "midavis1111/repo-002"], watched.Select(repo => repo.GetProperty("fullName").GetString()));
            Assert.Equal([work, personal], watched.Select(repo => repo.GetProperty("githubAccountId").GetString()));
            Assert.Equal("repo-001", watched[0].GetProperty("repo").GetString());
            Assert.Equal(JsonValueKind.Null, watched[0].GetProperty("awsAccountId").ValueKind);
            Assert.False(watched[0].GetProperty("cantRead").GetBoolean());
            Assert.Equal(["main"], watched[0].GetProperty("deployBranches").EnumerateArray().Select(branch => branch.GetProperty("name").GetString()));
        }
        await check();
        Assert.Contains("laurenshope/repo-001", File.ReadAllText(Path.Combine(DataFolder, "repos.json")));
        await RestartAsync();
        await check();
    }

    /// <summary>Unwatching, by the new list or by the repo's own address, drops the repo and a restart keeps it dropped.</summary>
    [Fact]
    public async Task Unwatching_a_repo_drops_it_and_survives_a_restart()
    {
        await addBothAsync();
        await watchAsync("laurenshope/repo-001", "laurenshope/repo-002", "midavis1111/repo-001");

        await watchAsync("laurenshope/repo-001", "laurenshope/repo-002");
        await ReadAsync("DELETE", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}", expected: HttpStatusCode.NoContent);

        await RestartAsync();
        Assert.Equal(["laurenshope/repo-002"], (await WatchedAsync()).Select(repo => repo.GetProperty("fullName").GetString()));
        await ReadAsync("DELETE", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}", expected: HttpStatusCode.NotFound);
    }

    /// <summary>A repo no account can see isn't watched, and nothing is saved for it.</summary>
    [Fact]
    public async Task Watching_a_repo_no_account_can_see_is_refused()
    {
        await addBothAsync();

        await ReadAsync("PUT", "/watched", new { repos = new[] { "laurenshope/repo-001", "someone-else/secret" } }, HttpStatusCode.BadRequest);

        Assert.Empty(await WatchedAsync());
    }

    /// <summary>A watched repo its account no longer lists is flagged "can't be read", not dropped, and reads again once seen.</summary>
    [Fact]
    public async Task A_watched_repo_missing_from_its_accounts_list_is_flagged_not_dropped()
    {
        await addBothAsync();
        await watchAsync("laurenshope/repo-001", "laurenshope/repo-002");

        GitHub.Hidden["laurenshope/repo-001"] = 0;
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);

        var watched = await WatchedAsync();
        Assert.Equal([true, false], watched.Select(repo => repo.GetProperty("cantRead").GetBoolean()));
        await RestartAsync();
        Assert.True((await WatchedAsync())[0].GetProperty("cantRead").GetBoolean());

        GitHub.Hidden.Clear();
        await ReadAsync("POST", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/check", expected: HttpStatusCode.NoContent);
        Assert.False((await WatchedAsync())[0].GetProperty("cantRead").GetBoolean());
    }

    /// <summary>Reading the candidate list also notices a watched repo that went missing.</summary>
    [Fact]
    public async Task Reading_the_candidates_flags_a_watched_repo_that_went_missing()
    {
        await addBothAsync();
        await watchAsync("laurenshope/repo-001");

        GitHub.Hidden["laurenshope/repo-001"] = 0;
        await ReadAsync("GET", "/repos/candidates");

        Assert.True(Assert.Single(await WatchedAsync()).GetProperty("cantRead").GetBoolean());
    }

    /// <summary>A GitHub that can't be reached tells nothing, so no repo is flagged.</summary>
    [Fact]
    public async Task An_unreachable_github_flags_nothing()
    {
        await addBothAsync();
        await watchAsync("laurenshope/repo-001");

        await GitHub.DisposeAsync();
        await ReadAsync("POST", "/check", expected: HttpStatusCode.NoContent);

        Assert.False(Assert.Single(await WatchedAsync()).GetProperty("cantRead").GetBoolean());
    }

    /// <summary>A watched repo's AWS account can be set to an AWS account, and cleared, and it stays across a restart.</summary>
    [Fact]
    public async Task A_watched_repos_aws_account_can_be_set_and_cleared()
    {
        await addBothAsync();
        Aws.Accounts["wren-laurenshope"] = new FakeAwsAccount("083728616419", "arn:aws:iam::083728616419:user/wren-laurenshope", 16);
        var aws = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;
        await watchAsync("laurenshope/repo-001");
        var address = $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/aws";

        await ReadAsync("PUT", address, new { awsAccountId = aws }, HttpStatusCode.NoContent);
        await RestartAsync();
        Assert.Equal(aws, Assert.Single(await WatchedAsync()).GetProperty("awsAccountId").GetString());

        await ReadAsync("PUT", address, new { awsAccountId = (string?)null }, HttpStatusCode.NoContent);
        Assert.Equal(JsonValueKind.Null, Assert.Single(await WatchedAsync()).GetProperty("awsAccountId").ValueKind);
    }

    /// <summary>Only an AWS account that exists can be set; a GitHub account or a stranger is refused, and an unwatched repo is 404.</summary>
    [Fact]
    public async Task Setting_an_aws_account_that_is_not_one_is_refused()
    {
        var (work, _) = await addBothAsync();
        await watchAsync("laurenshope/repo-001");
        var address = $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/aws";

        await ReadAsync("PUT", address, new { awsAccountId = work }, HttpStatusCode.BadRequest);
        await ReadAsync("PUT", address, new { awsAccountId = "aws-nope" }, HttpStatusCode.BadRequest);
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString("laurenshope/repo-009")}/aws", new { awsAccountId = (string?)null }, HttpStatusCode.NotFound);
        Assert.Equal(JsonValueKind.Null, Assert.Single(await WatchedAsync()).GetProperty("awsAccountId").ValueKind);
    }

    /// <summary>Removing an account answers the watched repos that use it; without unwatch they stay, with it they go.</summary>
    [Fact]
    public async Task Removing_an_account_reports_the_watched_repos_that_use_it()
    {
        var (work, personal) = await addBothAsync();
        await watchAsync("laurenshope/repo-001", "laurenshope/repo-002", "midavis1111/repo-001");

        var kept = await ReadAsync("DELETE", $"/accounts/{personal}?unwatch=false");
        Assert.Equal(["midavis1111/repo-001"], kept.GetProperty("broken").EnumerateArray().Select(repo => repo.GetString()));
        var left = await WatchedAsync();
        Assert.Equal(3, left.Length);
        Assert.True(left.Single(repo => repo.GetProperty("fullName").GetString() == "midavis1111/repo-001").GetProperty("cantRead").GetBoolean());

        var gone = await ReadAsync("DELETE", $"/accounts/{work}?unwatch=true");
        Assert.Equal(["laurenshope/repo-001", "laurenshope/repo-002"], gone.GetProperty("broken").EnumerateArray().Select(repo => repo.GetString()));
        Assert.Equal(["midavis1111/repo-001"], (await WatchedAsync()).Select(repo => repo.GetProperty("fullName").GetString()));
    }

    /// <summary>Removing an AWS account clears it from the watched repos that used it, and reports them.</summary>
    [Fact]
    public async Task Removing_an_aws_account_clears_it_from_its_watched_repos()
    {
        await addBothAsync();
        Aws.Accounts["wren-laurenshope"] = new FakeAwsAccount("083728616419", "arn:aws:iam::083728616419:user/wren-laurenshope", 16);
        var aws = (await AddAwsAsync("wren-laurenshope", "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;
        await watchAsync("laurenshope/repo-001");
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString("laurenshope/repo-001")}/aws", new { awsAccountId = aws }, HttpStatusCode.NoContent);

        var answer = await ReadAsync("DELETE", $"/accounts/{aws}?unwatch=false");

        Assert.Equal(["laurenshope/repo-001"], answer.GetProperty("broken").EnumerateArray().Select(repo => repo.GetString()));
        var repo = Assert.Single(await WatchedAsync());
        Assert.Equal(JsonValueKind.Null, repo.GetProperty("awsAccountId").ValueKind);
        Assert.False(repo.GetProperty("cantRead").GetBoolean());
    }

    /// <summary>A session from a repo that isn't watched still shows on the board, watched repos or not.</summary>
    [Fact]
    public async Task A_session_from_an_unwatched_repo_still_shows_on_the_board()
    {
        await addBothAsync();
        await watchAsync("laurenshope/repo-001");
        using var posted = await SessionEvents.PostAsync(Server, SessionEvents.Prompt("s-unwatched", "midavis1111/not-watched", "main"));
        Assert.True(posted.IsSuccessStatusCode, await posted.Content.ReadAsStringAsync());

        await using var stream = await BoardStream.OpenAsync(Server);
        var board = await stream.NextBoardAsync();

        Assert.NotNull(BoardStream.Session(board, "s-unwatched"));
        Assert.Contains(board.GetProperty("repos").EnumerateArray(), repo => repo.GetProperty("repo").GetString()!.Contains("not-watched"));
    }

    /// <summary>Every watched-repo endpoint refuses a request from another site, or with no proof of origin, and changes nothing.</summary>
    [Theory]
    [InlineData("GET", "/repos/candidates", "origin:https://evil.example")]
    [InlineData("GET", "/repos/candidates", "none")]
    [InlineData("PUT", "/watched", "site:cross-site")]
    [InlineData("PUT", "/watched/laurenshope%2Frepo-001/aws", "site:same-site")]
    [InlineData("DELETE", "/watched/laurenshope%2Frepo-001", "origin:https://evil.example")]
    [InlineData("POST", "/watched/laurenshope%2Frepo-001/check", "origin:null")]
    public async Task Every_watched_repo_endpoint_refuses_a_cross_site_request(string method, string path, string headers)
    {
        await addBothAsync();
        var callsBefore = GitHub.Calls.Count;
        using var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{Server.Port}/api/settings{path}");
        Headers.Apply(request, headers);
        if (method is "POST" or "PUT")
            request.Content = System.Net.Http.Json.JsonContent.Create(new { repos = new[] { "laurenshope/repo-001" }, awsAccountId = (string?)null });

        using var response = await Server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(callsBefore, GitHub.Calls.Count);
        Assert.False(File.Exists(Path.Combine(DataFolder, "repos.json")));
    }
}
