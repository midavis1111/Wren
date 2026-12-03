namespace Wren.Server;

/// <summary>
/// The deploy branches a newly watched repo starts with, picked by its owner and the branches on its remote (spec #20):
/// Lauren's Hope (staging, main, production-admin, production), Morning Word (main, production) or the default (main).
/// Where the remote has master and no main, master takes main's place.
/// </summary>
public static class DeployBranchShapes
{
    /// <summary>The GitHub org whose repos can take the Lauren's Hope shape.</summary>
    public const string LaurensHopeOwner = "laurenshope";

    /// <summary>The shape for a repo; <paramref name="remote"/> null (couldn't be read) gives the default, main.</summary>
    public static List<string> Pick(string fullName, IReadOnlyCollection<string>? remote)
    {
        bool has(string branch) => remote?.Contains(branch, StringComparer.OrdinalIgnoreCase) == true;
        var main = !has("main") && has("master") ? "master" : "main";
        var laurensHope = fullName.StartsWith(LaurensHopeOwner + "/", StringComparison.OrdinalIgnoreCase);

        if (laurensHope && has("staging") && has("production-admin") && has("production"))
            return ["staging", main, "production-admin", "production"];
        if (!laurensHope && has("production"))
            return [main, "production"];
        return [main];
    }

    /// <summary>
    /// Reads the remote's branches for each new repo with its account's token and picks its shape. A repo whose branches
    /// can't be read gets the default and no remote list (Exists stays true until a read says otherwise).
    /// </summary>
    public static async Task<Dictionary<string, (List<string> DeployBranches, List<string>? Remote)>> PickAllAsync(
        IEnumerable<(string FullName, string AccountId)> repos, IGitHubCredentials credentials, ILogger logger, CancellationToken cancellationToken)
    {
        var picked = await Task.WhenAll(repos.Select(async repo =>
        {
            var remote = await WorkflowCheck.ReadBranchesAsync(credentials.ClientFor(repo.AccountId), repo.FullName, logger, cancellationToken);
            return (repo.FullName, Shape: (Pick(repo.FullName, remote), remote));
        }));
        return picked.ToDictionary(entry => entry.FullName, entry => entry.Shape, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A name git would take as a branch: not blank, no spaces or control characters, none of ~^:?*[\, no "..", "//" or
    /// "@{", not starting with - or /, not ending with /, . or .lock.
    /// </summary>
    public static bool BranchShape(string? name) =>
        name is { Length: > 0 and <= 255 }
        && !name.StartsWith('-') && !name.StartsWith('/') && !name.EndsWith('/') && !name.EndsWith('.')
        && !name.EndsWith(".lock", StringComparison.Ordinal)
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("//", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal)
        && name.All(letter => letter > ' ' && letter != '\u007f' && "~^:?*[\\".IndexOf(letter) < 0);
}

/// <summary>A pipeline as Settings shows it on a deploy branch (<c>PipelineInfo</c> in settingsModel.ts).</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One of its stages waits for Mike's approval.</param>
public sealed record PipelineInfoView(string Name, int Stages, bool Approval);

/// <summary>A pipeline found for a watched repo, left out or not (<c>FoundPipeline</c> in settingsModel.ts).</summary>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Branch">The branch it builds.</param>
/// <param name="Stages">How many stages it has.</param>
/// <param name="Approval">One of its stages waits for approval.</param>
/// <param name="LeftOut">Mike left it out: it binds to no deploy branch.</param>
public sealed record FoundPipelineView(string Name, string Branch, int Stages, bool Approval, bool LeftOut);

/// <summary>A workflow as Settings lists it (<c>Workflow</c> in settingsModel.ts).</summary>
/// <param name="File">Its file name, "ci.yml".</param>
/// <param name="Name">Its name.</param>
/// <param name="RunsOn">What it runs on; empty until Wren reads the workflow's triggers.</param>
public sealed record WorkflowView(string File, string Name, string RunsOn);

/// <summary>The deploy-branch, pipeline and workflow half of the watched-repo API (#26).</summary>
public static partial class SettingsEndpoints
{
    /// <summary>The body of a deploy-branch change: the whole list, in order.</summary>
    /// <param name="Branches">Every deploy branch, in order.</param>
    public sealed record SetBranchesRequest(string[]? Branches);

    /// <summary>The body of a left-out change: every pipeline Mike leaves out of the repo.</summary>
    /// <param name="Pipelines">The whole left-out list, by pipeline name.</param>
    public sealed record SetLeftOutRequest(string[]? Pipelines);

    // A CodePipeline name: letters, digits, . @ - and _, up to 100.
    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9.@_-]{1,100}$")]
    private static partial System.Text.RegularExpressions.Regex pipelineShape();

    private static void mapRepoChecks(RouteGroupBuilder settings)
    {
        foreach (var name in new[] { "{fullName}", "{owner}/{name}" })
        {
            settings.MapPut($"/watched/{name}/branches", setBranches);
            settings.MapPut($"/watched/{name}/left-out", setLeftOut);
        }
    }

    private static IResult setBranches(HttpContext context, SetBranchesRequest body, RepoStore repos)
    {
        if (body.Branches is not { } branches || !branches.All(DeployBranchShapes.BranchShape)
            || branches.Distinct(StringComparer.Ordinal).Count() != branches.Length)
            return Results.BadRequest();
        return repos.Update(repoNamed(context), repo => repo with { DeployBranches = [.. branches] }) ? Results.NoContent() : Results.NotFound();
    }

    // Kept by name, so a left-out pipeline stays out across checks, and one not found (yet) can be left out ahead.
    private static IResult setLeftOut(HttpContext context, SetLeftOutRequest body, RepoStore repos)
    {
        if (body.Pipelines is not { } pipelines || !pipelines.All(name => name is not null && pipelineShape().IsMatch(name)))
            return Results.BadRequest();
        return repos.Update(repoNamed(context), repo => repo with { LeftOutPipelines = [.. pipelines.Distinct(StringComparer.Ordinal)] })
            ? Results.NoContent()
            : Results.NotFound();
    }

    /// <summary>A repo's deploy branches as Settings lists them, each with the first pipeline (not left out) that builds it.</summary>
    private static DeployBranchView[] deployBranchViews(StoredRepo repo)
    {
        var leftOut = repo.LeftOutPipelines ?? [];
        var pipelines = (repo.Pipelines ?? []).Where(pipeline => !leftOut.Contains(pipeline.Name)).ToList();
        return [.. (repo.DeployBranches ?? ["main"]).Select(name =>
        {
            var pipeline = pipelines.FirstOrDefault(candidate => candidate.Branch.Equals(name, StringComparison.OrdinalIgnoreCase));
            var exists = repo.RemoteBranches is not { } remote || remote.Contains(name, StringComparer.OrdinalIgnoreCase);
            return new DeployBranchView(name, exists, null, [], pipeline is null ? null : new PipelineInfoView(pipeline.Name, pipeline.Stages, pipeline.Approval));
        })];
    }

    private static FoundPipelineView[] foundPipelineViews(StoredRepo repo)
    {
        var leftOut = repo.LeftOutPipelines ?? [];
        return [.. (repo.Pipelines ?? []).Select(pipeline => new FoundPipelineView(pipeline.Name, pipeline.Branch, pipeline.Stages, pipeline.Approval, leftOut.Contains(pipeline.Name)))];
    }

    private static WorkflowView[] workflowViews(StoredRepo repo) =>
        [.. (repo.Workflows ?? []).Select(workflow => new WorkflowView(workflow.File, workflow.Name, ""))];

    // No CI: its workflows were listed and there were none. Unknown until they have been.
    private static bool noCi(StoredRepo repo) => repo.WorkflowsCheckedAt is not null && (repo.Workflows ?? []).Count == 0;
}
