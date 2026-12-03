using System.Collections.Concurrent;

namespace Wren.Server;

/// <summary>
/// Checks that run on the server while a page polls them by id (adding an account, replacing a token), so closing
/// the dialog doesn't stop one. Each answer is what <c>GET /api/settings/checks/{id}</c> sends: running with its
/// steps, ok with the account, or failed with why. Finished checks are forgotten after <see cref="KeepFor"/>.
/// </summary>
public sealed class SettingsChecks(TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<SettingsChecks> logger)
{
    /// <summary>How long a finished check's answer is kept for a page to read.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Entry> _checks = new();

    /// <summary>
    /// Starts a check in the background and returns its id. <paramref name="work"/> reports its steps as it goes and
    /// returns the final answer.
    /// </summary>
    public string Start(Func<Action<IReadOnlyList<CheckStep>>, CancellationToken, Task<object>> work)
    {
        forgetOld();
        var id = Guid.NewGuid().ToString("N");
        var entry = new Entry { Answer = new RunningAnswer([]) };
        _checks[id] = entry;

        _ = Task.Run(async () =>
        {
            try
            {
                var answer = await work(steps => entry.Answer = new RunningAnswer(steps), lifetime.ApplicationStopping);
                entry.Finish(answer, clock.GetUtcNow());
            }
            catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
            {
                // Wren is stopping; the page will find the check gone.
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A Settings check failed");
                entry.Finish(new FailedAnswer(new CheckFailure("unreachable")), clock.GetUtcNow());
            }
        });
        return id;
    }

    /// <summary>A check's latest answer; null for an id Wren doesn't know (or has forgotten).</summary>
    public object? Find(string id) => _checks.TryGetValue(id, out var entry) ? entry.Answer : null;

    private void forgetOld()
    {
        var cutoff = clock.GetUtcNow() - KeepFor;
        foreach (var (id, entry) in _checks)
        {
            if (entry.FinishedAt < cutoff)
                _checks.TryRemove(id, out _);
        }
    }

    private sealed class Entry
    {
        private volatile object _answer = null!;

        public required object Answer
        {
            get => _answer;
            set => _answer = value;
        }

        public DateTimeOffset? FinishedAt { get; private set; }

        public void Finish(object answer, DateTimeOffset at)
        {
            Answer = answer;
            FinishedAt = at;
        }
    }
}

/// <summary>A check still running.</summary>
/// <param name="Steps">Its steps so far.</param>
public sealed record RunningAnswer(IReadOnlyList<CheckStep> Steps)
{
    /// <summary>Always running.</summary>
    public string State => "running";
}

/// <summary>A check that passed, with the account as saved.</summary>
/// <param name="Account">The account, as Settings lists it.</param>
public sealed record OkAnswer(object Account)
{
    /// <summary>Always ok.</summary>
    public string State => "ok";
}

/// <summary>A check that failed; nothing was saved.</summary>
/// <param name="Failure">Why.</param>
public sealed record FailedAnswer(CheckFailure Failure)
{
    /// <summary>Always failed.</summary>
    public string State => "failed";
}
