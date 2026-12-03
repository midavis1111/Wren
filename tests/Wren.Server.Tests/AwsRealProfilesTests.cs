namespace Wren.Server.Tests;

/// <summary>
/// The host on Wren's real credentials piece (no fake), on the test's AWS files: what it can show without reaching
/// AWS.
/// </summary>
public sealed class AwsRealProfilesTests : SettingsTestKit
{
    /// <inheritdoc />
    protected override bool UseFakeAws => false;

    /// <summary>The real piece lists the test files' profiles, and no key.</summary>
    [Fact]
    public async Task The_real_piece_lists_the_profiles_from_the_aws_files()
    {
        var names = (await ReadAsync("GET", "/aws/profiles")).EnumerateArray().Select(profile => profile.GetProperty("name").GetString());

        Assert.Equal(["lh-sso", "wren-laurenshope", "wren-morningword"], names);
        foreach (var key in AwsKeys)
            Assert.DoesNotContain(key, Assert.Single(Answers));
    }

    /// <summary>The real piece names a missing profile before it would ask AWS anything.</summary>
    [Fact]
    public async Task The_real_piece_names_a_missing_profile()
    {
        var result = await AddAwsAsync("wren-nowhere", "us-west-2");

        Assert.Equal("profileNotFound", result.GetProperty("failure").GetProperty("kind").GetString());
        Assert.Empty(await AccountsAsync());
    }
}
