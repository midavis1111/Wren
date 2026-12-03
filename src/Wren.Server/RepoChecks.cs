using System.Collections.Concurrent;

namespace Wren.Server;

/// <summary>
/// Runs the workflow and pipeline checks for watched repos: for every watched repo once at each Wren start, without
/// holding up the start, and for each newly watched repo. Runs go one at a time. Tests wait on <see cref="WhenIdleAsync"/>;
/// stopping Wren cancels a run and waits for it, so nothing is saved after the host stops.
/// </summary>
public sealed class RepoChecks(WorkflowCheck workflows, PipelineCheck pipelines, IHostApplicationLifetime lifetime, ILogger<RepoChecks> logger) : IHostedService
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly ConcurrentDictionary<Task, byte> _running = new();

    /// <summary>Checks the named repos (every watched repo when null) now, and returns when done.</summary>
    public async Task RunAsync(IReadOnlyCollection<string>? only, CancellationToken cancellationToken)
    {
        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            // Workflows first: they also read the remote's branches, which the deploy branches show against.
            await workflows.RunAsync(only, cancellationToken);
            await pipelines.RunAsync(only, cancellationToken);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>Starts checking the named repos (every watched repo when null) in the background.</summary>
    public void Start(IReadOnlyCollection<string>? only)
    {
        var run = Task.Run(async () =>
        {
            try
            {
                await RunAsync(only, lifetime.ApplicationStopping);
            }
            catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
            {
                // Wren is stopping; the next start checks again.
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A watched-repo check failed");
            }
        });
        _running[run] = 0;
        run.ContinueWith(done => _running.TryRemove(done, out _), TaskScheduler.Default);
    }

    /// <summary>Returns once no background check is running, including any started while waiting.</summary>
    public async Task WhenIdleAsync()
    {
        while (_running.Keys.ToArray() is { Length: > 0 } running)
        {
            await Task.WhenAll(running);
            foreach (var done in running)
                _running.TryRemove(done, out _);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Start(null);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => WhenIdleAsync().WaitAsync(cancellationToken);
}
