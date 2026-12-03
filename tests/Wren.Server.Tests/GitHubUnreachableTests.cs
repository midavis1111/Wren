namespace Wren.Server.Tests;

/// <summary>Adding a GitHub account while GitHub doesn't answer (#22).</summary>
public sealed class GitHubUnreachableTests : SettingsTestKit
{
    private readonly string _nowhere = FakeGitHub.UnreachableUrl();

    /// <inheritdoc />
    protected override string GitHubUrl => _nowhere;

    /// <summary>No answer from GitHub is named unreachable, and nothing is saved.</summary>
    [Fact]
    public async Task An_unreachable_github_is_named_unreachable_and_saves_nothing()
    {
        var result = await AddGitHubAsync("github_pat_11AAAAAAA0fakeTokenForWrenTestsOnly_a7Q2");

        Assert.Equal("failed", result.GetProperty("state").GetString());
        Assert.Equal("unreachable", result.GetProperty("failure").GetProperty("kind").GetString());
        Assert.Empty(await AccountsAsync());
    }
}
