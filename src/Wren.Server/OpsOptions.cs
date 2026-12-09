namespace Wren.Server;

/// <summary>
/// Ops's settings, from config section <c>Wren:Ops</c>. Tests change them through the builder hook.
/// </summary>
/// <param name="DataFolder">
/// The folder for the saved board, accounts and watched repos, with environment variables expanded. Dev's
/// <c>%LOCALAPPDATA%\Wren-dev</c> by default; the release sets <c>%LOCALAPPDATA%\Wren</c> in appsettings.Release.json.
/// </param>
/// <param name="SweepInterval">How often sessions are aged and their processes checked; 30 seconds by default.</param>
/// <param name="CheckProcesses">False turns the process check off (the browser tests' server posts made-up sessions).</param>
/// <param name="LocalGitInterval">How often the watched repos' folders are read; 10 seconds by default.</param>
/// <param name="SourceCheckInterval">How often every source is looked at for going stale; 5 seconds by default.</param>
/// <param name="GitHubInterval">How often GitHub Actions are read; 15 seconds by default.</param>
/// <param name="AwsInterval">How often AWS pipelines are read; 15 seconds by default.</param>
public sealed record OpsOptions(
    string DataFolder, TimeSpan SweepInterval, bool CheckProcesses, TimeSpan LocalGitInterval, TimeSpan SourceCheckInterval, TimeSpan GitHubInterval, TimeSpan AwsInterval)
{
    /// <summary>
    /// How long a source stays fresh after a good read: two of its own read intervals (20 seconds for Local git, 30 for
    /// GitHub and AWS), so one missed read doesn't make it stale and two do.
    /// </summary>
    public static TimeSpan StaleAfter(TimeSpan readInterval) => readInterval * 2;

    /// <summary>Reads <c>Wren:Ops</c>, filling in defaults.</summary>
    public static OpsOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Wren:Ops");
        var folder = section.GetValue<string?>("DataFolder");
        return new OpsOptions(
            string.IsNullOrWhiteSpace(folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wren-dev")
                : Environment.ExpandEnvironmentVariables(folder),
            section.GetValue("SweepInterval", TimeSpan.FromSeconds(30)),
            section.GetValue("CheckProcesses", true),
            section.GetValue("LocalGitInterval", TimeSpan.FromSeconds(10)),
            section.GetValue("SourceCheckInterval", TimeSpan.FromSeconds(5)),
            section.GetValue("GitHubInterval", TimeSpan.FromSeconds(15)),
            section.GetValue("AwsInterval", TimeSpan.FromSeconds(15)));
    }
}

/// <summary>
/// Ages sessions and checks their processes every <see cref="OpsOptions.SweepInterval"/>, then sweeps test mode's
/// simulated board the same way, so what ages out on the real board ages out there too.
/// </summary>
public sealed class OpsSweeper(SessionBoard board, TestMode testMode, ISessionLiveness liveness, OpsOptions options, ILogger<OpsSweeper> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    board.Sweep(liveness.Check());
                }
                catch (Exception exception)
                {
                    // One bad sweep must not stop the next.
                    logger.LogError(exception, "The Ops sweep failed");
                }
                try
                {
                    testMode.SweepSimulated();
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "The test mode sweep failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }
}
