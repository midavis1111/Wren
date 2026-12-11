using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Wren.Server.Tests;

/// <summary>
/// The pipeline and workflow checks of watched repos (#26), run at watch and at every Wren start, through the running
/// host with GitHub and AWS faked.
/// </summary>
public sealed class RepoCheckTests : SettingsTestKit
{
    private const string WorkToken = "github_pat_11WORKWORK0fakeTokenForWrenTestsOnly_wk01";
    private const string Repo = "laurenshope/repo-001";
    private const string Profile = "wren-laurenshope";
    private static readonly DateTimeOffset InNinetyDays = DateTimeOffset.UtcNow.AddDays(90);

    private static readonly FakePipeline[] ThreePipelines =
    [
        new("repo-001-staging", Repo, "staging"),
        new("repo-001-production-admin", Repo, "production-admin", Stages: 4, Approval: true),
        new("repo-001-production", Repo, "production", Stages: 4, Approval: true),
        new("repo-002-main", "laurenshope/repo-002", "main"),
    ];

    /// <summary>A work account and an AWS account whose pipelines build repo-001 from its three deploy branches; answers the AWS account's id.</summary>
    private async Task<string> setUpAsync()
    {
        GitHub.Tokens[WorkToken] = new FakeToken("mdavis-lh", "laurenshope", 3, InNinetyDays);
        GitHub.Branches[Repo] = ["main", "production", "production-admin", "staging"];
        await AddGitHubAsync(WorkToken, "GitHub · work");
        Aws.Accounts[Profile] = new FakeAwsAccount("083728616419", "arn:aws:iam::083728616419:user/wren-laurenshope", ThreePipelines.Length);
        Aws.Pipelines[Profile] = ThreePipelines;
        return (await AddAwsAsync(Profile, "us-west-2")).GetProperty("account").GetProperty("id").GetString()!;
    }

    private async Task watchAsync(params string[] repos)
    {
        await ReadAsync("PUT", "/watched", new { repos }, HttpStatusCode.NoContent);
        await idleAsync();
    }

    /// <summary>Waits for the checks running in the background: those started by a watch, or by the host's start.</summary>
    private Task idleAsync() => Server.Services.GetRequiredService<RepoChecks>().WhenIdleAsync();

    private async Task restartAsync()
    {
        await RestartAsync();
        await idleAsync();
    }

    private async Task<JsonElement> watchedAsync(string fullName) =>
        (await SettingsAsync()).GetProperty("watched").EnumerateArray().Single(repo => repo.GetProperty("fullName").GetString() == fullName);

    /// <summary>Each deploy branch's pipeline name, or null for none.</summary>
    private static Dictionary<string, string?> boundPipelines(JsonElement repo) =>
        repo.GetProperty("deployBranches").EnumerateArray().ToDictionary(
            branch => branch.GetProperty("name").GetString()!,
            branch => branch.GetProperty("pipeline") is { ValueKind: JsonValueKind.Object } pipeline ? pipeline.GetProperty("name").GetString() : null);

    /// <summary>With three pipelines sourcing one repo from staging, production-admin and production, the check binds each to its deploy branch.</summary>
    [Fact]
    public async Task Three_pipelines_bind_to_the_matching_deploy_branches()
    {
        var aws = await setUpAsync();

        await watchAsync(Repo);

        var repo = await watchedAsync(Repo);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["staging"] = "repo-001-staging",
            ["main"] = null,
            ["production-admin"] = "repo-001-production-admin",
            ["production"] = "repo-001-production",
        }, boundPipelines(repo));
        Assert.Equal(aws, repo.GetProperty("awsAccountId").GetString());
        Assert.NotEqual(JsonValueKind.Null, repo.GetProperty("pipelinesCheckedAt").ValueKind);
        var production = repo.GetProperty("deployBranches")[3].GetProperty("pipeline");
        Assert.Equal(4, production.GetProperty("stages").GetInt32());
        Assert.True(production.GetProperty("approval").GetBoolean());
        Assert.Equal(JsonValueKind.Null, repo.GetProperty("pipelineCheckFailed").ValueKind);
    }

    /// <summary>
    /// The check keeps a pipeline's Elastic Beanstalk deploy action (its stage, action, application and environment),
    /// and nothing for a pipeline that deploys another way; it is still there after a restart (#65).
    /// </summary>
    [Fact]
    public async Task The_check_stores_a_Beanstalk_deploy_actions_environment_and_nothing_for_other_providers()
    {
        await setUpAsync();
        var production = new AwsBeanstalkTarget("Deploy", "Deploy-2025", "laurens_hope", "LaurensHope-Production-2025");
        Aws.Pipelines[Profile] = [.. ThreePipelines.Select(pipeline => pipeline.Name == "repo-001-production" ? pipeline with { Beanstalk = production } : pipeline)];
        await watchAsync(Repo);
        await restartAsync();

        var stored = Server.Services.GetRequiredService<RepoStore>().All().Single(repo => repo.FullName == Repo).Pipelines!;
        Assert.Equal(production, stored.Single(pipeline => pipeline.Name == "repo-001-production").Beanstalk);
        Assert.Null(stored.Single(pipeline => pipeline.Name == "repo-001-staging").Beanstalk);
    }

    /// <summary>An AWS account Mike cleared (None) stays cleared: the next check does not link the repo again.</summary>
    [Fact]
    public async Task A_cleared_aws_account_is_not_linked_again_by_the_next_check()
    {
        await setUpAsync();
        await watchAsync(Repo);
        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/aws", new { awsAccountId = (string?)null }, HttpStatusCode.NoContent);

        await restartAsync();
        await ReadAsync("POST", $"/watched/{Uri.EscapeDataString(Repo)}/check", expected: HttpStatusCode.NoContent);

        Assert.Equal(JsonValueKind.Null, (await watchedAsync(Repo)).GetProperty("awsAccountId").ValueKind);
    }

    /// <summary>Choosing None clears the pipelines the old account had, and a later check doesn't bring them back.</summary>
    [Fact]
    public async Task Choosing_no_aws_account_clears_the_pipelines_it_had()
    {
        await setUpAsync();
        await watchAsync(Repo);

        Assert.False((await watchedAsync(Repo)).GetProperty("awsChosen").GetBoolean());

        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/aws", new { awsAccountId = (string?)null }, HttpStatusCode.NoContent);

        assertNoPipelines(await watchedAsync(Repo));
        await restartAsync();
        var repo = await watchedAsync(Repo);
        assertNoPipelines(repo);
        // The page says None was chosen, not that Wren looked and found nothing.
        Assert.True(repo.GetProperty("awsChosen").GetBoolean());
    }

    /// <summary>Choosing another AWS account clears the old account's pipelines and checks the new one at once.</summary>
    [Fact]
    public async Task Choosing_another_aws_account_swaps_in_its_pipelines()
    {
        await setUpAsync();
        await watchAsync(Repo);
        Aws.Accounts["wren-morningword"] = new FakeAwsAccount("511122233344", "arn:aws:iam::511122233344:user/wren-morningword", 1);
        Aws.Pipelines["wren-morningword"] = [new("other-repo-001-production", Repo, "production")];
        var other = (await AddAwsAsync("wren-morningword", "us-east-1")).GetProperty("account").GetProperty("id").GetString()!;

        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/aws", new { awsAccountId = other }, HttpStatusCode.NoContent);
        await idleAsync();

        var repo = await watchedAsync(Repo);
        Assert.Equal(other, repo.GetProperty("awsAccountId").GetString());
        Assert.Equal(["other-repo-001-production"], repo.GetProperty("pipelines").EnumerateArray().Select(pipeline => pipeline.GetProperty("name").GetString()));
        Assert.Equal("other-repo-001-production", boundPipelines(repo)["production"]);
        Assert.Null(boundPipelines(repo)["staging"]);
    }

    /// <summary>Removing the AWS account a repo used clears the pipelines that came from it.</summary>
    [Fact]
    public async Task Removing_the_aws_account_clears_the_pipelines_it_had()
    {
        var aws = await setUpAsync();
        await watchAsync(Repo);

        await ReadAsync("DELETE", $"/accounts/{aws}?unwatch=false");

        assertNoPipelines(await watchedAsync(Repo));
    }

    private static void assertNoPipelines(JsonElement repo)
    {
        Assert.Empty(repo.GetProperty("pipelines").EnumerateArray());
        Assert.All(boundPipelines(repo).Values, Assert.Null);
        Assert.Equal(JsonValueKind.Null, repo.GetProperty("pipelinesCheckedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, repo.GetProperty("pipelineCheckFailed").ValueKind);
    }

    /// <summary>A pipeline left out stays out after a restart's check, which still ran (it picks up a changed pipeline).</summary>
    [Fact]
    public async Task A_left_out_pipeline_stays_out_after_a_restarts_check()
    {
        await setUpAsync();
        await watchAsync(Repo);

        await ReadAsync("PUT", $"/watched/{Uri.EscapeDataString(Repo)}/left-out", new { pipelines = new[] { "repo-001-production" } }, HttpStatusCode.NoContent);
        Aws.Pipelines[Profile] = [.. ThreePipelines.Select(pipeline => pipeline.Name == "repo-001-staging" ? pipeline with { Stages = 5 } : pipeline)];
        await restartAsync();

        var repo = await watchedAsync(Repo);
        Assert.Null(boundPipelines(repo)["production"]);
        Assert.Equal(5, repo.GetProperty("deployBranches")[0].GetProperty("pipeline").GetProperty("stages").GetInt32());
        var found = repo.GetProperty("pipelines").EnumerateArray().ToDictionary(pipeline => pipeline.GetProperty("name").GetString()!, pipeline => pipeline.GetProperty("leftOut").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["repo-001-staging"] = false, ["repo-001-production-admin"] = false, ["repo-001-production"] = true }, found);
    }

    /// <summary>A failing AWS check keeps the previous pipelines and reports the failure and its time.</summary>
    [Fact]
    public async Task A_failing_aws_check_keeps_the_previous_pipelines_and_reports_the_failure()
    {
        await setUpAsync();
        await watchAsync(Repo);
        var checkedAt = (await watchedAsync(Repo)).GetProperty("pipelinesCheckedAt").GetDateTimeOffset();

        Aws.Accounts[Profile] = Aws.Accounts[Profile] with { Unreachable = true };
        var before = DateTimeOffset.UtcNow;
        await restartAsync();

        var repo = await watchedAsync(Repo);
        Assert.Equal("repo-001-staging", boundPipelines(repo)["staging"]);
        Assert.Equal(3, repo.GetProperty("pipelines").GetArrayLength());
        Assert.Equal(checkedAt, repo.GetProperty("pipelinesCheckedAt").GetDateTimeOffset());
        var failed = repo.GetProperty("pipelineCheckFailed");
        Assert.Equal("unreachable", failed.GetProperty("reason").GetString());
        Assert.Equal("codepipeline:ListPipelines", failed.GetProperty("action").GetString());
        Assert.InRange(failed.GetProperty("at").GetDateTimeOffset(), before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
    }

    /// <summary>Workflows are listed per repo at watch and again at startup, and a repo with none reports "no CI".</summary>
    [Fact]
    public async Task Workflows_are_listed_per_repo_and_a_repo_with_none_is_no_ci()
    {
        await setUpAsync();
        GitHub.Workflows[Repo] = [new(".github/workflows/ci.yml", "CI"), new(".github/workflows/deploy.yml", "Deploy")];

        await watchAsync(Repo, "laurenshope/repo-002");

        var withCi = await watchedAsync(Repo);
        Assert.Equal(["ci.yml", "deploy.yml"], withCi.GetProperty("workflows").EnumerateArray().Select(workflow => workflow.GetProperty("file").GetString()));
        Assert.Equal(["CI", "Deploy"], withCi.GetProperty("workflows").EnumerateArray().Select(workflow => workflow.GetProperty("name").GetString()));
        Assert.False(withCi.GetProperty("noCi").GetBoolean());
        var none = await watchedAsync("laurenshope/repo-002");
        Assert.Empty(none.GetProperty("workflows").EnumerateArray());
        Assert.True(none.GetProperty("noCi").GetBoolean());

        GitHub.Workflows["laurenshope/repo-002"] = [new(".github/workflows/build.yml", "Build")];
        await restartAsync();

        Assert.False((await watchedAsync("laurenshope/repo-002")).GetProperty("noCi").GetBoolean());
    }

    /// <summary>The deploy-branch and left-out endpoints refuse a request from another site and change nothing.</summary>
    [Theory]
    [InlineData("/watched/laurenshope%2Frepo-001/branches", "origin:https://evil.example")]
    [InlineData("/watched/laurenshope%2Frepo-001/left-out", "site:cross-site")]
    public async Task The_new_watched_repo_endpoints_refuse_a_cross_site_request(string path, string headers)
    {
        await setUpAsync();
        await watchAsync(Repo);
        var before = File.ReadAllText(Path.Combine(DataFolder, "repos.json"));
        using var request = new HttpRequestMessage(HttpMethod.Put, $"http://127.0.0.1:{Server.Port}/api/settings{path}");
        Headers.Apply(request, headers);
        request.Content = System.Net.Http.Json.JsonContent.Create(new { branches = new[] { "evil" }, pipelines = new[] { "repo-001-staging" } });

        using var response = await Server.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, File.ReadAllText(Path.Combine(DataFolder, "repos.json")));
    }
}
