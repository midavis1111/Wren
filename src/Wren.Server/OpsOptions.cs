namespace Wren.Server;

/// <summary>
/// Ops's settings, from config section <c>Wren:Ops</c>. Tests change them through the builder hook.
/// </summary>
/// <param name="DataFolder">The folder for the saved board; <c>%LOCALAPPDATA%\Wren</c> by default.</param>
/// <param name="SweepInterval">How often sessions are aged and their processes checked; 30 seconds by default.</param>
/// <param name="CheckProcesses">False turns the process check off (the browser tests' server posts made-up sessions).</param>
public sealed record OpsOptions(string DataFolder, TimeSpan SweepInterval, bool CheckProcesses)
{
    /// <summary>Reads <c>Wren:Ops</c>, filling in defaults.</summary>
    public static OpsOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Wren:Ops");
        var folder = section.GetValue<string?>("DataFolder");
        return new OpsOptions(
            string.IsNullOrWhiteSpace(folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wren")
                : folder,
            section.GetValue("SweepInterval", TimeSpan.FromSeconds(30)),
            section.GetValue("CheckProcesses", true));
    }
}

/// <summary>Ages sessions and checks their processes every <see cref="OpsOptions.SweepInterval"/>.</summary>
public sealed class OpsSweeper(SessionBoard board, ISessionLiveness liveness, OpsOptions options, ILogger<OpsSweeper> logger) : BackgroundService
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
            }
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }
}
