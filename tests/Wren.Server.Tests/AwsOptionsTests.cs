using Microsoft.Extensions.Configuration;

namespace Wren.Server.Tests;

/// <summary>
/// <c>Wren:Aws:ServiceUrl</c> points the AWS calls at a fake on loopback, for the browser tests. It is off by default,
/// read from the host's own configuration only (never from a request), and takes loopback addresses only.
/// </summary>
public class AwsOptionsTests
{
    private static AwsOptions read(string? serviceUrl)
    {
        var values = new Dictionary<string, string?>();
        if (serviceUrl is not null)
            values["Wren:Aws:ServiceUrl"] = serviceUrl;
        return AwsOptions.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    [Fact]
    public void Off_by_default() => Assert.Null(read(null).ServiceUrl);

    [Theory]
    [InlineData("http://127.0.0.1:5198")]
    [InlineData("http://localhost:5198/")]
    [InlineData("http://[::1]:5198")]
    public void A_loopback_address_is_taken(string url) => Assert.Equal(new Uri(url), read(url).ServiceUrl);

    [Theory]
    [InlineData("https://sts.us-east-1.amazonaws.com")]
    [InlineData("http://192.168.1.20:5198")]
    [InlineData("http://127.0.0.1.evil.example")]
    [InlineData("not a url")]
    public void Anything_else_stops_the_host_from_starting(string url) => Assert.Throws<InvalidOperationException>(() => read(url));
}
