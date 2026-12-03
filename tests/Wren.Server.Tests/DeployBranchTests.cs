using System.Net;
using System.Text.Json;

namespace Wren.Server.Tests;

/// <summary>Each watched repo's deploy branches (#26): pre-filled by shape, then set by Mike.</summary>
public sealed class DeployBranchTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string PersonalToken = "github_pat_11PERSONAL0fakeTokenForWrenTestsOnly_pe02";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    private async Task addBothAsync()
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 4, InNinetyDays);
        GitHub.Tokens[PersonalToken] = new FakeToken("midavis1111", "midavis1111", 2, InNinetyDays);
        await AddGitHubAsync(WorkToken, "GitHub · work");
        await AddGitHubAsync(PersonalToken, "GitHub · personal");
    }

    private async Task<string[]> branchesOfAsync(string fullName)
    {
        var watched = (await SettingsAsync()).GetProperty("watched").EnumerateArray();
        var repo = watched.Single(entry => entry.GetProperty("fullName").GetString() == fullName);
        return [.. repo.GetProperty("deployBranches").EnumerateArray().Select(branch => branch.GetProperty("name").GetString()!)];
    }

    private static string branchesPath(string fullName) => $"/watched/{Uri.EscapeDataString(fullName)}/branches";

    /// <summary>
    /// A laurenshope repo with staging, production-admin and production on the remote gets the Lauren's Hope shape,
    /// with master in place of main where the repo has no main; a laurenshope repo with only master gets master.
    /// </summary>
    [Fact]
    public async Task A_laurenshope_repo_with_the_deploy_branches_gets_the_laurens_hope_shape()
    {
        await addBothAsync();
        GitHub.Branches["laurenshope/repo-001"] = ["issue-12", "main", "production", "production-admin", "staging"];
        GitHub.Branches["laurenshope/repo-002"] = ["master", "production", "production-admin", "staging"];
        GitHub.Branches["laurenshope/repo-003"] = ["master"];

        await ReadAsync("PUT", "/watched", new { repos = new[] { "laurenshope/repo-001", "laurenshope/repo-002", "laurenshope/repo-003" } }, HttpStatusCode.NoContent);

        Assert.Equal(["staging", "main", "production-admin", "production"], await branchesOfAsync("laurenshope/repo-001"));
        Assert.Equal(["staging", "master", "production-admin", "production"], await branchesOfAsync("laurenshope/repo-002"));
        Assert.Equal(["master"], await branchesOfAsync("laurenshope/repo-003"));
    }

    /// <summary>A repo with a production branch outside Lauren's Hope gets the Morning Word shape; any other gets main.</summary>
    [Fact]
    public async Task Other_repos_get_the_morning_word_shape_or_main()
    {
        await addBothAsync();
        GitHub.Branches["midavis1111/repo-001"] = ["main", "production"];
        GitHub.Branches["laurenshope/repo-004"] = ["main", "issue-3"];

        await ReadAsync("PUT", "/watched", new { repos = new[] { "midavis1111/repo-001", "midavis1111/repo-002", "laurenshope/repo-004" } }, HttpStatusCode.NoContent);

        Assert.Equal(["main", "production"], await branchesOfAsync("midavis1111/repo-001"));
        Assert.Equal(["main"], await branchesOfAsync("midavis1111/repo-002"));
        Assert.Equal(["main"], await branchesOfAsync("laurenshope/repo-004"));
    }

    /// <summary>Setting a reordered, renamed deploy-branch list survives a restart.</summary>
    [Fact]
    public async Task A_reordered_renamed_deploy_branch_list_survives_a_restart()
    {
        await addBothAsync();
        GitHub.Branches["laurenshope/repo-001"] = ["main", "production", "production-admin", "staging"];
        await ReadAsync("PUT", "/watched", new { repos = new[] { "laurenshope/repo-001" } }, HttpStatusCode.NoContent);

        await ReadAsync("PUT", branchesPath("laurenshope/repo-001"), new { branches = new[] { "main", "stage", "production", "hotfix" } }, HttpStatusCode.NoContent);
        await RestartAsync();

        Assert.Equal(["main", "stage", "production", "hotfix"], await branchesOfAsync("laurenshope/repo-001"));
    }

    /// <summary>A branch the remote doesn't have says so.</summary>
    [Fact]
    public async Task A_deploy_branch_not_on_the_remote_says_so()
    {
        await addBothAsync();
        GitHub.Branches["laurenshope/repo-001"] = ["main"];
        await ReadAsync("PUT", "/watched", new { repos = new[] { "laurenshope/repo-001" } }, HttpStatusCode.NoContent);

        await ReadAsync("PUT", branchesPath("laurenshope/repo-001"), new { branches = new[] { "main", "production" } }, HttpStatusCode.NoContent);

        var repo = Assert.Single((await SettingsAsync()).GetProperty("watched").EnumerateArray());
        Assert.Equal([true, false], repo.GetProperty("deployBranches").EnumerateArray().Select(branch => branch.GetProperty("exists").GetBoolean()));
    }

    /// <summary>A list with a blank, repeated or unsafe name is refused and changes nothing; an unwatched repo is 404.</summary>
    [Theory]
    [InlineData("main,main")]
    [InlineData("main, ")]
    [InlineData("main,../etc")]
    [InlineData("main,has space")]
    public async Task A_bad_deploy_branch_list_is_refused(string branches)
    {
        await addBothAsync();
        await ReadAsync("PUT", "/watched", new { repos = new[] { "laurenshope/repo-001" } }, HttpStatusCode.NoContent);

        await ReadAsync("PUT", branchesPath("laurenshope/repo-001"), new { branches = branches.Split(',') }, HttpStatusCode.BadRequest);
        await ReadAsync("PUT", branchesPath("laurenshope/repo-009"), new { branches = new[] { "main" } }, HttpStatusCode.NotFound);

        Assert.Equal(["main"], await branchesOfAsync("laurenshope/repo-001"));
    }
}
