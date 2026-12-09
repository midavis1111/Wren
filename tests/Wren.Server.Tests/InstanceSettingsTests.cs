using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace Wren.Server.Tests;

/// <summary>
/// Two Wrens run side by side: the release (Mike's real Ops board, started with <c>--environment Release</c>) on 5170
/// with <c>%LOCALAPPDATA%\Wren</c>, and dev (anything else, the default) on 5171 with <c>%LOCALAPPDATA%\Wren-dev</c>.
/// Read from the server's own appsettings files, the way the host reads them.
/// </summary>
public class InstanceSettingsTests
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>The server project's folder, where its appsettings files are.</summary>
    private static string serverFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Wren.slnx")))
                return Path.Combine(folder.FullName, "src", "Wren.Server");
        }
        throw new InvalidOperationException("Wren.slnx not found above the test output folder.");
    }

    private static IConfiguration settings(params string[] args) =>
        WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = serverFolder() }).Configuration;

    [Fact]
    public void Dev_is_the_default_port()
    {
        Assert.Equal(5171, WrenApp.PortFrom(settings()));
    }

    [Fact]
    public void Dev_is_the_default_data_folder()
    {
        Assert.Equal(Path.Combine(LocalAppData, "Wren-dev"), OpsOptions.From(settings()).DataFolder);
    }

    [Fact]
    public void Release_listens_on_5170()
    {
        Assert.Equal(5170, WrenApp.PortFrom(settings("--environment", "Release")));
    }

    [Fact]
    public void Release_saves_to_the_real_data_folder()
    {
        Assert.Equal(Path.Combine(LocalAppData, "Wren"), OpsOptions.From(settings("--environment", "Release")).DataFolder);
    }

    /// <summary>The test hosts and the browser tests pass their own port and folder; those must still win in Release.</summary>
    [Fact]
    public void Command_line_values_win_over_release()
    {
        var configuration = settings("--environment", "Release", "--Wren:Port=5199", @"--Wren:Ops:DataFolder=C:\temp\wren-e2e");

        Assert.Equal(5199, WrenApp.PortFrom(configuration));
        Assert.Equal(@"C:\temp\wren-e2e", OpsOptions.From(configuration).DataFolder);
    }

    [Fact]
    public void The_data_folder_expands_environment_variables()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Wren:Ops:DataFolder"] = @"%LOCALAPPDATA%\Wren-somewhere" })
            .Build();

        Assert.Equal(Path.Combine(LocalAppData, "Wren-somewhere"), OpsOptions.From(configuration).DataFolder);
    }

    /// <summary>With no settings at all (an appsettings file missing), Wren is dev, never the real board.</summary>
    [Fact]
    public void No_settings_at_all_is_dev()
    {
        var empty = new ConfigurationBuilder().Build();

        Assert.Equal(5171, WrenApp.PortFrom(empty));
        Assert.Equal(Path.Combine(LocalAppData, "Wren-dev"), OpsOptions.From(empty).DataFolder);
    }
}
