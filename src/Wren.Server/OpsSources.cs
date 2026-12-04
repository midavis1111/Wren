using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Wren.Server;

/// <summary>How far Ops can trust a source it polls (Local git, GitHub, AWS).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SourceState>))]
public enum SourceState
{
    /// <summary>Its last good read is within two of its own read intervals.</summary>
    [JsonStringEnumMemberName("fresh")]
    Fresh,

    /// <summary>No good read for over two of its read intervals: what it shows is as of its last good read.</summary>
    [JsonStringEnumMemberName("stale")]
    Stale,

    /// <summary>It can't read at all, and waiting won't fix that (git isn't installed, say).</summary>
    [JsonStringEnumMemberName("broken")]
    Broken,
}

/// <summary>One polled source as pages get it: its state, since when, and what it last read.</summary>
/// <typeparam name="T">What it reads.</typeparam>
/// <param name="Status">Fresh, stale or broken.</param>
/// <param name="Since">When it entered that state, by the server's clock.</param>
/// <param name="ReadAt">Its last good read; null when it has never read well.</param>
/// <param name="Problem">Why it is broken, in a few words; null otherwise.</param>
/// <param name="Data">What its last good read found.</param>
public sealed record PolledSource<T>(SourceState Status, DateTimeOffset Since, DateTimeOffset? ReadAt, string? Problem, T Data);

/// <summary>
/// Every polled source, as the board stream's <c>sources</c> event carries it. A source that hasn't tried to read yet
/// is null: Ops shows it as not connected yet.
/// </summary>
/// <param name="LocalGit">Each watched repo's folders on this PC, by owner/name.</param>
/// <param name="GitHub">Each watched repo's GitHub Actions, and each GitHub account's state.</param>
/// <param name="Aws">Each watched repo's bound pipelines, and each AWS account's state.</param>
public sealed record SourcesView(
    PolledSource<IReadOnlyDictionary<string, LocalGitRepo>>? LocalGit,
    [property: JsonPropertyName("github")] PolledSource<GitHubSource>? GitHub,
    PolledSource<AwsSource>? Aws = null);

/// <summary>
/// One polled source's state on the server: what it last read well, and whether it is fresh, stale or broken. Stale
/// is decided here, by the clock: <paramref name="staleAfter"/> without a good read. Not thread-safe;
/// <see cref="OpsSources"/> locks.
/// </summary>
/// <typeparam name="T">What it reads.</typeparam>
/// <param name="empty">What it shows before its first good read.</param>
/// <param name="staleAfter">A source with no good read for this long is stale: <see cref="OpsOptions.StaleAfter"/> of its read interval.</param>
public sealed class SourceSlot<T>(T empty, TimeSpan staleAfter)
{

    private T _data = empty;
    private DateTimeOffset? _firstTry;
    private DateTimeOffset? _lastGood;
    private DateTimeOffset? _brokenSince;
    private string? _problem;
    private PolledSource<T>? _shown;

    /// <summary>A good read.</summary>
    public void Good(DateTimeOffset now, T data)
    {
        _firstTry ??= now;
        _lastGood = now;
        _brokenSince = null;
        _problem = null;
        _data = data;
    }

    /// <summary>A read that didn't work, which waiting may fix: nothing changes until it has gone stale.</summary>
    public void Failed(DateTimeOffset now) => _firstTry ??= now;

    /// <summary>
    /// The source can't read at all, for <paramref name="problem"/>; broken until its next good read.
    /// <paramref name="data"/>, when given, is what it can still say (which repos are broken).
    /// </summary>
    public void Broken(DateTimeOffset now, string problem, T? data = default)
    {
        _firstTry ??= now;
        _brokenSince ??= now;
        _problem = problem;
        if (data is not null)
            _data = data;
    }

    /// <summary>Nothing to read (no account, or nothing watched): back to not connected, as before its first try.</summary>
    public void Reset(T empty)
    {
        _firstTry = null;
        _lastGood = null;
        _brokenSince = null;
        _problem = null;
        _shown = null;
        _data = empty;
    }

    /// <summary>Replaces what it shows without counting as a good read (an account went broken while another waits).</summary>
    public void Update(T data) => _data = data;

    /// <summary>How the source shows now; null until it has tried to read.</summary>
    public PolledSource<T>? View(DateTimeOffset now)
    {
        if (_firstTry is not { } firstTry)
            return null;
        var state = _brokenSince is not null ? SourceState.Broken
            : _lastGood is { } good && now - good <= staleAfter ? SourceState.Fresh
            : SourceState.Stale;
        var since = _shown is not null && _shown.Status == state ? _shown.Since
            : state switch
            {
                SourceState.Broken => _brokenSince!.Value,
                SourceState.Stale => _lastGood is { } last ? last + staleAfter : firstTry,
                _ => _lastGood!.Value,
            };
        _shown = new PolledSource<T>(state, since, _lastGood, _problem, _data);
        return _shown;
    }

    /// <summary>The state last shown; null before the first view.</summary>
    public SourceState? ShownState => _shown?.Status;
}

/// <summary>
/// The polled sources Ops reads beside Claude sessions. Each reader reports its reads here; every open page subscribes
/// (through the board stream) and gets every source, whole, after each read and whenever one goes stale.
/// </summary>
public sealed class OpsSources(TimeProvider clock, OpsOptions options)
{
    private readonly Lock _lock = new();
    private readonly SourceSlot<IReadOnlyDictionary<string, LocalGitRepo>> _localGit =
        new(new Dictionary<string, LocalGitRepo>(), OpsOptions.StaleAfter(options.LocalGitInterval));
    private readonly SourceSlot<GitHubSource> _github = new(GitHubSource.Empty, OpsOptions.StaleAfter(options.GitHubInterval));
    private readonly SourceSlot<AwsSource> _aws = new(AwsSource.Empty, OpsOptions.StaleAfter(options.AwsInterval));
    private readonly List<Channel<SourcesView>> _subscribers = [];

    /// <summary>Local git read every watched repo's folders.</summary>
    public void LocalGitRead(IReadOnlyDictionary<string, LocalGitRepo> repos) => change(now => _localGit.Good(now, repos));

    /// <summary>Local git couldn't read this time; it goes stale if that lasts two read intervals.</summary>
    public void LocalGitFailed() => change(_localGit.Failed);

    /// <summary>Local git can't read at all: git can't be started.</summary>
    public void LocalGitBroken(string problem) => change(now => _localGit.Broken(now, problem));

    /// <summary>GitHub read well with at least one account.</summary>
    public void GitHubRead(GitHubSource data) => change(now => _github.Good(now, data));

    /// <summary>GitHub couldn't read with any account this time; <paramref name="data"/>, when given, still updates what shows.</summary>
    public void GitHubFailed(GitHubSource? data) => change(now =>
    {
        _github.Failed(now);
        if (data is not null)
            _github.Update(data);
    });

    /// <summary>No watched repo has a GitHub account to read it with: GitHub shows as not connected.</summary>
    public void GitHubNotConnected() => change(_ => _github.Reset(GitHubSource.Empty));

    /// <summary>Every GitHub account is broken.</summary>
    public void GitHubBroken(string problem, GitHubSource data) => change(now => _github.Broken(now, problem, data));

    /// <summary>AWS read well with at least one account.</summary>
    public void AwsRead(AwsSource data) => change(now => _aws.Good(now, data));

    /// <summary>AWS couldn't read with any account this time; <paramref name="data"/>, when given, still updates what shows.</summary>
    public void AwsFailed(AwsSource? data) => change(now =>
    {
        _aws.Failed(now);
        if (data is not null)
            _aws.Update(data);
    });

    /// <summary>Every AWS account is broken.</summary>
    public void AwsBroken(string problem, AwsSource data) => change(now => _aws.Broken(now, problem, data));

    /// <summary>No watched repo has an AWS account with a bound pipeline: AWS shows as not connected.</summary>
    public void AwsNotConnected() => change(_ => _aws.Reset(AwsSource.Empty));

    /// <summary>Every source back to not connected, as before its first read: test mode's Reset.</summary>
    public void Clear() => change(_ =>
    {
        _localGit.Reset(new Dictionary<string, LocalGitRepo>());
        _github.Reset(GitHubSource.Empty);
        _aws.Reset(AwsSource.Empty);
    });

    /// <summary>Looks again at every source's state, and tells pages when one has gone stale.</summary>
    public void Evaluate()
    {
        lock (_lock)
        {
            var before = (_localGit.ShownState, _github.ShownState, _aws.ShownState);
            var view = this.view();
            if ((view.LocalGit?.Status, view.GitHub?.Status, view.Aws?.Status) != before)
                publish(view);
        }
    }

    /// <summary>
    /// Subscribes one page: the reader gets every source at once, then again after each change. Only the latest
    /// matters, so a slow reader skips ones it hasn't read yet.
    /// </summary>
    public Subscription Subscribe()
    {
        var channel = Channel.CreateBounded<SourcesView>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_lock)
        {
            channel.Writer.TryWrite(view());
            _subscribers.Add(channel);
        }
        return new Subscription(channel.Reader, () =>
        {
            lock (_lock)
                _subscribers.Remove(channel);
            channel.Writer.TryComplete();
        });
    }

    /// <summary>The sources as a page would get them now.</summary>
    public SourcesView Current()
    {
        lock (_lock)
            return view();
    }

    private void change(Action<DateTimeOffset> apply)
    {
        lock (_lock)
        {
            apply(clock.GetUtcNow());
            publish(view());
        }
    }

    // Called under the lock.
    private SourcesView view()
    {
        var now = clock.GetUtcNow();
        return new(_localGit.View(now), _github.View(now), _aws.View(now));
    }

    // Called under the lock.
    private void publish(SourcesView view)
    {
        foreach (var subscriber in _subscribers)
            subscriber.Writer.TryWrite(view);
    }

    /// <summary>One page's subscription to the sources; disposing it unsubscribes.</summary>
    /// <param name="views">Every source, whole, as they change.</param>
    /// <param name="unsubscribe">Removes the subscription.</param>
    public sealed class Subscription(ChannelReader<SourcesView> views, Action unsubscribe) : IDisposable
    {
        /// <summary>Every source, whole, as they change.</summary>
        public ChannelReader<SourcesView> Views { get; } = views;

        /// <inheritdoc />
        public void Dispose() => unsubscribe();
    }
}

/// <summary>
/// Looks at every source's state every <see cref="OpsOptions.SourceCheckInterval"/>, so a source whose reader has
/// stopped answering still goes stale on time. Test mode's simulated sources go stale by the same clock.
/// </summary>
public sealed class SourceSweeper(OpsSources sources, TestMode mode, OpsOptions options) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SourceCheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                sources.Evaluate();
                mode.SimulatedSources.Evaluate();
            }
        }
        catch (OperationCanceledException)
        {
            // Wren is stopping.
        }
    }
}
